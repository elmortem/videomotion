using System;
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
		public bool Busy => operation != null;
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
			Try(FlushResult);
			EditorApplication.update -= Tick;
			videoA?.Dispose();
			videoB?.Dispose();
			preview?.Dispose();
			videoA = null;
			videoB = null;
			preview = null;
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
			bool changed = playing || now < dirtyUntil || state != shownState || !videoA.DisplayTime.Equals(shownA) || !videoB.DisplayTime.Equals(shownB);
			if (changed || ((operation != null || seeking) && now - lastRepaint > 0.1))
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
			using (new EditorGUI.DisabledScope(operation != null))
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
			using (new EditorGUI.DisabledScope(operation != null))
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
			using (new EditorGUI.DisabledScope(operation != null))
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
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			EditorGUILayout.BeginHorizontal();
			GUILayout.Label("CAMERA " + name, EditorStyles.boldLabel);
			using (new EditorGUI.DisabledScope(operation != null))
			{
				if (GUILayout.Button("Load video…", GUILayout.Width(105)))
				{
					string file = EditorUtility.OpenFilePanelWithFilters("Camera " + name, "", new[] { "Video", "mp4,mov,webm,mkv,avi", "All", "*" });
					if (file.Length > 0)
					{
						source.Path = file;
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
			GUILayout.Label(Path.GetFileName(source.Path), EditorStyles.miniLabel);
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
			using (new EditorGUI.DisabledScope(!video.Ready || operation != null))
			{
				EditorGUI.BeginChangeCheck();
				float local = EditorGUILayout.Slider("Source time", (float)video.Time, 0, (float)source.Duration);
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
			float time = EditorGUILayout.Slider("Timeline", (float)Session.Time, (float)Session.Minimum, (float)Math.Max(Session.Minimum, Session.Maximum));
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
			source.Marker = 0;
			source.Duration = 0;
			source.FrameRate = 0;
			source.ResultPath = "";
			source.State = "Loaded";
			if (camera == MotionCamera.A)
			{
				clipA = null;
			}
			else
			{
				clipB = null;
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
