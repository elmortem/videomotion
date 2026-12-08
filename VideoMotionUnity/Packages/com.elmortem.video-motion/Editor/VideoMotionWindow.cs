using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace VideoMotion
{
	public sealed class VideoMotionWindow : EditorWindow
	{
		public MotionSession Session = new MotionSession();
		public string SessionPath = "";
		private VideoPreview videoA;
		private VideoPreview videoB;
		private MotionPreview preview;
		private MotionClipData clipA;
		private MotionClipData clipB;
		private MotionClipData raw;
		private MotionClipData merged;
		private CancellationTokenSource operation;
		private bool playing;
		private bool closed;
		private double lastTick;
		private double accumulated;
		private string status = "Choose ComfyUI, prepare, then load a video.";
		private string error = "";
		private float progress;
		private Vector2 sidebarScroll;
		private Vector2 weightsScroll;
		private bool advanced;
		private bool weights;
		private bool mergeDirty;
		private double rebuildAt;
		private bool resultDirty;
		private double flushAt;
		private double shownA = double.NaN;
		private double shownB = double.NaN;
		private int shownState = -1;
		private double lastRepaint;
		private double dirtyUntil;
		private int resultMode = 2;
		[SerializeField] private bool webcamA;
		[SerializeField] private bool webcamB;
		[SerializeField] private bool mirror = true;
		private WebcamCapture captureA;
		private WebcamCapture captureB;
		private WebcamDevice[] webcams;
		private bool listingWebcams;
		private string listedFor = "";
		private string webcamError = "";
		private string webcamIdA = "";
		private string webcamIdB = "";
		private Vector2Int webcamSize = new Vector2Int(1280, 720);
		private static GUIStyle recordStyle;
		private static GUIStyle messageStyle;
		private static readonly Vector2Int[] WebcamSizes = { new Vector2Int(640, 480), new Vector2Int(1280, 720), new Vector2Int(1920, 1080) };
		private static readonly string[] WebcamSizeNames = { "640×480", "1280×720", "1920×1080" };
		private const int WebcamFps = 30;
		public bool Busy => operation != null;
		public bool Recording => (captureA != null && captureA.Recording) || (captureB != null && captureB.Recording);
		private bool Locked => operation != null || Recording;
		internal MotionClipData Result => merged;

		[MenuItem("Tools/Video Motion Studio")]
		public static VideoMotionWindow Open()
		{
			VideoMotionWindow window = GetWindow<VideoMotionWindow>();
			window.titleContent = new GUIContent("Video Motion Studio");
			window.minSize = new Vector2(1000, 700);
			window.Show();
			return window;
		}

		private void OnEnable()
		{
			closed = false;
			minSize = new Vector2(1000, 700);
			videoA = new VideoPreview(() => Session.Settings);
			videoB = new VideoPreview(() => Session.Settings);
			preview = new MotionPreview();
			videoA.Prepared = () => Prepared(Session.A, videoA);
			videoB.Prepared = () => Prepared(Session.B, videoB);
			webcamIdA = EditorPrefs.GetString("VideoMotion.Webcam.A", "");
			webcamIdB = EditorPrefs.GetString("VideoMotion.Webcam.B", "");
			webcamSize = new Vector2Int(EditorPrefs.GetInt("VideoMotion.Webcam.Width", 1280), EditorPrefs.GetInt("VideoMotion.Webcam.Height", 720));
			if (string.IsNullOrEmpty(SessionPath))
			{
				SessionPath = EditorPrefs.GetString("VideoMotion.LastSession", "");
			}
			if (File.Exists(SessionPath))
			{
				Try(() => LoadSession(SessionPath));
			}
			EditorApplication.update += Tick;
			lastTick = EditorApplication.timeSinceStartup;
		}

		private void OnDisable()
		{
			closed = true;
			playing = false;
			operation?.Cancel();
			Try(FinishRecording);
			Try(FlushResult);
			EditorApplication.update -= Tick;
			videoA?.Dispose();
			videoB?.Dispose();
			preview?.Dispose();
			captureA?.Dispose();
			captureB?.Dispose();
			videoA = null;
			videoB = null;
			preview = null;
			captureA = null;
			captureB = null;
		}

		private void Prepared(VideoSource source, VideoPreview video)
		{
			source.Duration = video.Duration;
			source.FrameRate = video.Fps;
			Session.Start = Math.Max(Session.Start, Session.Minimum);
			Session.End = Math.Min(Session.End, Session.Maximum);
			if (Session.End <= Session.Start && Session.Maximum > Session.Minimum)
			{
				Session.Start = Math.Max(Session.Minimum, 0);
				Session.End = Math.Min(Session.Maximum, Session.Start + 5);
			}
			Seek(Session.Time);
			Save();
		}

		private void Tick()
		{
			if (closed)
			{
				return;
			}
			double now = EditorApplication.timeSinceStartup;
			double delta = Math.Min(0.1, now - lastTick);
			lastTick = now;
			videoA.Update();
			videoB.Update();
			bool webcamChanged = PumpWebcams();
			if (!videoA.Seeking && (!Session.TwoCameras || !videoB.Seeking))
			{
				videoA.CommitFrame();
				videoB.CommitFrame();
			}
			if (playing)
			{
				accumulated += delta * Session.Speed;
				double frame = 1.0 / Session.Settings.Fps;
				if (accumulated >= frame && !videoA.Seeking && (!Session.TwoCameras || !videoB.Seeking))
				{
					double advance = Math.Floor(accumulated / frame) * frame;
					accumulated %= frame;
					double time = Session.Time + advance;
					if (time >= Session.End)
					{
						playing = Session.Loop;
						time = Session.Loop ? Session.Start : Math.Max(Session.Start, Session.End - frame);
					}
					Seek(time);
				}
			}
			if (mergeDirty && now >= rebuildAt && operation == null)
			{
				mergeDirty = false;
				Try(() => Build(false));
			}
			if (resultDirty && now >= flushAt && operation == null)
			{
				Try(FlushResult);
			}
			bool seeking = videoA.Seeking || (Session.TwoCameras && videoB.Seeking);
			int state = (videoA.Ready ? 1 : 0) | (videoB.Ready ? 2 : 0) | (videoA.Error.Length > 0 ? 4 : 0) | (videoB.Error.Length > 0 ? 8 : 0) | (seeking ? 16 : 0);
			bool changed = playing || webcamChanged || now < dirtyUntil || state != shownState || !videoA.DisplayTime.Equals(shownA) || !videoB.DisplayTime.Equals(shownB);
			if (changed || ((operation != null || seeking || Recording) && now - lastRepaint > 0.1))
			{
				shownState = state;
				shownA = videoA.DisplayTime;
				shownB = videoB.DisplayTime;
				lastRepaint = now;
				Repaint();
			}
		}

		private void Invalidate()
		{
			dirtyUntil = EditorApplication.timeSinceStartup + 0.3;
			Repaint();
		}

		private void OnGUI()
		{
			if (preview == null)
			{
				return;
			}
			EventType type = Event.current.type;
			if (type == EventType.MouseDown || type == EventType.MouseUp || type == EventType.MouseDrag || type == EventType.ScrollWheel || type == EventType.KeyDown)
			{
				Invalidate();
			}
			Keyboard();
			Toolbar();
			EditorGUILayout.BeginHorizontal();
			sidebarScroll = EditorGUILayout.BeginScrollView(sidebarScroll, GUILayout.Width(285), GUILayout.ExpandHeight(true));
			Sidebar();
			EditorGUILayout.EndScrollView();
			EditorGUILayout.BeginVertical();
			Sources();
			Results();
			Transport();
			EditorGUILayout.EndVertical();
			EditorGUILayout.EndHorizontal();
			Rect progressRect = GUILayoutUtility.GetRect(1, 22, GUILayout.ExpandWidth(true));
			EditorGUI.ProgressBar(progressRect, progress, status);
			if (error.Length > 0)
			{
				EditorGUILayout.HelpBox(error, MessageType.Error);
			}
		}

		private void Toolbar()
		{
			EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
			GUILayout.Label("VIDEO MOTION STUDIO", EditorStyles.boldLabel);
			GUILayout.FlexibleSpace();
			using (new EditorGUI.DisabledScope(Locked))
			{
				if (GUILayout.Button("New", EditorStyles.toolbarButton))
				{
					Try(() =>
					{
						Save();
						MotionSettings settings = Session.Settings;
						Session = new MotionSession { Settings = settings };
						SessionPath = "";
						clipA = clipB = raw = merged = null;
						resultDirty = false;
						LoadVideos();
						RefreshPreviews();
					});
				}
				if (GUILayout.Button("Open…", EditorStyles.toolbarButton))
				{
					string path = EditorUtility.OpenFilePanel("Open motion session", "", "json");
					if (path.Length > 0)
					{
						Try(() => LoadSession(path));
					}
				}
				if (GUILayout.Button("Save…", EditorStyles.toolbarButton))
				{
					Try(ChooseSession);
				}
			}
			EditorGUILayout.EndHorizontal();
		}

		private void Sidebar()
		{
			EditorGUILayout.Space(8);
			EditorGUILayout.LabelField("ComfyUI", EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(Locked))
			{
				Session.Settings.ComfyRoot = EditorGUILayout.TextField("Installation", Session.Settings.ComfyRoot);
				if (GUILayout.Button("Choose ComfyUI folder…"))
				{
					string path = EditorUtility.OpenFolderPanel("ComfyUI installation", Session.Settings.ComfyRoot, "");
					if (path.Length > 0)
					{
						Session.Settings.ComfyRoot = path;
					}
				}
				advanced = EditorGUILayout.Foldout(advanced, "Connection and inference", true);
				if (advanced)
				{
					Session.Settings.PythonPath = EditorGUILayout.TextField("Python (auto if empty)", Session.Settings.PythonPath);
					Session.Settings.Port = EditorGUILayout.IntField("Worker port", Session.Settings.Port);
					Session.Settings.Fps = EditorGUILayout.IntSlider("Output FPS", Session.Settings.Fps, 10, 60);
					Session.Settings.Resolution = EditorGUILayout.IntSlider("Image long side", Session.Settings.Resolution, 384, 1280);
					Session.Settings.BatchSize = EditorGUILayout.IntSlider("GPU batch", Session.Settings.BatchSize, 1, 16);
					Session.Settings.RefineHands = EditorGUILayout.Toggle("Refine hands", Session.Settings.RefineHands);
					Session.Settings.ManualFov = EditorGUILayout.Slider("FOV (0 = estimate)", Session.Settings.ManualFov, 0, 120);
				}
				if (GUILayout.Button("Prepare ComfyUI", GUILayout.Height(28)))
				{
					Run(async token =>
					{
						ComfyLayout layout = await ComfyInstaller.Prepare(Session.Settings, Report, token);
						await ComfyInstaller.EnsureRunning(layout, Session.Settings.Port, Report, token);
					});
				}
			}
			EditorGUILayout.Space(12);
			EditorGUILayout.LabelField("Capture", EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(Locked))
			{
				EditorGUI.BeginChangeCheck();
				Session.TwoCameras = EditorGUILayout.Toggle("Two cameras", Session.TwoCameras);
				Session.Start = EditorGUILayout.DoubleField("Range start", Session.Start);
				Session.End = EditorGUILayout.DoubleField("Range end", Session.End);
				if (EditorGUI.EndChangeCheck())
				{
					Session.Merge.Aligned = false;
					Save();
				}
				EditorGUILayout.LabelField("Available", Session.Minimum.ToString("0.000") + " … " + Session.Maximum.ToString("0.000") + " s");
				EditorGUILayout.BeginHorizontal();
				if (GUILayout.Button("Start here"))
				{
					Session.Start = Session.Time;
				}
				if (GUILayout.Button("End here"))
				{
					Session.End = Session.Time + 1.0 / Session.Settings.Fps;
				}
				EditorGUILayout.EndHorizontal();
				if (GUILayout.Button(Session.TwoCameras ? "Process A + B" : "Process A", GUILayout.Height(32)))
				{
					ProcessCameras(true, Session.TwoCameras);
				}
				if (Session.TwoCameras)
				{
					EditorGUILayout.BeginHorizontal();
					if (GUILayout.Button("Process A"))
					{
						ProcessCameras(true, false);
					}
					if (GUILayout.Button("Process B"))
					{
						ProcessCameras(false, true);
					}
					EditorGUILayout.EndHorizontal();
				}
			}
			if (operation != null && GUILayout.Button("Cancel current operation"))
			{
				operation.Cancel();
			}
			EditorGUILayout.LabelField("A", Session.A.State);
			if (Session.TwoCameras)
			{
				EditorGUILayout.LabelField("B", Session.B.State);
			}
			EditorGUILayout.Space(12);
			MergeControls();
			EditorGUILayout.Space(12);
			FloorControls();
			EditorGUILayout.Space(12);
			ExportControls();
			EditorGUILayout.HelpBox("One person, full body and feet visible, static cameras. Mark the same event (for example a clap) in each video before processing.", MessageType.Info);
		}

		private void MergeControls()
		{
			EditorGUILayout.LabelField("Motion", EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(operation != null || clipA == null))
			{
				EditorGUI.BeginChangeCheck();
				Session.Merge.SmoothRadius = EditorGUILayout.IntSlider("Smooth radius (frames)", Session.Merge.SmoothRadius, 0, 10);
				if (Session.TwoCameras)
				{
					Session.Merge.WeightB = EditorGUILayout.Slider("Camera B contribution", Session.Merge.WeightB, 0, 1);
				}
				if (EditorGUI.EndChangeCheck())
				{
					ScheduleMerge();
				}
				if (Session.TwoCameras && clipB != null)
				{
					if (GUILayout.Button("Align cameras and merge"))
					{
						Try(() =>
						{
							RequireCurrent();
							MotionMath.Align(clipA, clipB, Session.Merge);
							Build(false);
						});
					}
					EditorGUILayout.LabelField("Alignment RMS", Session.Merge.Aligned ? Session.Merge.Residual.ToString("0.000") + " m" : "Not aligned");
					weights = EditorGUILayout.Foldout(weights, "Individual joint contribution", true);
					if (weights && clipA != null)
					{
						if (Session.Merge.JointWeights.Length != clipA.Rig.Names.Length)
						{
							Session.Merge.JointWeights = new float[clipA.Rig.Names.Length];
							for (int i = 0; i < Session.Merge.JointWeights.Length; i++)
							{
								Session.Merge.JointWeights[i] = -1;
							}
						}
						weightsScroll = EditorGUILayout.BeginScrollView(weightsScroll, GUILayout.Height(180));
						for (int i = 0; i < Session.Merge.JointWeights.Length; i++)
						{
							EditorGUI.BeginChangeCheck();
							bool custom = Session.Merge.JointWeights[i] >= 0;
							custom = EditorGUILayout.ToggleLeft(clipA.Rig.Names[i], custom);
							Session.Merge.JointWeights[i] = custom ? EditorGUILayout.Slider(Mathf.Max(0, Session.Merge.JointWeights[i]), 0, 1) : -1;
							if (EditorGUI.EndChangeCheck())
							{
								ScheduleMerge();
							}
						}
						EditorGUILayout.EndScrollView();
					}
				}
			}
		}

		private void FloorControls()
		{
			MotionGround ground = Session.Ground;
			EditorGUILayout.LabelField("Floor", EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(operation != null || clipA == null))
			{
				EditorGUI.BeginChangeCheck();
				ground.Level = EditorGUILayout.Toggle("Level to floor", ground.Level);
				ground.Pitch = EditorGUILayout.Slider("Pitch correction", ground.Pitch, -20, 20);
				ground.Roll = EditorGUILayout.Slider("Roll correction", ground.Roll, -20, 20);
				ground.Height = EditorGUILayout.Slider("Height correction", ground.Height, -0.3f, 0.3f);
				if (GUILayout.Button("Reset corrections"))
				{
					ground.Pitch = 0;
					ground.Roll = 0;
					ground.Height = 0;
					GUI.changed = true;
				}
				if (EditorGUI.EndChangeCheck())
				{
					ApplyGround(false);
				}
			}
			if (!ground.Estimated)
			{
				EditorGUILayout.LabelField("Camera A", "Not estimated");
				return;
			}
			EditorGUILayout.LabelField("Camera A height", ground.CameraHeight.ToString("0.00") + " m");
			EditorGUILayout.LabelField("Camera A tilt", (ground.CameraPitch >= 0 ? "down " : "up ") + Mathf.Abs(ground.CameraPitch).ToString("0.0") + "°, roll " + ground.CameraRoll.ToString("0.0") + "°");
			EditorGUILayout.LabelField("Foot contacts", ground.Contacts + ", spread " + (ground.ContactSpread * 100).ToString("0.0") + " cm");
			EditorGUILayout.LabelField("Upright frames", (ground.Upright * 100).ToString("0") + "%");
			if (ground.Upright < 0.25f)
			{
				EditorGUILayout.HelpBox("Few upright frames: the floor tilt is a rough guess. Check the grid in Source camera view and correct pitch and roll by hand.", MessageType.Warning);
			}
		}

		private void Sources()
		{
			EditorGUILayout.BeginHorizontal();
			SourcePanel("A", Session.A, videoA);
			if (Session.TwoCameras)
			{
				SourcePanel("B", Session.B, videoB);
			}
			EditorGUILayout.EndHorizontal();
		}

		private void SourcePanel(string name, VideoSource source, VideoPreview video)
		{
			MotionCamera camera = name == "A" ? MotionCamera.A : MotionCamera.B;
			bool webcam = WebcamMode(camera);
			bool take = HasTake(source);
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			EditorGUILayout.BeginHorizontal();
			GUILayout.Label("CAMERA " + name, EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(Locked))
			{
				int mode = GUILayout.Toolbar(webcam ? 1 : 0, new[] { "File", "Webcam" }, EditorStyles.miniButton, GUILayout.Width(110));
				if (mode != (webcam ? 1 : 0))
				{
					Try(() => SetWebcamMode(camera, mode == 1));
				}
				if (webcam && take && GUILayout.Button(new GUIContent("Delete take", "Delete this recording from disk and return to the live webcam."), GUILayout.Width(90)))
				{
					Try(() => DeleteTake(camera, true));
				}
				if (!webcam && GUILayout.Button("Load video…", GUILayout.Width(105)))
				{
					string file = EditorUtility.OpenFilePanelWithFilters("Camera " + name, "", new[] { "Video", "mp4,mov,webm,mkv,avi", "All", "*" });
					if (file.Length > 0)
					{
						source.Path = file;
						source.Recorded = false;
						source.State = "Loaded";
						source.Marker = 0;
						source.ResultPath = "";
						Session.Merge.Aligned = false;
						video.Load(file);
						if (name == "A")
						{
							clipA = null;
						}
						else
						{
							clipB = null;
						}
						raw = merged = null;
						RefreshPreviews();
					}
				}
			}
			EditorGUILayout.EndHorizontal();
			if (webcam && !take)
			{
				WebcamPanel(camera);
				EditorGUILayout.EndVertical();
				return;
			}
			GUILayout.Label(take ? "Take " + Path.GetFileName(source.Path) + " · " + source.Duration.ToString("0.0") + " s" : Path.GetFileName(source.Path), EditorStyles.miniLabel);
			Rect rectangle = GUILayoutUtility.GetRect(100, Mathf.Clamp(position.height * 0.25f, 140, 270), GUILayout.ExpandWidth(true));
			EditorGUI.DrawRect(rectangle, Color.black);
			if (video.Texture != null)
			{
				GUI.DrawTexture(rectangle, video.Texture, ScaleMode.ScaleToFit, false);
			}
			else
			{
				GUI.Label(rectangle, video.Error.Length > 0 ? video.Error : "Load a video", EditorStyles.centeredGreyMiniLabel);
			}
			using (new EditorGUI.DisabledScope(!video.Ready || Locked))
			{
				EditorGUI.BeginChangeCheck();
				float local = RangeSlider("Source time", video.Time, 0, source.Duration, source.Marker + Session.Start, source.Marker + Session.End, source.Marker);
				if (EditorGUI.EndChangeCheck())
				{
					playing = false;
					video.Seek(local);
				}
				EditorGUILayout.BeginHorizontal();
				if (GUILayout.Button("◀", GUILayout.Width(30)))
				{
					video.Seek(video.Time - 1.0 / Math.Max(1, source.FrameRate));
				}
				if (GUILayout.Button("▶", GUILayout.Width(30)))
				{
					video.Seek(video.Time + 1.0 / Math.Max(1, source.FrameRate));
				}
				if (GUILayout.Button("Set sync marker here"))
				{
					source.Marker = video.Time;
					Session.Merge.Aligned = false;
					Save();
				}
				EditorGUILayout.EndHorizontal();
				EditorGUI.BeginChangeCheck();
				source.Marker = EditorGUILayout.DoubleField("Sync marker", source.Marker);
				if (EditorGUI.EndChangeCheck())
				{
					Session.Merge.Aligned = false;
					Save();
				}
			}
			EditorGUILayout.EndVertical();
		}

		private void Results()
		{
			EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
			resultMode = GUILayout.Toolbar(resultMode, new[] { "A", "B", "Result", "Compare" }, EditorStyles.toolbarButton, GUILayout.Width(240));
			preview.Mode = resultMode;
			preview.SourceCamera = GUILayout.Toggle(preview.SourceCamera, "Source camera", EditorStyles.toolbarButton);
			preview.ShowBody = GUILayout.Toggle(preview.ShowBody, "Body", EditorStyles.toolbarButton);
			preview.ShowBones = GUILayout.Toggle(preview.ShowBones, "Skeleton", EditorStyles.toolbarButton);
			preview.ShowFloor = GUILayout.Toggle(preview.ShowFloor, "Floor", EditorStyles.toolbarButton);
			preview.ShowCameras = GUILayout.Toggle(preview.ShowCameras, "Cameras", EditorStyles.toolbarButton);
			if (GUILayout.Button("Reset view", EditorStyles.toolbarButton, GUILayout.Width(75)))
			{
				preview.ResetOrbit();
			}
			EditorGUILayout.EndHorizontal();
			Rect area = GUILayoutUtility.GetRect(100, 160, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
			double time = videoA.Texture != null ? videoA.DisplayTime - Session.A.Marker - Session.Start : Session.Time - Session.Start;
			if (resultMode == 1 && videoB.Ready)
			{
				time = videoB.Texture != null ? videoB.DisplayTime - Session.B.Marker - Session.Start : time;
			}
			preview.Draw(area, time, Session.Merge, Session.Ground);
			if (videoA.Seeking || (Session.TwoCameras && videoB.Seeking))
			{
				GUI.Label(new Rect(area.x + 8, area.y + 8, 200, 20), "Synchronizing frames…", EditorStyles.whiteLabel);
			}
		}

		private void Transport()
		{
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			EditorGUI.BeginChangeCheck();
			float time = RangeSlider("Timeline", Session.Time, Session.Minimum, Math.Max(Session.Minimum, Session.Maximum), Session.Start, Session.End, double.NaN);
			if (EditorGUI.EndChangeCheck())
			{
				playing = false;
				Seek(time);
			}
			EditorGUILayout.BeginHorizontal();
			if (GUILayout.Button("|◀", GUILayout.Width(38)))
			{
				Seek(Session.Start);
			}
			if (GUILayout.Button("−1", GUILayout.Width(38)))
			{
				Seek(Session.Time - 1.0 / Session.Settings.Fps);
			}
			if (GUILayout.Button(playing ? "Pause" : "Play", GUILayout.Width(70)))
			{
				playing = !playing;
			}
			if (GUILayout.Button("+1", GUILayout.Width(38)))
			{
				Seek(Session.Time + 1.0 / Session.Settings.Fps);
			}
			Session.Loop = GUILayout.Toggle(Session.Loop, "Loop", GUILayout.Width(60));
			Session.Speed = EditorGUILayout.Slider(Session.Speed, 0.1f, 2, GUILayout.Width(170));
			GUILayout.Label(Session.Speed.ToString("0.0") + "×   " + Session.Time.ToString("0.000") + " s");
			EditorGUILayout.EndHorizontal();
			EditorGUILayout.EndVertical();
		}

		private static readonly Color RangeFill = new Color(0.25f, 0.62f, 1f, 0.28f);
		private static readonly Color RangeEdge = new Color(0.3f, 0.7f, 1f, 1f);
		private static readonly Color SyncEdge = new Color(1f, 0.72f, 0.2f, 1f);

		// A slider whose track shows the capture range (read-only) and, optionally, the sync marker.
		private static float RangeSlider(string label, double value, double min, double max, double rangeStart, double rangeEnd, double sync)
		{
			Rect rect = GUILayoutUtility.GetRect(1, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
			if (Event.current.type == EventType.Repaint && max > min)
			{
				Rect track = rect;
				track.xMin += EditorGUIUtility.labelWidth;
				if (track.width >= 65 + EditorGUIUtility.fieldWidth)
				{
					track.width -= 5 + EditorGUIUtility.fieldWidth;
				}
				float thumb = GUI.skin.horizontalSliderThumb.fixedWidth > 0 ? GUI.skin.horizontalSliderThumb.fixedWidth : 10;
				float travel = Mathf.Max(0, track.width - thumb);
				float X(double t) => track.x + thumb * 0.5f + travel * (float)Math.Max(0, Math.Min(1, (t - min) / (max - min)));
				Rect band = new Rect(track.x, track.y + 2, 0, track.height - 4);
				if (rangeEnd > rangeStart && rangeEnd > min && rangeStart < max)
				{
					float a = X(rangeStart);
					float b = X(rangeEnd);
					EditorGUI.DrawRect(new Rect(a, band.y, b - a, band.height), RangeFill);
					if (rangeStart >= min)
					{
						EditorGUI.DrawRect(new Rect(a - 1, band.y, 2, band.height), RangeEdge);
					}
					if (rangeEnd <= max)
					{
						EditorGUI.DrawRect(new Rect(b - 1, band.y, 2, band.height), RangeEdge);
					}
				}
				if (!double.IsNaN(sync) && sync >= min && sync <= max)
				{
					EditorGUI.DrawRect(new Rect(X(sync) - 1, band.y, 2, band.height), SyncEdge);
				}
			}
			return EditorGUI.Slider(rect, label, (float)value, (float)min, (float)max);
		}

		private void ExportControls()
		{
			EditorGUILayout.LabelField("Export result", EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(operation != null || merged == null))
			{
				if (GUILayout.Button("Save motion JSON…"))
				{
					string path = EditorUtility.SaveFilePanel("Motion JSON", Session.OutputPath, Session.Name, "json");
					if (path.Length > 0)
					{
						Try(() => { PrepareExport(); MotionExport.Json(merged, path); });
					}
				}
				if (GUILayout.Button("Export BVH…"))
				{
					string path = EditorUtility.SaveFilePanel("BVH animation (metres)", Session.OutputPath, Session.Name, "bvh");
					if (path.Length > 0)
					{
						Try(() => { PrepareExport(); MotionExport.Bvh(merged, path); });
					}
				}
				if (GUILayout.Button("Export Unity clip and rig…"))
				{
					string path = EditorUtility.SaveFilePanelInProject("Animation and MHR rig", Session.Name, "anim", "Choose a destination for the capture's own rig.");
					if (path.Length > 0)
					{
						Try(() => { PrepareExport(); MotionExport.UnityAsset(merged, path); });
					}
				}
			}
		}

		private void WebcamPanel(MotionCamera camera)
		{
			WebcamCapture capture = Webcam(camera);
			EditorGUILayout.BeginHorizontal();
			using (new EditorGUI.DisabledScope(Recording || webcams == null || webcams.Length == 0))
			{
				WebcamDevice selected = SelectedWebcam(camera);
				string[] names = webcams == null ? new string[0] : Array.ConvertAll(webcams, device => device.Name);
				int index = webcams == null ? -1 : Array.IndexOf(webcams, selected);
				int chosen = EditorGUILayout.Popup(index, names);
				if (chosen != index && chosen >= 0)
				{
					SetWebcamId(camera, webcams[chosen].Id);
				}
				int size = Array.IndexOf(WebcamSizes, webcamSize);
				int resized = EditorGUILayout.Popup(size, WebcamSizeNames, GUILayout.Width(88));
				if (resized != size && resized >= 0)
				{
					SetWebcamSize(WebcamSizes[resized]);
				}
			}
			using (new EditorGUI.DisabledScope(Recording || listingWebcams))
			{
				if (GUILayout.Button(new GUIContent("↻", "Search for webcams again and restart the live picture."), GUILayout.Width(26)))
				{
					RefreshWebcams();
				}
			}
			EditorGUILayout.EndHorizontal();
			Rect rectangle = GUILayoutUtility.GetRect(100, Mathf.Clamp(position.height * 0.25f, 140, 270), GUILayout.ExpandWidth(true));
			EditorGUI.DrawRect(rectangle, Color.black);
			if (capture != null && capture.Texture != null)
			{
				DrawLive(rectangle, capture.Texture);
			}
			else
			{
				messageStyle = messageStyle ?? new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true };
				GUI.Label(rectangle, WebcamMessage(camera, capture), messageStyle);
			}
			bool active = capture != null && capture.Recording;
			if (active)
			{
				recordStyle = recordStyle ?? new GUIStyle(EditorStyles.boldLabel) { normal = { textColor = new Color(1, 0.25f, 0.2f) } };
				GUI.Label(new Rect(rectangle.x + 8, rectangle.y + 6, rectangle.width - 16, 20), capture.Started ? "● REC  " + Clock(capture.RecordedSeconds) : "● REC  waiting for the first frame", recordStyle);
			}
			EditorGUILayout.BeginHorizontal();
			using (new EditorGUI.DisabledScope(active ? capture.Stopping : Locked || capture == null || !capture.Ready))
			{
				string label = active ? (capture.Stopping ? "Finishing…" : "■ Stop") : LiveTargets().Count > 1 ? "● Record A + B" : "● Record";
				if (GUILayout.Button(label, GUILayout.Height(24)))
				{
					if (active)
					{
						Try(StopRecording);
					}
					else
					{
						Try(StartRecordingFromUI);
					}
				}
			}
			mirror = GUILayout.Toggle(mirror, new GUIContent("Mirror", "Mirror the live picture only. Recordings are never mirrored."), GUILayout.Width(60));
			EditorGUILayout.EndHorizontal();
			GUILayout.Label(capture != null && capture.Ready ? capture.Width + "×" + capture.Height + " · " + capture.Fps.ToString("0") + " fps" : " ", EditorStyles.miniLabel);
			if (capture != null && capture.Texture != null && capture.Error.Length > 0)
			{
				EditorGUILayout.HelpBox(capture.Error, MessageType.Error);
			}
		}

		private void DrawLive(Rect rectangle, Texture texture)
		{
			float aspect = (float)texture.width / Mathf.Max(1, texture.height);
			Rect fit = rectangle;
			if (rectangle.width / rectangle.height > aspect)
			{
				fit.width = rectangle.height * aspect;
				fit.x += (rectangle.width - fit.width) * 0.5f;
			}
			else
			{
				fit.height = rectangle.width / aspect;
				fit.y += (rectangle.height - fit.height) * 0.5f;
			}
			GUI.DrawTextureWithTexCoords(fit, texture, mirror ? new Rect(1, 0, -1, 1) : new Rect(0, 0, 1, 1), false);
		}

		private string WebcamMessage(MotionCamera camera, WebcamCapture capture)
		{
			if (listingWebcams)
			{
				return "Looking for webcams…";
			}
			if (webcamError.Length > 0)
			{
				return webcamError;
			}
			if (webcams == null)
			{
				return "Choose the ComfyUI folder: its Python records the webcam.";
			}
			WebcamDevice device = SelectedWebcam(camera);
			if (camera == MotionCamera.B && captureA != null && device != null && captureA.Device.Id == device.Id)
			{
				return "Camera A already uses this webcam. Choose another one.";
			}
			if (capture == null)
			{
				return "Starting the webcam…";
			}
			return capture.Error.Length > 0 ? capture.Error : "Starting " + capture.Device.Name + "…";
		}

		private static string Clock(double seconds)
		{
			seconds = Math.Max(0, seconds);
			return ((int)(seconds / 60)).ToString("00", CultureInfo.InvariantCulture) + ":" + (seconds % 60).ToString("00.0", CultureInfo.InvariantCulture);
		}

		private static bool HasTake(VideoSource source) => source.Recorded && source.Path.Length > 0 && File.Exists(source.Path);
		private bool WebcamMode(MotionCamera camera) => camera == MotionCamera.A ? webcamA : webcamB;
		private VideoSource Source(MotionCamera camera) => camera == MotionCamera.A ? Session.A : Session.B;
		internal WebcamCapture Webcam(MotionCamera camera) => camera == MotionCamera.A ? captureA : captureB;
		private bool Live(MotionCamera camera) => (camera == MotionCamera.A || Session.TwoCameras) && WebcamMode(camera) && !HasTake(Source(camera));

		private List<MotionCamera> LiveTargets()
		{
			var targets = new List<MotionCamera>();
			foreach (MotionCamera camera in new[] { MotionCamera.A, MotionCamera.B })
			{
				WebcamCapture capture = Webcam(camera);
				if (Live(camera) && capture != null && capture.Ready)
				{
					targets.Add(camera);
				}
			}
			return targets;
		}

		private WebcamDevice SelectedWebcam(MotionCamera camera)
		{
			if (webcams == null || webcams.Length == 0)
			{
				return null;
			}
			string id = camera == MotionCamera.A ? webcamIdA : webcamIdB;
			foreach (WebcamDevice device in webcams)
			{
				if (device.Id == id)
				{
					return device;
				}
			}
			return webcams[camera == MotionCamera.B && webcams.Length > 1 ? 1 : 0];
		}

		private void SetWebcamId(MotionCamera camera, string id)
		{
			if (camera == MotionCamera.A)
			{
				webcamIdA = id;
			}
			else
			{
				webcamIdB = id;
			}
			EditorPrefs.SetString("VideoMotion.Webcam." + camera, id);
		}

		private void SetWebcamSize(Vector2Int size)
		{
			webcamSize = size;
			EditorPrefs.SetInt("VideoMotion.Webcam.Width", size.x);
			EditorPrefs.SetInt("VideoMotion.Webcam.Height", size.y);
		}

		internal void SetWebcamMode(MotionCamera camera, bool enabled)
		{
			RequireIdle();
			if (camera == MotionCamera.A)
			{
				webcamA = enabled;
			}
			else
			{
				webcamB = enabled;
			}
			Invalidate();
		}

		internal void UseWebcam(MotionCamera camera, WebcamDevice[] devices, WebcamDevice device, Vector2Int size)
		{
			RequireIdle();
			if (camera == MotionCamera.B && !Session.TwoCameras)
			{
				throw new InvalidOperationException("Enable two cameras before using a webcam for camera B.");
			}
			if (HasTake(Source(camera)))
			{
				throw new InvalidOperationException("Camera " + camera + " holds a recorded take. Delete it first.");
			}
			webcams = devices;
			webcamError = "";
			listedFor = Session.Settings.ComfyRoot + "|" + Session.Settings.PythonPath;
			SetWebcamId(camera, device.Id);
			SetWebcamSize(size);
			SetWebcamMode(camera, true);
			PumpWebcams();
		}

		private void RefreshWebcams()
		{
			RequireIdle();
			webcams = null;
			webcamError = "";
			listedFor = "";
			captureA?.Dispose();
			captureB?.Dispose();
			captureA = captureB = null;
			Invalidate();
		}

		private async void ListWebcams(string key)
		{
			listingWebcams = true;
			listedFor = key;
			webcamError = "";
			try
			{
				WebcamDevice[] found = await WebcamCapture.ListAsync(Session.Settings, CancellationToken.None);
				webcams = found;
				webcamError = found.Length == 0 ? "No webcams found. Connect one and press ↻." : "";
			}
			catch (Exception exception)
			{
				webcams = null;
				webcamError = exception.Message;
			}
			finally
			{
				listingWebcams = false;
				if (!closed)
				{
					Invalidate();
				}
			}
		}

		internal bool PumpWebcams()
		{
			bool changed = (captureA != null && captureA.Update()) | (captureB != null && captureB.Update());
			if (!Recording && ((captureA != null && captureA.Take != null) || (captureB != null && captureB.Take != null)))
			{
				Try(() => CompleteTakes(true));
				changed = true;
			}
			if (closed)
			{
				return changed;
			}
			bool wanted = Live(MotionCamera.A) || Live(MotionCamera.B);
			string key = Session.Settings.ComfyRoot + "|" + Session.Settings.PythonPath;
			if (wanted && webcams == null && !listingWebcams && (webcamError.Length == 0 || key != listedFor))
			{
				ListWebcams(key);
			}
			captureA = SyncWebcam(MotionCamera.A, captureA, null);
			captureB = SyncWebcam(MotionCamera.B, captureB, captureA);
			return changed;
		}

		private WebcamCapture SyncWebcam(MotionCamera camera, WebcamCapture capture, WebcamCapture other)
		{
			if (capture != null && (capture.Recording || capture.Take != null))
			{
				return capture;
			}
			WebcamDevice device = Live(camera) && webcams != null ? SelectedWebcam(camera) : null;
			if (device != null && other != null && other.Device.Id == device.Id)
			{
				device = null;
			}
			if (device == null)
			{
				capture?.Dispose();
				return null;
			}
			if (capture != null && capture.Device.Id == device.Id && capture.RequestedWidth == webcamSize.x && capture.RequestedHeight == webcamSize.y)
			{
				return capture;
			}
			capture?.Dispose();
			capture = new WebcamCapture();
			capture.Open(device, webcamSize.x, webcamSize.y, WebcamFps, Session.Settings);
			return capture;
		}

		private void StartRecordingFromUI()
		{
			if (SessionPath.Length == 0)
			{
				ChooseSession();
				if (SessionPath.Length == 0)
				{
					return;
				}
			}
			BeginRecording();
		}

		public void BeginRecording()
		{
			RequireIdle();
			if (SessionPath.Length == 0)
			{
				throw new InvalidOperationException("Save a session before recording.");
			}
			List<MotionCamera> targets = LiveTargets();
			if (targets.Count == 0)
			{
				throw new InvalidOperationException("Switch a camera to Webcam and wait for its picture before recording.");
			}
			string folder = Path.Combine(Session.OutputPath.Length > 0 ? Session.OutputPath : Path.GetDirectoryName(SessionPath), "recordings");
			Directory.CreateDirectory(folder);
			string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
			playing = false;
			error = "";
			foreach (MotionCamera camera in targets)
			{
				string path = Path.Combine(folder, Session.Name + "-" + camera + "-" + stamp + ".mp4");
				for (int copy = 2; File.Exists(path); copy++)
				{
					path = Path.Combine(folder, Session.Name + "-" + camera + "-" + stamp + "-" + copy + ".mp4");
				}
				Webcam(camera).BeginRecording(path);
			}
			status = "Recording camera " + string.Join(" + ", targets) + ". Press Stop when done.";
			progress = 0;
			Invalidate();
		}

		public void StopRecording()
		{
			captureA?.EndRecording();
			captureB?.EndRecording();
			status = "Finishing the recording…";
			Invalidate();
		}

		private void FinishRecording()
		{
			if (Recording)
			{
				captureA?.EndRecording();
				captureB?.EndRecording();
				captureA?.Finish(8000);
				captureB?.Finish(8000);
			}
			if ((captureA != null && captureA.Take != null) || (captureB != null && captureB.Take != null))
			{
				CompleteTakes(false);
			}
		}

		private void CompleteTakes(bool load)
		{
			var cameras = new List<MotionCamera>();
			var takes = new List<WebcamTake>();
			foreach (MotionCamera camera in new[] { MotionCamera.A, MotionCamera.B })
			{
				WebcamCapture capture = Webcam(camera);
				if (capture != null && capture.Take != null)
				{
					cameras.Add(camera);
					takes.Add(capture.ConsumeTake());
				}
			}
			if (takes.Count == 0)
			{
				return;
			}
			double[] markers = WebcamCapture.SyncMarkers(takes.ConvertAll(take => take.Start).ToArray());
			for (int i = 0; i < takes.Count; i++)
			{
				VideoSource source = Source(cameras[i]);
				WebcamCapture capture = Webcam(cameras[i]);
				source.Path = takes[i].Path;
				source.Recorded = true;
				source.Marker = markers[i];
				source.Duration = takes[i].Duration;
				source.FrameRate = capture.Fps > 0 ? capture.Fps : WebcamFps;
				source.ResultPath = "";
				source.Signature = "";
				source.PromptId = "";
				source.Error = "";
				source.State = "Recorded";
				if (cameras[i] == MotionCamera.A)
				{
					clipA = null;
				}
				else
				{
					clipB = null;
				}
			}
			raw = merged = null;
			resultDirty = false;
			Session.Merge.Aligned = false;
			if (Session.Maximum > Session.Minimum)
			{
				Session.Start = Session.Minimum;
				Session.End = Session.Maximum;
			}
			Session.Time = Session.Start;
			Save();
			if (!load)
			{
				return;
			}
			foreach (MotionCamera camera in cameras)
			{
				SourcePreview(camera).Load(Source(camera).Path);
				Webcam(camera).Dispose();
				if (camera == MotionCamera.A)
				{
					captureA = null;
				}
				else
				{
					captureB = null;
				}
			}
			Build(false);
			status = "Recorded camera " + string.Join(" + ", cameras) + ". Review the take, process it, or delete it and record again.";
			progress = 0;
			RefreshPreviews();
			Seek(Session.Start);
			Invalidate();
		}

		internal void DeleteTake(MotionCamera camera, bool ask)
		{
			RequireIdle();
			VideoSource source = Source(camera);
			if (!source.Recorded || source.Path.Length == 0)
			{
				throw new InvalidOperationException("Camera " + camera + " has no recorded take.");
			}
			if (ask && !EditorUtility.DisplayDialog("Delete take", "Delete " + Path.GetFileName(source.Path) + " from disk?", "Delete", "Cancel"))
			{
				return;
			}
			playing = false;
			SourcePreview(camera).Load("");
			if (File.Exists(source.Path))
			{
				File.Delete(source.Path);
			}
			source.Path = "";
			source.Recorded = false;
			source.Duration = 0;
			source.Marker = 0;
			source.ResultPath = "";
			source.Signature = "";
			source.PromptId = "";
			source.Error = "";
			source.State = "Empty";
			if (camera == MotionCamera.A)
			{
				clipA = null;
				webcamA = true;
			}
			else
			{
				clipB = null;
				webcamB = true;
			}
			InvalidateCapture();
			Build(false);
			status = "Take deleted. Record again when ready.";
			progress = 0;
		}

		private void ProcessCameras(bool a, bool b)
		{
			if (SessionPath.Length == 0)
			{
				ChooseSession();
				if (SessionPath.Length == 0)
				{
					return;
				}
			}
			Observe(ProcessAsync(a, b));
		}

		public Task ProcessAsync(bool a, bool b, CancellationToken cancellationToken = default)
		{
			return RunOperationAsync("Capture", async token =>
			{
				if (SessionPath.Length == 0 || (!a && !b) || (b && !Session.TwoCameras))
				{
					throw new InvalidOperationException("Save a session and select an enabled camera before capturing.");
				}
				Session.ValidateRange();
				ComfyLayout layout = await ComfyInstaller.Prepare(Session.Settings, Report, token);
				await ComfyInstaller.EnsureRunning(layout, Session.Settings.Port, Report, token);
				var pipeline = new MotionPipeline { Progress = Report, SaveSession = Save };
				if (a)
				{
					clipA = await pipeline.Convert(Session, Session.A, "A", token);
				}
				if (b)
				{
					clipB = await pipeline.Convert(Session, Session.B, "B", token);
				}
				if (Session.TwoCameras && Current())
				{
					MotionMath.Align(clipA, clipB, Session.Merge);
				}
				Rebuild();
				Seek(Session.Start);
			}, cancellationToken);
		}

		public Task PrepareAsync(CancellationToken cancellationToken = default)
		{
			return RunOperationAsync("Prepare", async token =>
			{
				ComfyLayout layout = await ComfyInstaller.Prepare(Session.Settings, Report, token);
				await ComfyInstaller.EnsureRunning(layout, Session.Settings.Port, Report, token);
			}, cancellationToken);
		}

		private void Run(Func<CancellationToken, Task> action) => Observe(RunOperationAsync("Prepare", action, CancellationToken.None));

		internal static async void Observe(Task task)
		{
			try
			{
				await task;
			}
			catch (Exception)
			{
			}
		}

		private async Task RunOperationAsync(string name, Func<CancellationToken, Task> action, CancellationToken cancellationToken)
		{
			if (operation != null)
			{
				throw new InvalidOperationException("A Video Motion operation is already running.");
			}
			if (Recording)
			{
				throw new InvalidOperationException("Stop the webcam recording first.");
			}
			playing = false;
			error = "";
			operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			Session.Job = new MotionJobStatus { Id = Guid.NewGuid().ToString("N"), Operation = name, State = "Running", StartedUtc = DateTime.UtcNow.ToString("O") };
			try
			{
				Save();
				operation.Token.ThrowIfCancellationRequested();
				await action(operation.Token);
				Session.Job.State = "Succeeded";
				Session.Job.Progress = 1;
			}
			catch (OperationCanceledException)
			{
				status = "Cancelled. Saved camera chunks can be resumed.";
				Session.Job.State = "Cancelled";
				throw;
			}
			catch (Exception exception)
			{
				error = exception.Message;
				status = "Operation failed";
				Session.Job.State = "Failed";
				Session.Job.Error = exception.Message;
				Debug.LogException(exception);
				throw;
			}
			finally
			{
				operation.Dispose();
				operation = null;
				Session.Job.Message = status;
				Session.Job.FinishedUtc = DateTime.UtcNow.ToString("O");
				Save();
				if (!closed)
				{
					RefreshPreviews();
					Invalidate();
				}
			}
		}

		private void ScheduleMerge()
		{
			mergeDirty = true;
			rebuildAt = EditorApplication.timeSinceStartup + 0.25;
		}

		public void Rebuild() => Build(true);

		private void Build(bool write)
		{
			mergeDirty = false;
			raw = null;
			bool current = Current();
			if (current && (!Session.TwoCameras || Session.Merge.Aligned))
			{
				raw = MotionMath.Merge(clipA, Session.TwoCameras ? clipB : null, Session.Merge);
			}
			if (clipA == null)
			{
				Session.Ground.Estimated = false;
			}
			else
			{
				MotionFloor.Estimate(raw ?? clipA, Session.Ground);
			}
			ApplyGround(write);
			if (raw != null)
			{
				status = "Result ready";
				progress = 1;
			}
			else if (clipA != null && !current)
			{
				status = "Sources, markers, range or inference settings changed. Process the affected cameras again.";
				progress = 0;
			}
			else if (clipA != null)
			{
				status = "Align the cameras to build the result.";
				progress = 0;
			}
		}

		private void ApplyGround(bool write)
		{
			MotionFloor.Compose(Session.Ground);
			merged = raw == null ? null : MotionFloor.Apply(raw, Session.Ground);
			RefreshPreviews();
			if (write)
			{
				FlushResult();
			}
			else
			{
				resultDirty = true;
				flushAt = EditorApplication.timeSinceStartup + 1.5;
			}
			Invalidate();
		}

		private void FlushResult()
		{
			resultDirty = false;
			if (merged != null && Session.OutputPath.Length > 0)
			{
				MotionStore.Save(Path.Combine(Session.OutputPath, "result.json"), merged);
			}
			Save();
		}

		internal void PrepareExport()
		{
			RequireCurrent();
			if (mergeDirty)
			{
				Build(false);
			}
			if (merged == null || (Session.TwoCameras && !Session.Merge.Aligned))
			{
				throw new InvalidOperationException("Align and merge the camera captures before exporting.");
			}
		}

		private bool Current()
		{
			return Current(Session.A, clipA) && (!Session.TwoCameras || Current(Session.B, clipB));
		}

		private bool Current(VideoSource source, MotionClipData clip)
		{
			return clip != null && File.Exists(source.Path) && clip.SourceSignature == MotionStore.Signature(source, Session);
		}

		private void RequireCurrent()
		{
			if (!Current())
			{
				throw new InvalidOperationException("Sources, markers, range or inference settings changed. Process the affected cameras again.");
			}
		}

		private void LoadVideos()
		{
			videoA.Load(Session.A.Path);
			videoB.Load(Session.B.Path);
		}

		private void RefreshPreviews()
		{
			if (closed)
			{
				return;
			}
			preview.Set(0, clipA);
			preview.Set(1, clipB);
			preview.Set(2, merged);
		}

		public void LoadSession(string path)
		{
			RequireIdle();
			MotionSession loaded = MotionStore.Read<MotionSession>(path);
			if (loaded.Version != 1)
			{
				throw new FormatException("Unsupported session version.");
			}
			Session = loaded;
			if (Session.Job == null)
			{
				Session.Job = new MotionJobStatus();
			}
			if (Session.Job.State == "Running")
			{
				Session.Job.State = "Interrupted";
				Session.Job.Message = "Reopen capture processing to resume saved chunks.";
			}
			SessionPath = Path.GetFullPath(path);
			EditorPrefs.SetString("VideoMotion.LastSession", SessionPath);
			clipA = File.Exists(Session.A.ResultPath) ? MotionStore.ReadClip(Session.A.ResultPath) : null;
			clipB = File.Exists(Session.B.ResultPath) ? MotionStore.ReadClip(Session.B.ResultPath) : null;
			raw = merged = null;
			resultDirty = false;
			LoadVideos();
			RefreshPreviews();
			Try(() => Build(false));
			Seek(Session.Time);
		}

		private void ChooseSession()
		{
			string path = EditorUtility.SaveFilePanel("Save motion session", SessionPath.Length > 0 ? Path.GetDirectoryName(SessionPath) : "", "capture.vmsession", "json");
			if (path.Length == 0)
			{
				return;
			}
			SessionPath = path;
			Session.Name = Path.GetFileNameWithoutExtension(path).Replace(".vmsession", "");
			Session.OutputPath = Path.Combine(Path.GetDirectoryName(path), Session.Name + "-motion");
			Directory.CreateDirectory(Session.OutputPath);
			EditorPrefs.SetString("VideoMotion.LastSession", path);
			Save();
		}

		public void Save()
		{
			if (!string.IsNullOrEmpty(SessionPath))
			{
				MotionStore.Save(SessionPath, Session);
			}
		}

		public void Seek(double time)
		{
			Session.Time = Math.Max(Session.Minimum, Math.Min(Session.Maximum, time));
			videoA.Seek(Session.A.Marker + Session.Time);
			if (Session.TwoCameras)
			{
				videoB.Seek(Session.B.Marker + Session.Time);
			}
		}

		public void RequireIdle()
		{
			if (Busy)
			{
				throw new InvalidOperationException("Wait for or cancel the current Video Motion job before changing its inputs.");
			}
			if (Recording)
			{
				throw new InvalidOperationException("Stop the webcam recording first.");
			}
		}

		public void CancelJob(string id)
		{
			if (Session.Job.Id != id)
			{
				throw new ArgumentException("The job ID does not match this session.", nameof(id));
			}
			operation?.Cancel();
		}

		internal VideoPreview SourcePreview(MotionCamera camera) => camera == MotionCamera.A ? videoA : videoB;
		internal MotionClipData Capture(MotionView view) => view == MotionView.A ? clipA : view == MotionView.B ? clipB : merged;

		internal void ChangeSource(MotionCamera camera, string path)
		{
			RequireIdle();
			VideoSource source = camera == MotionCamera.A ? Session.A : Session.B;
			source.Path = path;
			source.Recorded = false;
			source.Marker = 0;
			source.Duration = 0;
			source.FrameRate = 0;
			source.ResultPath = "";
			source.State = "Loaded";
			if (camera == MotionCamera.A)
			{
				clipA = null;
				webcamA = false;
			}
			else
			{
				clipB = null;
				webcamB = false;
			}
			SourcePreview(camera).Load(path);
			InvalidateCapture();
		}

		public void InvalidateCapture()
		{
			RequireIdle();
			playing = false;
			Session.Merge.Aligned = false;
			raw = merged = null;
			RefreshPreviews();
			Save();
		}

		public void AlignAndMerge()
		{
			RequireIdle();
			RequireCurrent();
			if (Session.TwoCameras)
			{
				MotionMath.Align(clipA, clipB, Session.Merge);
			}
			Rebuild();
		}

		public void SetPlayback(bool enabled, float speed = 1, bool loop = true)
		{
			if (!MotionClipData.Finite(speed) || speed < 0.1f || speed > 2)
			{
				throw new ArgumentOutOfRangeException(nameof(speed));
			}
			Session.Speed = speed;
			Session.Loop = loop;
			accumulated = 0;
			if (enabled && (Session.Time < Session.Start || Session.Time >= Session.End))
			{
				Seek(Session.Start);
			}
			playing = enabled;
		}

		public void SetPreview(MotionView view, bool sourceCamera = false, bool body = true, bool skeleton = true)
		{
			if (!Enum.IsDefined(typeof(MotionView), view))
			{
				throw new ArgumentOutOfRangeException(nameof(view));
			}
			resultMode = (int)view;
			preview.Mode = resultMode;
			preview.SourceCamera = sourceCamera;
			preview.ShowBody = body;
			preview.ShowBones = skeleton;
			Invalidate();
		}

		public void SetGround(bool level, float pitch, float roll, float height)
		{
			RequireIdle();
			if (!MotionClipData.Finite(pitch) || !MotionClipData.Finite(roll) || !MotionClipData.Finite(height) || Mathf.Abs(pitch) > 20 || Mathf.Abs(roll) > 20 || Mathf.Abs(height) > 0.3f)
			{
				throw new ArgumentOutOfRangeException(nameof(pitch), "Use pitch and roll in [-20,20] degrees and height in [-0.3,0.3] m.");
			}
			Session.Ground.Level = level;
			Session.Ground.Pitch = pitch;
			Session.Ground.Roll = roll;
			Session.Ground.Height = height;
			ApplyGround(true);
		}

		internal MotionFrame Frame(MotionView view, double time)
		{
			MotionFrame frame = MotionMath.Sample(Capture(view), time - Session.Start);
			if (view != MotionView.Result && frame.Valid)
			{
				MotionFloor.Place(frame, view == MotionView.B, Session.Merge, Session.Ground);
			}
			return frame;
		}

		public void SetOrbit(float yaw, float pitch, float distance)
		{
			preview.SetOrbit(yaw, pitch, distance);
			Invalidate();
		}

		public void ResetOrbit()
		{
			preview.ResetOrbit();
			Invalidate();
		}

		public MotionEditorStatus GetStatus()
		{
			int invalid = 0;
			if (merged != null)
			{
				foreach (MotionFrame frame in merged.Frames)
				{
					invalid += frame.Valid ? 0 : 1;
				}
			}
			return new MotionEditorStatus
			{
				SessionPath = SessionPath, Busy = Busy, Playing = playing, Time = Session.Time,
				PreviewYaw = preview.Yaw, PreviewPitch = preview.Pitch, PreviewDistance = preview.Distance,
				CameraAReady = videoA.Ready, CameraBReady = videoB.Ready,
				CameraATime = double.IsNaN(videoA.DisplayTime) ? -1 : videoA.DisplayTime,
				CameraBTime = double.IsNaN(videoB.DisplayTime) ? -1 : videoB.DisplayTime,
				Synchronizing = videoA.Seeking || (Session.TwoCameras && videoB.Seeking),
				CameraAError = videoA.Error, CameraBError = videoB.Error,
				CameraAState = Session.A.State, CameraBState = Session.B.State,
				Recording = Recording,
				RecordingSeconds = Math.Max(captureA != null && captureA.Recording ? captureA.RecordedSeconds : 0, captureB != null && captureB.Recording ? captureB.RecordedSeconds : 0),
				WebcamA = captureA?.Device.Name ?? "", WebcamB = captureB?.Device.Name ?? "",
				WebcamAReady = captureA != null && captureA.Ready, WebcamBReady = captureB != null && captureB.Ready,
				WebcamError = string.Join("\n", Array.FindAll(new[] { webcamError, captureA?.Error ?? "", captureB?.Error ?? "" }, text => text.Length > 0)),
				FramesA = clipA?.Frames.Length ?? 0, FramesB = clipB?.Frames.Length ?? 0,
				ResultFrames = merged?.Frames.Length ?? 0, InvalidResultFrames = invalid,
				JointNames = clipA == null ? Array.Empty<string>() : (string[])clipA.Rig.Names.Clone(),
				Aligned = Session.Merge.Aligned, AlignmentRms = Session.Merge.Residual,
				Ground = JsonUtility.FromJson<MotionGround>(JsonUtility.ToJson(Session.Ground)),
				ResultPath = merged == null ? "" : Path.Combine(Session.OutputPath, "result.json"),
				Error = error, Job = JsonUtility.FromJson<MotionJobStatus>(JsonUtility.ToJson(Session.Job))
			};
		}

		private void Keyboard()
		{
			Event value = Event.current;
			if (value.type != EventType.KeyDown || EditorGUIUtility.editingTextField)
			{
				return;
			}
			switch (value.keyCode)
			{
				case KeyCode.Space:
					playing = !playing;
					break;
				case KeyCode.LeftArrow:
					playing = false;
					Seek(Session.Time - 1.0 / Session.Settings.Fps);
					break;
				case KeyCode.RightArrow:
					playing = false;
					Seek(Session.Time + 1.0 / Session.Settings.Fps);
					break;
				case KeyCode.Home:
					Seek(Session.Start);
					break;
				default:
					return;
			}
			value.Use();
		}

		private void Report(string message, float value)
		{
			status = message;
			progress = value;
			if (operation != null)
			{
				Session.Job.Message = message;
				Session.Job.Progress = value;
			}
			if (!closed)
			{
				Invalidate();
			}
		}

		private void Try(Action action)
		{
			try
			{
				error = "";
				action();
			}
			catch (Exception exception)
			{
				error = exception.Message;
				Debug.LogException(exception);
			}
		}
	}
}
