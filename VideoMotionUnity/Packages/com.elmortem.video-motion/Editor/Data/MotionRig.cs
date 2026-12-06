using System;
using UnityEngine;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionRig
	{
		public int[] Parents = Array.Empty<int>();
		public string[] Names = Array.Empty<string>();
		public Vector3[] BindPositions = Array.Empty<Vector3>();
		public Quaternion[] BindRotations = Array.Empty<Quaternion>();
		public Vector3[] Vertices = Array.Empty<Vector3>();
		public int[] Triangles = Array.Empty<int>();
		public int[] SkinJoints = Array.Empty<int>();
		public float[] SkinWeights = Array.Empty<float>();
	}
}
