# Video Motion Studio

Public Editor API: `VideoMotion.VideoMotionApi`, assembly `VideoMotion.Editor`, API version 1.
Call on the Editor main thread through Roslyn; no reflection, Bridge dependency or Play Mode is needed.

- Use `CreateSession(path, new MotionSettings { ComfyRoot = path }, twoCameras)` or `OpenSession(path)`.
- `await LoadVideoAsync(MotionCamera.A, videoPath, markerSeconds, token)`, similarly B.
- Webcam instead of a file: `await OpenWebcamAsync(MotionCamera.A, nameOrId, 1280, 720, token)`, `StartRecording()`, `await StopRecordingAsync(token)` returns take paths already loaded as sources with sync markers and the full range; `DeleteTake(camera)` removes a take. `await GetWebcamsAsync(token)` lists devices.
- `SetRange(start, end)` uses seconds relative to the shared marker.
- `await CaptureAsync(true, twoCameras, token)` prepares dependencies, processes each source and merges.
- Alternatively `BeginCapture(...)` returns a job ID. Poll `GetStatusJson()` or `await WaitAsync(id, token)`; inspect the terminal state. `Cancel(id)` cancels the job. Cancelling a wait only cancels the wait.
- `SetBlend(weightB, smoothingRadius)`, `SetJointWeight(jointName, weightB)` and `AlignAndMerge()` reuse captures.
- The floor is estimated automatically; `SetGround(level, pitchDegrees, rollDegrees, height)` toggles leveling and applies manual corrections. `GetStatus().Ground` returns the estimate and the camera A height and tilt. `GetFrame` and exports use floor coordinates while leveling is on.
- `Seek(time)`, `SetPlayback(playing)`, `SetPreview(MotionView.Result)` control review.
- `SetOrbit(yawDegrees, pitchDegrees, distance)` and `ResetOrbit()` control the preview camera; status returns its angles and distance.
- `ExportJson(path)`, `ExportBvh(path)`, `ExportUnity("Assets/.../capture.anim")` return output paths.

`GetSession()` and `GetStatus()` return detached snapshots. Input changes while busy are rejected. Reloading an unfinished job marks it Interrupted; repeat capture to resume saved chunks.
See [complete API and Roslyn example](https://github.com/elmortem/videomotion/blob/main/Docs/scripting-api.md).
