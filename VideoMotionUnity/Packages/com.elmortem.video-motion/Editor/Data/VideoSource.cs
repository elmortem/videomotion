using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class VideoSource
	{
		public string Path = "";
		public bool Recorded;
		public double Duration;
		public double FrameRate = 30;
		public double Marker;
		public string ResultPath = "";
		public string Signature = "";
		public string PromptId = "";
		public string State = "Empty";
		public string Error = "";
	}
}
