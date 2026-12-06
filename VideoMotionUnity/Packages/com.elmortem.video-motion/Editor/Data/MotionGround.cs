using System;
using UnityEngine;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionGround
	{
		public bool Level = true;
		public float Pitch;
		public float Roll;
		public float Height;
		public bool Estimated;
		public Vector3 Normal = Vector3.up;
		public float Offset;
		public Vector3 Anchor;
		public int Contacts;
		public float ContactSpread;
		public float Upright;
		public Quaternion Rotation = Quaternion.identity;
		public Vector3 Translation;
		public Quaternion FloorRotation = Quaternion.identity;
		public Vector3 FloorPosition;
		public float CameraHeight;
		public float CameraPitch;
		public float CameraRoll;
	}
}
