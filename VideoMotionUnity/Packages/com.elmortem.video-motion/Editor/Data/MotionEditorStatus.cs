using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionEditorStatus
	{
		public string SessionPath;
		public bool Busy;
		public bool Playing;
		public double Time;
		public float PreviewYaw;
		public float PreviewPitch;
		public float PreviewDistance;
		public bool CameraAReady;
		public bool CameraBReady;
		public double CameraATime;
		public double CameraBTime;
		public bool Synchronizing;
		public string CameraAError;
		public string CameraBError;
		public string CameraAState;
		public string CameraBState;
		public bool Recording;
		public double RecordingSeconds;
		public string WebcamA;
		public string WebcamB;
		public bool WebcamAReady;
		public bool WebcamBReady;
		public string WebcamError;
		public int FramesA;
		public int FramesB;
		public int ResultFrames;
		public int InvalidResultFrames;
		public string[] JointNames;
		public bool Aligned;
		public float AlignmentRms;
		public MotionGround Ground;
		public string ResultPath;
		public string Error;
		public MotionJobStatus Job;
	}
}
