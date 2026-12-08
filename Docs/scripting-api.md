# Scripting API, version 1

Entry point: `VideoMotion.VideoMotionApi` in `VideoMotion.Editor`. Call it on the Unity Editor main thread. Agent Bridge and a Unity CLI that executes Roslyn scripts inside the Editor can call the same methods. No Bridge dependency, reflection, UI clicks or modal dialogs are required. Public API inputs and outputs use package DTOs, Unity types and `Task`; no Newtonsoft types appear in the API.

`GetSession()` and `GetStatus()` return detached snapshots. Change inputs through the setters. Long operations reject concurrent input changes. A session holds one current job; its ID and terminal state are saved in the session. Reloading the assembly marks an unfinished job `Interrupted`. Call capture again to resume saved chunks; do not treat an interrupted job as success.

| Operation | API |
|---|---|
| Window | `OpenWindow()` |
| Create / reopen | `CreateSession(path, settings, twoCameras)`, `OpenSession(path)`, `SaveSession()` |
| Read configuration | `GetSession()` |
| Configure | `SetSettings(settings)`, `SetTwoCameras(enabled)` |
| Load and probe video | `await LoadVideoAsync(camera, path, marker, token)` |
| Webcam | `await GetWebcamsAsync(token)`, `await OpenWebcamAsync(camera, device, width, height, token)`, `CloseWebcam(camera)` |
| Record | `StartRecording()`, `await StopRecordingAsync(token)`, `DeleteTake(camera)` |
| Synchronize / select | `SetMarker(camera, sourceSeconds)`, `SetRange(start, end)` |
| Prepare dependencies | `await PrepareAsync(token)` or `BeginPrepare()` |
| Stop an idle owned worker | `await StopWorkerAsync(token)` |
| Capture | `await CaptureAsync(cameraA, cameraB, token)` or `BeginCapture(cameraA, cameraB)` |
| Poll / wait / cancel | `GetStatus()`, `GetStatusJson()`, `await WaitAsync(jobId, token)`, `Cancel(jobId)` |
| Merge without inference | `AlignAndMerge()`, `SetBlend(weightB, smoothRadius)`, `SetJointWeight(name, weightB)` |
| Floor | `SetGround(level, pitchDegrees, rollDegrees, height)`; estimate and camera pose in `GetStatus().Ground` |
| Preview | `Seek(timelineSeconds)`, `SetPlayback(playing, speed, loop)`, `SetPreview(view, sourceCamera, body, skeleton)` |
| Orbit camera | `SetOrbit(yawDegrees, pitchDegrees, distance)`, `ResetOrbit()`; angles and distance are in status |
| Inspect pose | `GetFrame(A/B/Result, timelineSeconds)`; joint names in status |
| Export | `ExportJson(path)`, `ExportBvh(path)`, `ExportUnity("Assets/.../capture.anim")` |

Timeline seconds are relative to the common sync marker. `GetFrame` accepts that same timeline, not the zero-based output frame time, and returns the pose as the preview shows it: with leveling on, A, B (after alignment) and the result are in floor coordinates. Unaligned B stays in its own camera coordinates. `SetGround` keeps the floor estimate and only changes leveling and the manual corrections: pitch and roll in [-20, 20] degrees, height in [-0.3, 0.3] m. `Ground.Estimated` is false until camera A has a capture. `Ground.Upright` is the share of upright frames the estimate relies on, `CameraHeight`, `CameraPitch` (positive = looking down) and `CameraRoll` describe camera A above the floor. Markers are times in the individual source files. A weight of `-1` clears a joint override. Source and result paths, frame counts, invalid-frame count, alignment RMS, decoded video times, synchronization state, progress and errors are available in the status DTO. `ExportUnity` returns the actual unique paths of the clip, rig prefab, mesh and material; existing assets are preserved.

`OpenWebcamAsync` switches the camera panel to its live webcam and returns after the first frame; `device` is a name or ID from `GetWebcamsAsync`, empty picks the first webcam for A and the second for B. Camera B needs two cameras enabled; a camera that holds a take must delete it first. `StartRecording` records every live webcam of a saved session at once. `StopRecordingAsync` waits for the files, makes each take the camera's source with the range over the whole take, waits for its preview and returns the paths. Takes recorded together get sync markers from their start times; a single take gets marker 0. `DeleteTake` removes a recorded take from disk and returns the panel to the live webcam; it refuses imported videos. Status reports `Recording`, `RecordingSeconds`, `WebcamA`, `WebcamB`, `WebcamAReady`, `WebcamBReady` and `WebcamError`. Other input changes are rejected while recording.

`CaptureAsync` and `PrepareAsync` propagate exceptions and cancellation. `BeginCapture` and `BeginPrepare` return immediately with a job ID; poll or await the ID and inspect the terminal state (`Succeeded`, `Failed`, `Cancelled`, `Interrupted`). Cancelling a `WaitAsync` token stops waiting only; use `Cancel(id)` to cancel processing. Polling does not consume or restart a job.

Example Agent Bridge task (`Task_VideoMotion.cs`; the class must match the file name):

```csharp
using System.Threading;
using System.Threading.Tasks;
using VideoMotion;

public static class Task_VideoMotion
{
	public static async Task<string> Run(CancellationToken cancellationToken)
	{
		VideoMotionApi.CreateSession(@"D:\Captures\take.vmsession.json",
			new MotionSettings { ComfyRoot = @"E:\AI\ComfyUI" }, true);
		await VideoMotionApi.LoadVideoAsync(MotionCamera.A, @"D:\Captures\a.mp4", 4.2, cancellationToken);
		await VideoMotionApi.LoadVideoAsync(MotionCamera.B, @"D:\Captures\b.mp4", 2.8, cancellationToken);
		VideoMotionApi.SetRange(0, 3);
		await VideoMotionApi.CaptureAsync(true, true, cancellationToken);
		VideoMotionApi.SetBlend(0.5f, 2);
		VideoMotionApi.SetPreview(MotionView.Compare);
		VideoMotionApi.Seek(1);
		VideoMotionApi.ExportBvh(@"D:\Captures\take.bvh");
		return VideoMotionApi.GetStatusJson();
	}
}
```

For a short command, replace the awaited capture with `string id = VideoMotionApi.BeginCapture(true, true);` and return `id`. Subsequent Roslyn commands can return `VideoMotionApi.GetStatusJson()`. Keep the Editor open while a job runs. Direct awaited captures can be put in an Agent Bridge coordination window when stable Unity inputs are required. Ordinary Play Mode is unnecessary.

To resume an existing session, call `OpenSession(path)` and capture the affected cameras. Reuse the existing source files and inference settings to reuse saved chunks. Use only camera A for single-camera sessions: `CaptureAsync(true, false)`.
