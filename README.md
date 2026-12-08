# Video Motion Studio

Standalone Unity Editor package (`com.elmortem.video-motion`) for local video motion capture with one or two static cameras. Requires Unity 6 on Windows, a local CUDA-capable ComfyUI installation and disk space for missing models. URP preview uses its Lit shader. No game or SuperApp dependency.

![Video Motion Studio: two synchronized cameras, the merged body on the estimated floor and both camera frustums](Docs/images/window.png)

## Install

The package is not in the repository root, so the git URL must contain `?path=`.

1. **Window → Package Manager → + → Add package from git URL...**
   ```text
   https://github.com/elmortem/videomotion.git?path=VideoMotionUnity/Packages/com.elmortem.video-motion
   ```
2. Or add the dependency to `Packages/manifest.json`:
   ```json
   {
     "dependencies": {
       "com.elmortem.video-motion": "https://github.com/elmortem/videomotion.git?path=VideoMotionUnity/Packages/com.elmortem.video-motion"
     }
   }
   ```

Append `#<tag or commit>` to the URL to pin a version. Package Manager installs `com.unity.nuget.newtonsoft-json` as a dependency.

## Usage

Open **Tools → Video Motion Studio**. Select your ComfyUI installation and choose **Prepare ComfyUI**. The package reuses matching models and downloads missing pinned models with SHA256 verification. Its dedicated worker, input, output, nodes and logs live in `<ComfyUI>/.video-motion`; default port 8197. Existing ComfyUI processes and custom nodes are not stopped or replaced.

Load camera A. For two cameras enable the option and load B. Both cameras must remain static and show the same single person, ideally including the entire body and feet. Use source sliders and frame buttons to select the same visible event in both videos (a clap or flash works), then set each sync marker. Timeline zero is that event. Select the shared range and process. Decoding retains original presentation timestamps; variable-frame-rate sources are sampled onto a common output frame rate.

To record straight from a webcam, switch a camera panel from **File** to **Webcam**. Choose the device and the size (640×480, 1280×720 or 1920×1080); the live picture appears after about a second. Press **● Record**, perform, press **■ Stop**. The take becomes the panel's video and the range covers it: review it with the source slider and the shared transport, process it, or press **Delete take** to remove the file and record again. With two cameras and two webcams, one Record starts both and the sync markers come from the shared system clock, so no clap is needed; identical webcam models are told apart. Recording runs in its own process through the ComfyUI Python (PyAV and DirectShow) at the camera's own rate, independent of Editor focus. Frames get system-clock timestamps, because many webcams lower their real frame rate in dim light while their own timestamps keep counting the nominal rate; the panel shows the measured rate. Takes are H.264 MP4 files in `<session>-motion/recordings`. **Mirror** flips only the live picture, never the recording. Save the session before recording; closing the window or reloading scripts finishes the current take. Audio is not recorded.

Long ranges are processed in resumable five-second chunks. Closing the window cancels the current operation while keeping saved chunks and source results. Reopen the session and process the affected source to continue. Source files are only read. Intermediate source copies and outputs are retained under the managed worker directory.

The result view supports A, B, merged result and comparison. Blue is A, orange is B, green is the result. Toggle the body, skeleton, floor grid and camera frustums. Drag the model in the desired direction with either mouse button; scroll to zoom. **Reset view** restores the front orbit. **Source camera** compares against the source angle: the floor grid is drawn in perspective from that camera, so you can compare it with the floor in the video. Space toggles playback, Left/Right step an output frame, Home returns to the range start. Source-specific controls are for marker placement; the shared transport synchronizes both sources.

| Compare: A, B and the result | Source camera: the result over camera A's view |
|---|---|
| ![Skeletons of camera A, camera B and the merged result](Docs/images/compare.png) | ![The merged body and floor grid seen from camera A](Docs/images/source-camera.png) |

Source preview runs local PyAV decoders using the selected ComfyUI Python. It works in Edit Mode without importing videos into Assets or entering Play Mode. Both source frames are committed together, and the pose follows their actual timestamps. During slow decoding playback can skip display frames to keep up with the timeline; the saved motion retains every output frame.

Version 0.2.0 levels captures onto the floor, draws the floor and both cameras, and stops copying the source video to the worker for every capture setting. A capture only goes stale when its inference inputs change (source file, marker, range, FPS, resolution, hand refinement, FOV); worker port, batch size and paths no longer invalidate it. Captures saved by 0.1.x are processed once more. The preview repaints only when something changes, and the result file is written shortly after slider edits instead of on every change.

The two-camera fit estimates a fixed rotation, translation and scale from independently reconstructed poses. This is not calibrated stereo triangulation. Check the alignment RMS and compare both reconstructions. Camera B contribution controls the blend; individual joint overrides support corrections. No calibrated joint confidence is claimed. Result bone lengths stay fixed. Smoothing and weights operate on saved captures without repeating inference.

Each reconstruction is made in its own camera coordinates, so a camera looking down tilts the whole motion. The **Floor** section estimates the floor from the body after every capture or merge. "Up" is the average direction from the supporting soles to the pelvis over the frames where the person stands upright, corrected by the pelvis offset over the feet in the rest pose. The floor height is the median sole height at foot contacts (slow, lowest feet). With **Level to floor** enabled, the result is rotated and moved so that the floor is the plane Y = 0 and the pelvis starts above the origin. Camera A then looks along +Z in floor coordinates. Exports and `result.json` use these floor coordinates. Disable leveling to keep camera A coordinates; the grid then shows the estimated floor around the untouched motion. The section shows the estimated camera height and tilt, the number and spread of contacts and the share of upright frames. Pitch, roll and height corrections adjust the floor by hand, for example when the clip contains few upright frames. Leveling is a rigid transform; it does not pin feet or change steps and jumps.

The floor comes from the reconstructed body, not from scene geometry. When cameras look down steeply, the reconstruction can lean the body a few degrees relative to the real floor. Body-based leveling keeps the motion upright, and the Source camera grid shows the remaining difference from the visible floor.

Missing detections remain on the timeline. Gaps up to 0.2 seconds can be interpolated; a longer gap blocks continuous BVH/Unity export. Motion JSON retains invalid frames. Choose a clean subrange or use the other camera to cover a gap.

Exports: motion JSON with metres/Unity floor coordinates and the camera A pose, BVH with metres/right-handed Y-up, and a Unity AnimationClip with its own MHR rig prefab and body. These outputs do not retarget onto game characters. Unity exports choose unused asset names. Session settings and source paths are stored in a `.json` file chosen by the user, with results alongside it.

Errors appear in the window. Worker and installation logs are in `.video-motion/worker.log` and `.video-motion/install.log`. Reduce GPU batch or resolution after an out-of-memory error. If the port belongs to another server, choose an unused port. Model downloads can resume from `.partial` files.

## Documentation

- [Scripting API](Docs/scripting-api.md) — public Roslyn-compatible C# API for agents and Editor scripts: session creation, video loading, markers, range, async jobs, progress, cancellation, merge, floor, preview and export. Entry point: `VideoMotion.VideoMotionApi`.
- [Third-party component sources](Docs/third-party.md).
- [Window UX](Docs/ux/video-motion-studio.md).
- [Known defects](Docs/debts.md).

## Repository layout

| Path | Content |
|---|---|
| `Docs/` | Documentation. |
| `VideoMotionUnity/` | Unity 6000.4 URP development project: package tests and validation. |
| `VideoMotionUnity/Packages/com.elmortem.video-motion/` | The package. |

Open `VideoMotionUnity` in Unity 6000.4 and run **Window → General → Test Runner → EditMode** to test the package. Git ignores `VideoMotionUnity/Samples/` (sample videos) and `VideoMotionUnity/Evidence/` (sessions and capture outputs).

## Sample videos

The screenshots and the two-camera validation use the FreeMoCap sample recording `sesh_2022-09-19_16_16_50_in_class_jsm` by the [FreeMoCap Project](https://freemocap.org). It is published under [AGPL-3.0](https://www.gnu.org/licenses/agpl-3.0.html) in [freemocap/sample-session-data](https://github.com/freemocap/sample-session-data) and as [Freemocap Sample Data](https://doi.org/10.6084/m9.figshare.23582268) on Figshare (uploaded by Philip Queen). The videos are not part of this repository.

To repeat the validation, download `freemocap_sample_data.zip` from Figshare and put two files into `VideoMotionUnity/Samples/`:

| File | Source | Camera | Sync marker |
|---|---|---|---|
| `freemocap-cam1.mp4` | `synchronized_videos/..._Cam1.mp4` unchanged | A | 18.0 s |
| `freemocap-cam3-shifted.mp4` | `synchronized_videos/..._Cam3.mp4` without its first 1.2 s, to test synchronization | B | 16.8 s |

```text
ffmpeg -ss 1.2 -i sesh_2022-09-19_16_16_50_in_class_jsm_synced_Cam3.mp4 -an freemocap-cam3-shifted.mp4
```

## License

Video Motion Studio is licensed under the [Apache License 2.0](LICENSE); see also [NOTICE](NOTICE). The screenshots in `Docs/images` show frames of the FreeMoCap sample recording and are distributed under AGPL-3.0, not under the Apache License.
