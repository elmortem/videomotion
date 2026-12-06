using System;

namespace VideoMotion
{
	[Serializable]
	public sealed class MotionSettings
	{
		public string ComfyRoot = "";
		public string PythonPath = "";
		public int Port = 8197;
		public int Fps = 30;
		public int Resolution = 960;
		public int BatchSize = 4;
		public bool RefineHands = true;
		public float ManualFov;
	}
}
