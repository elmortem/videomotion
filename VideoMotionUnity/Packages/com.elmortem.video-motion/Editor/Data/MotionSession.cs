using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionSession
	{
		public int Version = 1;
		public string Name = "Capture";
		public bool TwoCameras;
		public VideoSource A = new VideoSource();
		public VideoSource B = new VideoSource();
		public MotionSettings Settings = new MotionSettings();
		public MergeSettings Merge = new MergeSettings();
		public MotionGround Ground = new MotionGround();
		public MotionJobStatus Job = new MotionJobStatus();
		public double Start;
		public double End = 5;
		public double Time;
		public float Speed = 1;
		public bool Loop = true;
		public string OutputPath = "";

		public double Minimum => TwoCameras ? Math.Max(-A.Marker, -B.Marker) : -A.Marker;
		public double Maximum => TwoCameras ? Math.Min(A.Duration - A.Marker, B.Duration - B.Marker) : A.Duration - A.Marker;

		public void ValidateRange()
		{
			if (End <= Start || Start < Minimum - 0.0001 || End > Maximum + 0.0001 || double.IsNaN(Start) || double.IsNaN(End) || double.IsInfinity(Start) || double.IsInfinity(End))
			{
				throw new InvalidOperationException("Select a non-empty range available in every camera.");
			}
		}
	}
}
