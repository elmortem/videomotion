using System;
using UnityEngine;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionFrame
	{
		public double Time;
		public double SourceTime;
		public bool Valid;
		public Vector3[] Positions = Array.Empty<Vector3>();
		public Quaternion[] Rotations = Array.Empty<Quaternion>();
	}
}
