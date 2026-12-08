using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace VideoMotion
{
	public sealed class VideoPreview : IDisposable
	{
		private readonly Func<MotionSettings> settings;
		private Process decoder;
		private Task<JObject> pending;
		private Task<string> stderr;
		private Texture2D decoded;
		private RenderTexture display;
		private string path = "";
		private double wanted;
		private double completedRequest = double.NaN;
		public double DisplayTime { get; private set; } = double.NaN;
		public string Error = "";
		public Action Prepared;
		public bool Ready { get; private set; }
		public Texture Texture => display;
		public double Duration { get; private set; }
		public double Fps { get; private set; }
		public double Time { get; private set; }
		public bool Seeking => Error.Length == 0 && path.Length > 0 && (pending != null || !Ready || double.IsNaN(completedRequest) || Math.Abs(completedRequest - wanted) > 0.00001);

		public VideoPreview(Func<MotionSettings> configuration)
		{
			settings = configuration;
		}

		public void Load(string file)
		{
			if (file == path && Error.Length == 0)
			{
				if (Ready)
				{
					Prepared?.Invoke();
				}
				return;
			}
			Release();
			path = file;
			Error = "";
			wanted = 0;
			if (string.IsNullOrEmpty(file))
			{
				return;
			}
			try
			{
				ComfyLayout layout = ComfyLayout.Resolve(settings());
				string script = Path.Combine(ComfyInstaller.PackageRoot, "Comfy", "preview.py");
				var start = new ProcessStartInfo(layout.Python, "-B -u " + MotionProcess.Quote(script) + " " + MotionProcess.Quote(Path.GetFullPath(file)) + " " + MotionProcess.Quote(Path.Combine(layout.Managed, "python-libs")))
				{
					UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
					RedirectStandardOutput = true, RedirectStandardError = true,
					StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
				};
				decoder = Process.Start(start);
				stderr = decoder.StandardError.ReadToEndAsync();
				pending = Read(decoder.StandardOutput);
			}
			catch (Exception exception)
			{
				Error = exception.Message;
			}
		}

		public void Seek(double seconds)
		{
			wanted = Math.Max(0, seconds);
			if (Ready)
			{
				wanted = Math.Min(Math.Max(0, Duration - 1.0 / Math.Max(1, Fps)), wanted);
			}
			Update();
		}

		public void Update()
		{
			if (decoder == null || Error.Length > 0)
			{
				return;
			}
			try
			{
				if (pending != null)
				{
					if (!pending.IsCompleted)
					{
						return;
					}
					if (pending.IsFaulted)
					{
						throw pending.Exception.GetBaseException();
					}
					JObject frame = pending.Result;
					pending = null;
					if (frame["error"] != null)
					{
						throw new InvalidDataException((string)frame["error"]);
					}
					bool first = !Ready;
					Duration = (double)frame["duration"];
					Fps = (double)frame["fps"];
					Time = (double)frame["time"];
					completedRequest = (double)frame["requested"];
					wanted = Math.Min(Math.Max(0, Duration - 1.0 / Math.Max(1, Fps)), wanted);
					if (decoded == null)
					{
						decoded = new Texture2D(2, 2, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
					}
					if (!ImageConversion.LoadImage(decoded, Convert.FromBase64String((string)frame["image"])))
					{
						throw new InvalidDataException("The video decoder returned an invalid image.");
					}
					Ready = true;
					if (first)
					{
						Prepared?.Invoke();
					}
				}
				if (pending == null && Math.Abs(completedRequest - wanted) > 0.00001)
				{
					decoder.StandardInput.WriteLine(new JObject { ["time"] = wanted }.ToString(Newtonsoft.Json.Formatting.None));
					decoder.StandardInput.Flush();
					pending = Read(decoder.StandardOutput);
				}
			}
			catch (Exception exception)
			{
				Error = exception.Message;
				if (stderr != null && stderr.Status == TaskStatus.RanToCompletion && stderr.Result.Length > 0)
				{
					Error += "\n" + stderr.Result;
				}
				pending = null;
			}
		}

		private static async Task<JObject> Read(StreamReader stream)
		{
			string line = await stream.ReadLineAsync().ConfigureAwait(false);
			if (line == null)
			{
				throw new IOException("Video decoder stopped. Prepare ComfyUI and check its Python installation.");
			}
			return JObject.Parse(line);
		}

		public void CommitFrame()
		{
			if (!Ready || Seeking || decoded == null)
			{
				return;
			}
			if (display == null)
			{
				display = new RenderTexture(decoded.width, decoded.height, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave };
				display.Create();
			}
			if (double.IsNaN(DisplayTime) || Math.Abs(DisplayTime - Time) > 0.00001 || !display.IsCreated())
			{
				Graphics.Blit(decoded, display);
				DisplayTime = Time;
			}
		}

		private void Release()
		{
			if (decoder != null)
			{
				if (!decoder.HasExited)
				{
					decoder.Kill();
					decoder.WaitForExit(2000);
				}
				decoder.Dispose();
				decoder = null;
			}
			if (display != null)
			{
				if (RenderTexture.active == display)
				{
					RenderTexture.active = null;
				}
				display.Release();
				UnityEngine.Object.DestroyImmediate(display);
				display = null;
			}
			UnityEngine.Object.DestroyImmediate(decoded);
			decoded = null;
			pending = null;
			stderr = null;
			Ready = false;
			Duration = Fps = Time = 0;
			DisplayTime = completedRequest = double.NaN;
		}

		public void Dispose() => Release();
	}
}
