using System;
using System.Collections.Generic;
using UnityEngine;

namespace VideoMotion
{
	public static class MotionFloor
	{
		private const float SoleBand = 0.02f;
		private const float JointBand = 0.1f;
		private const float SupportBand = 0.03f;
		private const float ContactBand = 0.04f;
		private const float ContactSpeed = 0.4f;
		private const int MaxSoles = 320;

		public static void Estimate(MotionClipData clip, MotionGround ground)
		{
			ground.Estimated = false;
			ground.Contacts = 0;
			ground.ContactSpread = 0;
			ground.Upright = 0;
			var valid = new List<int>();
			for (int f = 0; f < clip.Frames.Length; f++)
			{
				if (clip.Frames[f].Valid)
				{
					valid.Add(f);
				}
			}
			if (valid.Count == 0)
			{
				Compose(ground);
				return;
			}
			Soles(clip.Rig, out int[] joints, out float[] weights, out Vector3[] offsets, out bool[] left, out float standing, out Vector3 stance);
			var points = new Vector3[valid.Count][];
			var roots = new Vector3[valid.Count];
			for (int k = 0; k < valid.Count; k++)
			{
				MotionFrame frame = clip.Frames[valid[k]];
				roots[k] = frame.Positions[0] - frame.Rotations[0] * stance;
				points[k] = new Vector3[left.Length];
				for (int s = 0; s < left.Length; s++)
				{
					Vector3 sum = Vector3.zero;
					for (int i = s * 4; i < s * 4 + 4; i++)
					{
						sum += weights[i] * (frame.Rotations[joints[i]] * offsets[i] + frame.Positions[joints[i]]);
					}
					points[k][s] = sum;
				}
			}
			Vector3 up = Vertical(points, roots, standing, out float upright);
			var minima = new List<float>();
			var speeds = new List<float>();
			Contacts(clip, valid, points, left, up, minima, speeds);
			var sorted = new List<float>(speeds);
			sorted.Sort();
			float limit = Mathf.Max(ContactSpeed, Percentile(sorted, 0.3f));
			var slow = new List<float>();
			for (int i = 0; i < minima.Count; i++)
			{
				if (speeds[i] <= limit)
				{
					slow.Add(minima[i]);
				}
			}
			if (slow.Count == 0)
			{
				slow.AddRange(minima);
			}
			slow.Sort();
			float level = Percentile(slow, 0.1f);
			var contacts = new List<float>();
			foreach (float height in slow)
			{
				if (height <= level + ContactBand)
				{
					contacts.Add(height);
				}
			}
			float offset = Percentile(contacts, 0.5f);
			float spread = 0;
			foreach (float height in contacts)
			{
				spread += (height - offset) * (height - offset);
			}
			Vector3 root = clip.Frames[valid[0]].Positions[0];
			ground.Normal = up;
			ground.Offset = offset;
			ground.Anchor = root - (Vector3.Dot(up, root) - offset) * up;
			ground.Contacts = contacts.Count;
			ground.ContactSpread = Mathf.Sqrt(spread / contacts.Count);
			ground.Upright = upright;
			ground.Estimated = true;
			Compose(ground);
		}

		public static void Compose(MotionGround ground)
		{
			if (!ground.Estimated)
			{
				ground.Rotation = Quaternion.identity;
				ground.Translation = Vector3.zero;
				ground.FloorRotation = Quaternion.identity;
				ground.FloorPosition = Vector3.zero;
				ground.CameraHeight = 0;
				ground.CameraPitch = 0;
				ground.CameraRoll = 0;
				return;
			}
			Vector3 normal = ground.Normal.normalized;
			Vector3 forward = Vector3.ProjectOnPlane(Vector3.forward, normal);
			if (forward.sqrMagnitude < 0.000001f)
			{
				forward = Vector3.ProjectOnPlane(Vector3.up, normal);
			}
			Quaternion leveled = Quaternion.Euler(ground.Pitch, 0, ground.Roll) * Quaternion.Inverse(Quaternion.LookRotation(forward.normalized, normal));
			Vector3 shift = Vector3.up * ground.Height - leveled * ground.Anchor;
			ground.CameraHeight = shift.y;
			ground.CameraPitch = Mathf.Asin(Mathf.Clamp(-(leveled * Vector3.forward).y, -1, 1)) * Mathf.Rad2Deg;
			ground.CameraRoll = Mathf.Asin(Mathf.Clamp((leveled * Vector3.right).y, -1, 1)) * Mathf.Rad2Deg;
			if (ground.Level)
			{
				ground.Rotation = leveled;
				ground.Translation = shift;
				ground.FloorRotation = Quaternion.identity;
				ground.FloorPosition = Vector3.zero;
			}
			else
			{
				ground.Rotation = Quaternion.identity;
				ground.Translation = Vector3.zero;
				ground.FloorRotation = Quaternion.Inverse(leveled);
				ground.FloorPosition = -(ground.FloorRotation * shift);
			}
		}

		public static MotionClipData Apply(MotionClipData clip, MotionGround ground)
		{
			var output = new MotionClipData
			{
				Version = clip.Version, CoordinateSystem = clip.CoordinateSystem, SourceSignature = clip.SourceSignature,
				Fps = clip.Fps, Width = clip.Width, Height = clip.Height, Fov = clip.Fov, Rig = clip.Rig,
				CameraRotation = ground.Rotation * clip.CameraRotation,
				CameraPosition = ground.Rotation * clip.CameraPosition + ground.Translation,
				Frames = new MotionFrame[clip.Frames.Length]
			};
			for (int f = 0; f < clip.Frames.Length; f++)
			{
				MotionFrame frame = MotionMath.Copy(clip.Frames[f]);
				if (frame.Valid)
				{
					Transform(frame, ground.Rotation, ground.Translation);
				}
				output.Frames[f] = frame;
			}
			return output;
		}

		public static void Transform(MotionFrame frame, Quaternion rotation, Vector3 translation)
		{
			for (int j = 0; j < frame.Positions.Length; j++)
			{
				frame.Positions[j] = rotation * frame.Positions[j] + translation;
				frame.Rotations[j] = rotation * frame.Rotations[j];
			}
		}

		public static bool Place(MotionFrame frame, bool cameraB, MergeSettings alignment, MotionGround ground)
		{
			if (cameraB)
			{
				if (!alignment.Aligned)
				{
					return false;
				}
				MotionMath.Transform(frame, alignment);
			}
			Transform(frame, ground.Rotation, ground.Translation);
			return true;
		}

		public static bool CameraPose(bool cameraB, MergeSettings alignment, MotionGround ground, out Vector3 position, out Quaternion rotation)
		{
			if (!cameraB)
			{
				position = ground.Translation;
				rotation = ground.Rotation;
				return true;
			}
			if (!alignment.Aligned)
			{
				position = Vector3.zero;
				rotation = Quaternion.identity;
				return false;
			}
			position = ground.Rotation * alignment.Translation + ground.Translation;
			rotation = ground.Rotation * alignment.Rotation;
			return true;
		}

		private static Vector3 Vertical(Vector3[][] points, Vector3[] roots, float standing, out float upright)
		{
			Vector3 up = Vector3.zero;
			for (int k = 0; k < points.Length; k++)
			{
				up += roots[k] - Mean(points[k]);
			}
			up = up.sqrMagnitude > 0.00000001f ? up.normalized : Vector3.up;
			upright = 0;
			for (int iteration = 0; iteration < 4; iteration++)
			{
				float cone = Mathf.Cos((iteration == 0 ? 45 : 25) * Mathf.Deg2Rad);
				Vector3 sum = Vector3.zero;
				float total = 0;
				int frames = 0;
				for (int k = 0; k < points.Length; k++)
				{
					Vector3 lever = roots[k] - Support(points[k], up);
					float height = Vector3.Dot(lever, up);
					float weight = Mathf.Clamp01((height - 0.6f * standing) / (0.25f * standing));
					if (weight <= 0 || height < cone * lever.magnitude)
					{
						continue;
					}
					sum += lever.normalized * weight;
					total += weight;
					frames += weight >= 0.5f ? 1 : 0;
				}
				if (total < 1)
				{
					break;
				}
				up = sum.normalized;
				upright = (float)frames / points.Length;
			}
			return up;
		}

		private static void Contacts(MotionClipData clip, List<int> valid, Vector3[][] points, bool[] left, Vector3 up, List<float> minima, List<float> speeds)
		{
			var lows = new float[valid.Count, 2];
			var centers = new Vector3[valid.Count, 2];
			var present = new bool[2];
			for (int k = 0; k < valid.Count; k++)
			{
				for (int side = 0; side < 2; side++)
				{
					float low = float.MaxValue;
					Vector3 center = Vector3.zero;
					int count = 0;
					for (int s = 0; s < left.Length; s++)
					{
						if (left[s] != (side == 0))
						{
							continue;
						}
						low = Mathf.Min(low, Vector3.Dot(points[k][s], up));
						center += points[k][s];
						count++;
					}
					present[side] = count > 0;
					lows[k, side] = low;
					centers[k, side] = count > 0 ? center / count : center;
				}
			}
			for (int k = 0; k < valid.Count; k++)
			{
				int first = Math.Max(0, k - 2);
				int last = Math.Min(valid.Count - 1, k + 2);
				double time = clip.Frames[valid[last]].Time - clip.Frames[valid[first]].Time;
				for (int side = 0; side < 2; side++)
				{
					if (!present[side])
					{
						continue;
					}
					Vector3 delta = Vector3.ProjectOnPlane(centers[last, side] - centers[first, side], up);
					minima.Add(lows[k, side]);
					speeds.Add(time > 0 ? (float)(delta.magnitude / time) : 0);
				}
			}
		}

		private static void Soles(MotionRig rig, out int[] joints, out float[] weights, out Vector3[] offsets, out bool[] left, out float standing, out Vector3 stance)
		{
			bool mesh = rig.Vertices.Length > 0;
			int count = mesh ? rig.Vertices.Length : rig.Parents.Length;
			float lowest = float.MaxValue;
			for (int i = 0; i < count; i++)
			{
				lowest = Mathf.Min(lowest, mesh ? rig.Vertices[i].y : rig.BindPositions[i].y);
			}
			var chosen = new List<int>();
			for (int i = 0; i < count; i++)
			{
				if ((mesh ? rig.Vertices[i].y : rig.BindPositions[i].y) < lowest + (mesh ? SoleBand : JointBand))
				{
					chosen.Add(i);
				}
			}
			int stride = (chosen.Count + MaxSoles - 1) / MaxSoles;
			var picked = new List<int>();
			for (int i = 0; i < chosen.Count; i += stride)
			{
				picked.Add(chosen[i]);
			}
			joints = new int[picked.Count * 4];
			weights = new float[picked.Count * 4];
			offsets = new Vector3[picked.Count * 4];
			left = new bool[picked.Count];
			Vector3 center = Vector3.zero;
			for (int s = 0; s < picked.Count; s++)
			{
				int index = picked[s];
				Vector3 position = mesh ? rig.Vertices[index] : rig.BindPositions[index];
				center += position / picked.Count;
				left[s] = position.x > rig.BindPositions[0].x;
				for (int w = 0; w < 4; w++)
				{
					int joint = mesh ? rig.SkinJoints[index * 4 + w] : index;
					joints[s * 4 + w] = joint;
					weights[s * 4 + w] = mesh ? rig.SkinWeights[index * 4 + w] : w == 0 ? 1 : 0;
					offsets[s * 4 + w] = Quaternion.Inverse(rig.BindRotations[joint]) * (position - rig.BindPositions[joint]);
				}
			}
			standing = rig.BindPositions[0].y - lowest;
			stance = Quaternion.Inverse(rig.BindRotations[0]) * Vector3.ProjectOnPlane(rig.BindPositions[0] - center, Vector3.up);
		}

		private static Vector3 Support(Vector3[] points, Vector3 up)
		{
			float low = float.MaxValue;
			foreach (Vector3 point in points)
			{
				low = Mathf.Min(low, Vector3.Dot(point, up));
			}
			Vector3 sum = Vector3.zero;
			int count = 0;
			foreach (Vector3 point in points)
			{
				if (Vector3.Dot(point, up) <= low + SupportBand)
				{
					sum += point;
					count++;
				}
			}
			return sum / count;
		}

		private static Vector3 Mean(Vector3[] points)
		{
			Vector3 sum = Vector3.zero;
			foreach (Vector3 point in points)
			{
				sum += point;
			}
			return sum / points.Length;
		}

		private static float Percentile(List<float> sorted, float fraction)
		{
			return sorted[Mathf.Clamp(Mathf.FloorToInt((sorted.Count - 1) * fraction + 0.5f), 0, sorted.Count - 1)];
		}
	}
}
