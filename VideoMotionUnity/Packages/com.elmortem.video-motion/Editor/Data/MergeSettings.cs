using System;
using UnityEngine;

namespace VideoMotion
{
	[Serializable]
	public sealed class MergeSettings
	{
		public float WeightB = 0.5f;
		public float[] JointWeights = Array.Empty<float>();
		public Quaternion Rotation = Quaternion.identity;
		public Vector3 Translation;
		public float Scale = 1;
		public float Residual;
		public bool Aligned;
		public int SmoothRadius = 2;
	}
}
