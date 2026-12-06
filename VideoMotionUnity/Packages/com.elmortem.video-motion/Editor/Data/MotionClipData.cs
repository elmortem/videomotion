using System;
using UnityEngine;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionClipData
	{
		public int Version = 1;
		public string CoordinateSystem = "unity-y-up-m";
		public string SourceSignature = "";
		public float Fps = 30;
		public int Width;
		public int Height;
		public float Fov = 50;
		public Vector3 CameraPosition;
		public Quaternion CameraRotation = Quaternion.identity;
		public MotionRig Rig = new MotionRig();
		public MotionFrame[] Frames = Array.Empty<MotionFrame>();

		public double Duration => Frames.Length == 0 ? 0 : Frames[Frames.Length - 1].Time;

		public void Validate() => Validate(false);

		public void Validate(bool allowNativeCoordinates)
		{
			if (Version != 1 || (CoordinateSystem != "unity-y-up-m" && !(allowNativeCoordinates && CoordinateSystem == "gltf-y-up-m")) || !Finite(Fps) || Fps < 1 || Fps > 240 || !Finite(CameraPosition) || !Finite(CameraRotation))
			{
				throw new FormatException("Unsupported motion format, coordinates or frame rate.");
			}
			if (Rig == null || Rig.Parents == null || Rig.Names == null || Rig.BindPositions == null || Rig.BindRotations == null || Rig.Vertices == null || Rig.Triangles == null || Rig.SkinJoints == null || Rig.SkinWeights == null || Frames == null)
			{
				throw new FormatException("Missing motion arrays.");
			}
			int count = Rig.Parents.Length;
			if (count < 2 || count > 512 || Rig.Names.Length != count || Rig.BindPositions.Length != count || Rig.BindRotations.Length != count || Frames.Length < 1)
			{
				throw new FormatException("Incomplete motion skeleton or frames.");
			}
			for (int j = 0; j < count; j++)
			{
				if ((j == 0 ? Rig.Parents[j] != -1 : Rig.Parents[j] < 0) || Rig.Parents[j] >= j || string.IsNullOrEmpty(Rig.Names[j]) || !Finite(Rig.BindPositions[j]) || !Finite(Rig.BindRotations[j]))
				{
					throw new FormatException("Invalid skeleton hierarchy or bind pose at joint " + j);
				}
			}
			double previous = -1;
			foreach (MotionFrame frame in Frames)
			{
				if (frame == null || double.IsNaN(frame.Time) || double.IsInfinity(frame.Time) || frame.Time < 0 || frame.Time <= previous || double.IsNaN(frame.SourceTime) || double.IsInfinity(frame.SourceTime))
				{
					throw new FormatException("Motion timestamps must be finite and strictly increasing.");
				}
				previous = frame.Time;
				if (!frame.Valid)
				{
					continue;
				}
				if (frame.Positions == null || frame.Rotations == null || frame.Positions.Length != count || frame.Rotations.Length != count)
				{
					throw new FormatException("Frame joint count does not match skeleton.");
				}
				for (int j = 0; j < count; j++)
				{
					if (!Finite(frame.Positions[j]) || !Finite(frame.Rotations[j]))
					{
						throw new FormatException("Non-finite position or invalid quaternion.");
					}
				}
			}
			if (Rig.SkinJoints.Length != Rig.SkinWeights.Length || (Rig.Vertices.Length > 0 && Rig.SkinJoints.Length != Rig.Vertices.Length * 4) || Rig.Triangles.Length % 3 != 0)
			{
				throw new FormatException("Invalid skin arrays.");
			}
			foreach (int index in Rig.Triangles)
			{
				if (index < 0 || index >= Rig.Vertices.Length)
				{
					throw new FormatException("Invalid mesh triangle.");
				}
			}
			for (int i = 0; i < Rig.SkinJoints.Length; i++)
			{
				if (Rig.SkinJoints[i] < 0 || Rig.SkinJoints[i] >= count || !Finite(Rig.SkinWeights[i]) || Rig.SkinWeights[i] < 0)
				{
					throw new FormatException("Invalid skin weight.");
				}
			}
		}

		public static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
		public static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
		public static bool Finite(Quaternion value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w) && Quaternion.Dot(value, value) > 0.1f;
	}
}
