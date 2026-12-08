using System;
using UnityEditor;
using UnityEngine;

namespace VideoMotion
{
	public sealed class MotionPreview : IDisposable
	{
		private static readonly Color Background = new Color(0.055f, 0.066f, 0.085f);
		private readonly PreviewRenderUtility renderer;
		private readonly MotionRigView[] views = new MotionRigView[3];
		private readonly MotionClipData[] clips = new MotionClipData[3];
		private readonly MotionFloorView floor;
		private Vector2 orbit = new Vector2(10, 0);
		private float distance = 4;
		private Vector3 pan;
		private bool panning;
		public int Mode = 2;
		public bool SourceCamera;
		public bool ShowBody = true;
		public bool ShowBones = true;
		public bool ShowFloor = true;
		public bool ShowCameras = true;
		public Texture LastTexture;
		public float Yaw => orbit.y;
		public float Pitch => orbit.x;
		public float Distance => distance;

		public void SetOrbit(float yaw, float pitch, float radius)
		{
			if (!MotionClipData.Finite(yaw) || !MotionClipData.Finite(pitch) || !MotionClipData.Finite(radius) || pitch < -85 || pitch > 85 || radius < 0.3f || radius > 30)
			{
				throw new ArgumentOutOfRangeException("Orbit", "Use finite yaw, pitch in [-85,85] and distance in [0.3,30].");
			}
			orbit = new Vector2(pitch, Mathf.Repeat(yaw + 180, 360) - 180);
			distance = radius;
			SourceCamera = false;
		}

		public Vector3 Pan => pan;

		public void ResetOrbit()
		{
			SetOrbit(0, 10, 4);
			pan = Vector3.zero;
		}

		public MotionPreview()
		{
			renderer = new PreviewRenderUtility();
			renderer.camera.nearClipPlane = 0.01f;
			renderer.camera.farClipPlane = 200;
			renderer.camera.clearFlags = CameraClearFlags.Color;
			renderer.camera.backgroundColor = Background;
			renderer.lights[0].intensity = 1.3f;
			renderer.lights[0].transform.rotation = Quaternion.Euler(45, 30, 0);
			renderer.lights[1].intensity = 0.8f;
			renderer.ambientColor = new Color(0.35f, 0.35f, 0.35f);
			floor = new MotionFloorView(Background);
			renderer.AddSingleGO(floor.Root);
		}

		public void Set(int index, MotionClipData clip)
		{
			if (clips[index] == clip)
			{
				return;
			}
			if (clip != null && views[index] != null && clips[index].Rig == clip.Rig)
			{
				clips[index] = clip;
				return;
			}
			views[index]?.Dispose();
			views[index] = null;
			clips[index] = clip;
			if (clip != null)
			{
				views[index] = new MotionRigView(clip.Rig, index == 0 ? new Color(0.23f, 0.65f, 0.95f) : index == 1 ? new Color(1, 0.62f, 0.25f) : new Color(0.55f, 0.88f, 0.65f), true);
				renderer.AddSingleGO(views[index].Root);
			}
		}

		public void Draw(Rect area, double time, MergeSettings alignment, MotionGround ground)
		{
			Event current = Event.current;
			int control = GUIUtility.GetControlID("VideoMotionOrbit".GetHashCode(), FocusType.Passive, area);
			if (!SourceCamera)
			{
				if (current.type == EventType.MouseDown && area.Contains(current.mousePosition) && current.button <= 2)
				{
					GUIUtility.hotControl = control;
					panning = current.button == 2 || (current.button == 0 && current.shift);
					current.Use();
				}
				if (current.type == EventType.MouseDrag && GUIUtility.hotControl == control)
				{
					if (panning)
					{
						Quaternion view = Quaternion.Euler(orbit.x, orbit.y, 0);
						float unitsPerPixel = 2 * distance * Mathf.Tan(35 * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, area.height);
						pan += (view * Vector3.left * current.delta.x + view * Vector3.up * current.delta.y) * unitsPerPixel;
						pan = Vector3.ClampMagnitude(pan, 10);
					}
					else
					{
						SetOrbit(orbit.y + current.delta.x * 0.5f, Mathf.Clamp(orbit.x + current.delta.y * 0.5f, -85, 85), distance);
					}
					current.Use();
				}
				if (current.type == EventType.MouseUp && GUIUtility.hotControl == control)
				{
					GUIUtility.hotControl = 0;
					current.Use();
				}
				if (current.type == EventType.ScrollWheel && area.Contains(current.mousePosition))
				{
					distance = Mathf.Clamp(distance * Mathf.Exp(current.delta.y * 0.05f), 0.3f, 30);
					current.Use();
				}
			}
			if (current.type != EventType.Repaint)
			{
				return;
			}
			Vector3 center = Vector3.up;
			bool any = false;
			for (int i = 0; i < views.Length; i++)
			{
				if (views[i] == null)
				{
					continue;
				}
				bool selected = Mode == 3 || Mode == i;
				MotionFrame frame = selected ? MotionMath.Sample(clips[i], time) : new MotionFrame();
				if (i < 2 && frame.Valid)
				{
					MotionFloor.Place(frame, i == 1, alignment, ground);
				}
				views[i].Apply(frame, ShowBody && Mode != 3, ShowBones || Mode == 3);
				if (frame.Valid)
				{
					center = frame.Positions[0] + Vector3.up * 0.15f;
					any = true;
				}
			}
			if (!any)
			{
				EditorGUI.DrawRect(area, Background);
				GUI.Label(area, "No pose at this time", EditorStyles.centeredGreyMiniLabel);
				return;
			}
			bool placed = Mode != 1 || alignment.Aligned;
			floor.SetFloor(ShowFloor && ground.Estimated && placed, ground.FloorRotation, ground.FloorPosition, center);
			for (int i = 0; i < 2; i++)
			{
				MotionClipData source = clips[i];
				bool posed = MotionFloor.CameraPose(i == 1, alignment, ground, out Vector3 position, out Quaternion rotation);
				bool visible = ShowCameras && !SourceCamera && source != null && posed && placed && source.Width > 0 && source.Height > 0;
				floor.SetCamera(i, visible, position, rotation, visible ? source.Fov : 0, visible ? (float)source.Width / source.Height : 0);
			}
			Rect imageArea = area;
			MotionClipData cameraClip = Mode == 1 ? clips[1] : clips[0];
			if (SourceCamera && cameraClip != null && cameraClip.Width > 0 && cameraClip.Height > 0)
			{
				float aspect = (float)cameraClip.Width / cameraClip.Height;
				float width = Mathf.Min(area.width, area.height * aspect);
				float height = width / aspect;
				imageArea = new Rect(area.center.x - width / 2, area.center.y - height / 2, width, height);
				EditorGUI.DrawRect(area, Color.black);
			}
			renderer.BeginPreview(imageArea, GUIStyle.none);
			if (SourceCamera)
			{
				MotionFloor.CameraPose(Mode == 1, alignment, ground, out Vector3 position, out Quaternion rotation);
				renderer.camera.transform.SetPositionAndRotation(position, rotation);
				renderer.camera.fieldOfView = cameraClip == null ? 50 : cameraClip.Fov;
			}
			else
			{
				Quaternion rotation = Quaternion.Euler(orbit.x, orbit.y, 0);
				renderer.camera.transform.SetPositionAndRotation(center + pan + rotation * Vector3.back * distance, rotation);
				renderer.camera.fieldOfView = 35;
			}
			renderer.Render(true, !SourceCamera);
			LastTexture = renderer.EndPreview();
			GUI.DrawTexture(imageArea, LastTexture, ScaleMode.StretchToFill, false);
		}

		public void Dispose()
		{
			foreach (MotionRigView view in views)
			{
				view?.Dispose();
			}
			floor.Dispose();
			renderer.Cleanup();
		}
	}
}
