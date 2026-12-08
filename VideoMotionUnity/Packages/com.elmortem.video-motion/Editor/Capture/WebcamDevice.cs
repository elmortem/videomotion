using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class WebcamDevice
	{
		public string Name = "";
		public string Id = "";
	}

	[Serializable]
	public sealed class WebcamTake
	{
		public string Path = "";
		public double Start;
		public double Duration;
		public int Frames;
	}
}
