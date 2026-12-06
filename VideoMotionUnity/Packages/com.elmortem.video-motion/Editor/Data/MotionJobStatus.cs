using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionJobStatus
	{
		public string Id = "";
		public string Operation = "";
		public string State = "Idle";
		public string Message = "";
		public string Error = "";
		public float Progress;
		public string StartedUtc = "";
		public string FinishedUtc = "";
	}
}
