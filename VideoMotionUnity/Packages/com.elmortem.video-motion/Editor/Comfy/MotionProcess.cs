using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VideoMotion
{
	public static class MotionProcess
	{
		public static string Quote(string value)
		{
			var output = new StringBuilder("\"");
			int slashes = 0;
			foreach (char c in value)
			{
				if (c == '\\')
				{
					slashes++;
					continue;
				}
				output.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
				output.Append(c);
				slashes = 0;
			}
			output.Append('\\', slashes * 2);
			return output.Append('"').ToString();
		}

		public static Process Start(string executable, string arguments, string directory, string logPath)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(logPath));
			var process = new Process
			{
				StartInfo = new ProcessStartInfo(executable, arguments)
				{
					WorkingDirectory = directory,
					UseShellExecute = false,
					CreateNoWindow = true,
					WindowStyle = ProcessWindowStyle.Hidden,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				},
				EnableRaisingEvents = true
			};
			var sync = new object();
			DataReceivedEventHandler handler = (sender, args) =>
			{
				if (args.Data == null)
				{
					return;
				}
				lock (sync)
				{
					try
					{
						File.AppendAllText(logPath, args.Data + Environment.NewLine);
					}
					catch (IOException)
					{
					}
				}
			};
			process.OutputDataReceived += handler;
			process.ErrorDataReceived += handler;
			process.Start();
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			return process;
		}

		public static async Task Run(string executable, string arguments, string directory, string logPath, CancellationToken token)
		{
			using (Process process = Start(executable, arguments, directory, logPath))
			{
				try
				{
					while (!process.HasExited)
					{
						await Task.Delay(200, token);
					}
					if (process.ExitCode != 0)
					{
						throw new InvalidOperationException("Process exited with code " + process.ExitCode + ". See " + logPath);
					}
				}
				catch (OperationCanceledException)
				{
					if (!process.HasExited)
					{
						process.Kill();
					}
					throw;
				}
			}
		}
	}
}
