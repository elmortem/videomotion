using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace VideoMotion
{
	public static class VideoMotionApi
	{
		public const int Version = 1;
		public static VideoMotionWindow OpenWindow() => VideoMotionWindow.Open();
		private static VideoMotionWindow Window => UnityEditor.EditorWindow.GetWindow<VideoMotionWindow>(false, "Video Motion Studio", false);

		public static MotionEditorStatus GetStatus() => Window.GetStatus();
		public static string GetStatusJson() => JsonUtility.ToJson(GetStatus(), true);
		public static MotionSession GetSession() => JsonUtility.FromJson<MotionSession>(JsonUtility.ToJson(Window.Session));

		public static void CreateSession(string path, MotionSettings settings, bool twoCameras = false)
		{
			Window.RequireIdle();
			path = Path.GetFullPath(path);
			if (File.Exists(path))
			{
				throw new IOException("Session already exists. Use OpenSession: " + path);
			}
			ValidateSettings(settings);
			string name = Path.GetFileNameWithoutExtension(path).Replace(".vmsession", "");
			var session = new MotionSession { Name = name, Settings = Copy(settings), TwoCameras = twoCameras, OutputPath = Path.Combine(Path.GetDirectoryName(path), name + "-motion") };
			MotionStore.Save(path, session);
			Window.LoadSession(path);
		}

		public static void OpenSession(string path) => Window.LoadSession(Path.GetFullPath(path));
		public static void SaveSession() => Window.Save();

		public static void SetSettings(MotionSettings settings)
		{
			Window.RequireIdle();
			ValidateSettings(settings);
			Window.Session.Settings = Copy(settings);
			Window.InvalidateCapture();
		}

		public static void SetTwoCameras(bool enabled)
		{
			Window.RequireIdle();
			Window.Session.TwoCameras = enabled;
			Window.InvalidateCapture();
		}

		public static async Task LoadVideoAsync(MotionCamera camera, string path, double marker = 0, CancellationToken cancellationToken = default)
		{
			if (!Enum.IsDefined(typeof(MotionCamera), camera))
			{
				throw new ArgumentOutOfRangeException(nameof(camera));
			}
			path = Path.GetFullPath(path);
			if (!File.Exists(path))
			{
				throw new FileNotFoundException("Video not found", path);
			}
			VideoMotionWindow window = Window;
			window.ChangeSource(camera, path);
			VideoPreview preview = window.SourcePreview(camera);
			DateTime deadline = DateTime.UtcNow.AddSeconds(30);
			while (!preview.Ready || (camera == MotionCamera.A ? window.Session.A : window.Session.B).Duration <= 0)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (preview.Error.Length > 0)
				{
					throw new InvalidOperationException(preview.Error);
				}
				if (DateTime.UtcNow >= deadline)
				{
					throw new TimeoutException("The video decoder did not become ready.");
				}
				preview.Update();
				await Task.Delay(50, cancellationToken);
			}
			SetMarker(camera, marker);
		}

		public static void SetMarker(MotionCamera camera, double sourceSeconds)
		{
			Window.RequireIdle();
			if (!Enum.IsDefined(typeof(MotionCamera), camera))
			{
				throw new ArgumentOutOfRangeException(nameof(camera));
			}
			VideoSource source = camera == MotionCamera.A ? Window.Session.A : Window.Session.B;
			if (double.IsNaN(sourceSeconds) || double.IsInfinity(sourceSeconds) || sourceSeconds < 0 || sourceSeconds >= source.Duration)
			{
				throw new ArgumentOutOfRangeException(nameof(sourceSeconds));
			}
			source.Marker = sourceSeconds;
			Window.InvalidateCapture();
			Window.Seek(Window.Session.Time);
		}

		public static void SetRange(double start, double end)
		{
			Window.RequireIdle();
			MotionSession proposed = GetSession();
			proposed.Start = start;
			proposed.End = end;
			proposed.ValidateRange();
			Window.Session.Start = start;
			Window.Session.End = end;
			Window.InvalidateCapture();
			Window.Seek(start);
		}

		public static Task PrepareAsync(CancellationToken cancellationToken = default) => Window.PrepareAsync(cancellationToken);
		public static Task CaptureAsync(bool cameraA = true, bool cameraB = false, CancellationToken cancellationToken = default) => Window.ProcessAsync(cameraA, cameraB, cancellationToken);

		public static Task StopWorkerAsync(CancellationToken cancellationToken = default)
		{
			Window.RequireIdle();
			return ComfyInstaller.StopOwnedWorker(ComfyLayout.Resolve(Window.Session.Settings), cancellationToken);
		}

		public static string BeginPrepare()
		{
			Window.RequireIdle();
			VideoMotionWindow.Observe(Window.PrepareAsync());
			return Window.Session.Job.Id;
		}

		public static string BeginCapture(bool cameraA = true, bool cameraB = false)
		{
			Window.RequireIdle();
			VideoMotionWindow.Observe(Window.ProcessAsync(cameraA, cameraB));
			return Window.Session.Job.Id;
		}

		public static void Cancel(string jobId) => Window.CancelJob(jobId);

		public static async Task<MotionJobStatus> WaitAsync(string jobId, CancellationToken cancellationToken = default)
		{
			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();
				MotionJobStatus job = GetStatus().Job;
				if (job.Id != jobId)
				{
					throw new ArgumentException("This session no longer holds the requested job.", nameof(jobId));
				}
				if (job.State != "Running")
				{
					return job;
				}
				await Task.Delay(100, cancellationToken);
			}
		}

		public static void AlignAndMerge() => Window.AlignAndMerge();

		public static void SetBlend(float cameraB, int smoothRadius = 2)
		{
			Window.RequireIdle();
			if (!MotionClipData.Finite(cameraB) || cameraB < 0 || cameraB > 1 || smoothRadius < 0 || smoothRadius > 10)
			{
				throw new ArgumentOutOfRangeException(nameof(cameraB));
			}
			Window.Session.Merge.WeightB = cameraB;
			Window.Session.Merge.SmoothRadius = smoothRadius;
			Window.Rebuild();
		}

		public static void SetJointWeight(string jointName, float cameraB)
		{
			Window.RequireIdle();
			string[] names = GetStatus().JointNames;
			int index = Array.IndexOf(names, jointName);
			if (index < 0 || !MotionClipData.Finite(cameraB) || (cameraB < 0 && cameraB != -1) || cameraB > 1)
			{
				throw new ArgumentException("Use a joint from GetStatus().JointNames and a weight in [0,1], or -1 to inherit.");
			}
			if (Window.Session.Merge.JointWeights.Length != names.Length)
			{
				Window.Session.Merge.JointWeights = new float[names.Length];
				for (int j = 0; j < names.Length; j++)
				{
					Window.Session.Merge.JointWeights[j] = -1;
				}
			}
			Window.Session.Merge.JointWeights[index] = cameraB;
			Window.Rebuild();
		}

		public static void Seek(double timelineSeconds)
		{
			if (double.IsNaN(timelineSeconds) || double.IsInfinity(timelineSeconds))
			{
				throw new ArgumentOutOfRangeException(nameof(timelineSeconds));
			}
			Window.SetPlayback(false);
			Window.Seek(timelineSeconds);
		}

		public static void SetPlayback(bool playing, float speed = 1, bool loop = true) => Window.SetPlayback(playing, speed, loop);
		public static void SetPreview(MotionView view, bool sourceCamera = false, bool body = true, bool skeleton = true) => Window.SetPreview(view, sourceCamera, body, skeleton);
		public static void SetOrbit(float yawDegrees, float pitchDegrees, float distance) => Window.SetOrbit(yawDegrees, pitchDegrees, distance);
		public static void ResetOrbit() => Window.ResetOrbit();
		public static MotionFrame GetFrame(MotionView view, double timelineSeconds)
		{
			if (view == MotionView.Compare || !Enum.IsDefined(typeof(MotionView), view))
			{
				throw new ArgumentOutOfRangeException(nameof(view), "Request A, B or Result separately.");
			}
			return Window.Frame(view, timelineSeconds);
		}

		public static void SetGround(bool level, float pitchDegrees = 0, float rollDegrees = 0, float height = 0) => Window.SetGround(level, pitchDegrees, rollDegrees, height);

		public static string ExportJson(string path)
		{
			Window.RequireIdle();
			Window.PrepareExport();
			MotionExport.Json(Window.Result, path);
			return Path.GetFullPath(path);
		}

		public static string ExportBvh(string path)
		{
			Window.RequireIdle();
			Window.PrepareExport();
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
			MotionExport.Bvh(Window.Result, path);
			return Path.GetFullPath(path);
		}

		public static MotionExportResult ExportUnity(string assetPath)
		{
			Window.RequireIdle();
			Window.PrepareExport();
			if (!assetPath.Replace('\\', '/').StartsWith("Assets/", StringComparison.Ordinal) || !assetPath.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("Provide a project path Assets/.../name.anim.", nameof(assetPath));
			}
			return MotionExport.UnityAsset(Window.Result, assetPath);
		}

		private static MotionSettings Copy(MotionSettings settings) => JsonUtility.FromJson<MotionSettings>(JsonUtility.ToJson(settings));

		private static void ValidateSettings(MotionSettings settings)
		{
			if (settings == null || settings.Port < 1024 || settings.Port > 65535 || settings.Fps < 10 || settings.Fps > 60 || settings.Resolution < 384 || settings.Resolution > 1280 || settings.BatchSize < 1 || settings.BatchSize > 64 || !MotionClipData.Finite(settings.ManualFov) || settings.ManualFov < 0 || settings.ManualFov >= 179)
			{
				throw new ArgumentException("Invalid capture settings.", nameof(settings));
			}
		}
	}
}
