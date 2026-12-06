using System;
using System.IO;

namespace VideoMotion
{
	public sealed class ComfyLayout
	{
		public string Root;
		public string Core;
		public string Python;
		public string Managed;

		public static ComfyLayout Resolve(MotionSettings settings)
		{
			if (string.IsNullOrWhiteSpace(settings.ComfyRoot) || !Directory.Exists(settings.ComfyRoot))
			{
				throw new DirectoryNotFoundException("Choose an existing ComfyUI installation folder.");
			}
			string root = Path.GetFullPath(settings.ComfyRoot);
			string core = "";
			foreach (string relative in new[] { "", "ComfyUI", "ComfyUI_windows_portable/ComfyUI" })
			{
				string candidate = Path.Combine(root, relative);
				if (File.Exists(Path.Combine(candidate, "main.py")))
				{
					core = candidate;
					break;
				}
			}
			if (core.Length == 0)
			{
				throw new DirectoryNotFoundException("No ComfyUI main.py found in this installation.");
			}
			string python = settings.PythonPath;
			if (string.IsNullOrWhiteSpace(python))
			{
				foreach (string candidate in new[] { Path.Combine(core, "..", "python_embeded", "python.exe"), Path.Combine(core, ".venv", "Scripts", "python.exe"), Path.Combine(root, ".venv", "Scripts", "python.exe"), Path.Combine(core, "venv", "Scripts", "python.exe") })
				{
					if (File.Exists(candidate))
					{
						python = Path.GetFullPath(candidate);
						break;
					}
				}
			}
			if (string.IsNullOrWhiteSpace(python) || !File.Exists(python))
			{
				throw new FileNotFoundException("Python was not found. Set the Python executable from this ComfyUI installation.");
			}
			if (settings.Port < 1024 || settings.Port > 65535)
			{
				throw new ArgumentOutOfRangeException("Port", "Use a local port from 1024 to 65535.");
			}
			return new ComfyLayout { Root = root, Core = Path.GetFullPath(core), Python = Path.GetFullPath(python), Managed = Path.Combine(root, ".video-motion") };
		}
	}
}
