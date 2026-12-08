using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace VideoMotion
{
	public sealed class WebcamCapture : IDisposable
	{
		private sealed class Link
		{
			public Process Process;
			public Task Reader;
			public Task<string> Errors;
			public readonly ConcurrentQueue<JObject> Events = new ConcurrentQueue<JObject>();
			public string Image;
			public double Recorded;
			public double Rate;
			public bool Closing;
			public string Frames = "";
		}

		private static readonly JsonSerializerSettings Ascii = new JsonSerializerSettings { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii };
		private Link link;
		private Texture2D texture;
		public WebcamDevice Device { get; private set; } = new WebcamDevice();
		public int RequestedWidth { get; private set; }
		public int RequestedHeight { get; private set; }
		public string Error { get; private set; } = "";
		private bool opened;
		public bool Ready => opened && texture != null;
		public int Width { get; private set; }
		public int Height { get; private set; }
		public double Fps { get; private set; }
		public bool Recording { get; private set; }
		public bool Stopping { get; private set; }
		public bool Started { get; private set; }
		public string RecordingPath { get; private set; } = "";
		public double RecordedSeconds { get; private set; }
		public WebcamTake Take { get; private set; }
		public Texture Texture => texture;

		private static string Script => Path.Combine(ComfyInstaller.PackageRoot, "Comfy", "webcam.py");

		public static async Task<WebcamDevice[]> ListAsync(MotionSettings settings, CancellationToken token)
		{
			using (Process process = Launch(settings))
			{
				try
				{
					Task<string> output = process.StandardOutput.ReadToEndAsync();
					Task<string> errors = process.StandardError.ReadToEndAsync();
					process.StandardInput.WriteLine(JsonConvert.SerializeObject(new JObject { ["cmd"] = "list" }, Formatting.None, Ascii));
					process.StandardInput.Close();
					DateTime deadline = DateTime.UtcNow.AddSeconds(30);
					while (!output.IsCompleted)
					{
						if (DateTime.UtcNow >= deadline)
						{
							throw new TimeoutException("The webcam list did not arrive.");
						}
						await Task.Delay(50, token);
					}
					string[] lines = (await output).Trim().Split('\n');
					JObject result = lines[lines.Length - 1].Length > 0 ? JObject.Parse(lines[lines.Length - 1]) : null;
					if (result == null || result["devices"] == null)
					{
						string message = result?["message"] != null ? (string)result["message"] : "The webcam list is empty.";
						throw new InvalidOperationException(message + Tail(await errors));
					}
					return result["devices"].ToObject<WebcamDevice[]>();
				}
				finally
				{
					if (!process.HasExited)
					{
						process.Kill();
					}
				}
			}
		}

		public static double[] SyncMarkers(double[] starts)
		{
			var markers = new double[starts.Length];
			double latest = double.NegativeInfinity;
			foreach (double start in starts)
			{
				if (double.IsNaN(start) || double.IsInfinity(start))
				{
					return markers;
				}
				latest = Math.Max(latest, start);
			}
			for (int i = 0; i < starts.Length && starts.Length > 1; i++)
			{
				markers[i] = latest - starts[i];
			}
			return markers;
		}

		public void Open(WebcamDevice device, int width, int height, int fps, MotionSettings settings)
		{
			Close();
			Device = device;
			RequestedWidth = width;
			RequestedHeight = height;
			Error = "";
			try
			{
				var started = new Link { Process = Launch(settings) };
				started.Errors = started.Process.StandardError.ReadToEndAsync();
				started.Reader = Task.Run(() => Read(started));
				link = started;
				Send(new JObject { ["cmd"] = "capture", ["device"] = device.Id, ["width"] = width, ["height"] = height, ["fps"] = fps });
			}
			catch (Exception exception)
			{
				Error = exception.Message;
			}
		}

		public void BeginRecording(string path)
		{
			if (!Ready || Recording)
			{
				throw new InvalidOperationException("Webcam " + Device.Name + " is not ready to record.");
			}
			Error = "";
			Take = null;
			Started = false;
			Stopping = false;
			RecordedSeconds = 0;
			RecordingPath = path;
			Recording = true;
			Send(new JObject { ["cmd"] = "record", ["path"] = path });
		}

		public void EndRecording()
		{
			if (Recording && !Stopping)
			{
				Stopping = true;
				Send(new JObject { ["cmd"] = "stop" });
			}
		}

		public WebcamTake ConsumeTake()
		{
			WebcamTake take = Take;
			Take = null;
			return take;
		}

		public bool Update()
		{
			if (link == null)
			{
				return false;
			}
			bool changed = false;
			while (link != null && link.Events.TryDequeue(out JObject message))
			{
				changed = true;
				Handle(message);
			}
			if (link == null)
			{
				return true;
			}
			string image = Interlocked.Exchange(ref link.Image, null);
			if (image != null)
			{
				if (texture == null)
				{
					texture = new Texture2D(2, 2, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
				}
				try
				{
					using (var stream = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
					{
						var bytes = new byte[stream.Length];
						int read = 0;
						while (read < bytes.Length)
						{
							int count = stream.Read(bytes, read, bytes.Length - read);
							if (count <= 0)
							{
								break;
							}
							read += count;
						}
						if (read == bytes.Length)
						{
							ImageConversion.LoadImage(texture, bytes);
						}
					}
				}
				catch (IOException)
				{
				}
				RecordedSeconds = Volatile.Read(ref link.Recorded);
				double rate = Volatile.Read(ref link.Rate);
				if (rate > 0)
				{
					Fps = rate;
				}
				changed = true;
			}
			return changed;
		}

		public void Finish(int milliseconds)
		{
			if (link == null)
			{
				return;
			}
			Link current = link;
			if (Recording && !Stopping)
			{
				Stopping = true;
				Send(new JObject { ["cmd"] = "stop" });
			}
			current.Closing = true;
			Send(new JObject { ["cmd"] = "quit" });
			try
			{
				current.Process.StandardInput.Close();
			}
			catch (Exception)
			{
			}
			if (current.Process.WaitForExit(milliseconds))
			{
				current.Reader?.Wait(2000);
			}
			Update();
		}

		public void Close()
		{
			if (link == null)
			{
				return;
			}
			if (!link.Closing)
			{
				Finish(Recording ? 8000 : 1000);
			}
			Link current = link;
			link = null;
			if (current != null)
			{
				try
				{
					if (!current.Process.HasExited)
					{
						current.Process.Kill();
						current.Process.WaitForExit(2000);
					}
				}
				catch (Exception)
				{
				}
				current.Process.Dispose();
				try
				{
					if (current.Frames.Length > 0 && Directory.Exists(current.Frames))
					{
						Directory.Delete(current.Frames, true);
					}
				}
				catch (Exception)
				{
				}
			}
			opened = false;
			Recording = false;
			Stopping = false;
			Started = false;
			if (texture != null)
			{
				UnityEngine.Object.DestroyImmediate(texture);
				texture = null;
			}
		}

		public void Dispose() => Close();

		private void Handle(JObject message)
		{
			switch ((string)message["type"])
			{
				case "ready":
					opened = true;
					Width = (int)message["width"];
					Height = (int)message["height"];
					Fps = (double)message["fps"];
					link.Frames = (string)message["frames"] ?? "";
					break;
				case "recording":
					Started = true;
					break;
				case "stopped":
					Take = new WebcamTake { Path = (string)message["path"], Start = (double)message["start"], Duration = (double)message["duration"], Frames = (int)message["frames"] };
					Recording = Stopping = Started = false;
					break;
				case "cancelled":
					Recording = Stopping = Started = false;
					break;
				case "error":
					Error = (string)message["message"];
					if ((bool?)message["fatal"] == true)
					{
						opened = false;
						Error += Tail(link.Errors);
					}
					Recording = Stopping = Started = false;
					break;
				case "exit":
					if (!link.Closing && Error.Length == 0)
					{
						Error = "The webcam process stopped." + Tail(link.Errors);
					}
					opened = false;
					Recording = Stopping = Started = false;
					break;
			}
		}

		private static void Read(Link target)
		{
			try
			{
				string line;
				while ((line = target.Process.StandardOutput.ReadLine()) != null)
				{
					if (line.Length == 0 || line[0] != '{')
					{
						continue;
					}
					JObject message = JObject.Parse(line);
					if ((string)message["type"] == "frame")
					{
						Volatile.Write(ref target.Recorded, (double)message["recorded"]);
						Volatile.Write(ref target.Rate, (double?)message["rate"] ?? 0);
						Interlocked.Exchange(ref target.Image, (string)message["file"]);
					}
					else
					{
						target.Events.Enqueue(message);
					}
				}
			}
			catch (Exception exception)
			{
				target.Events.Enqueue(new JObject { ["type"] = "error", ["message"] = exception.Message, ["fatal"] = true });
			}
			target.Events.Enqueue(new JObject { ["type"] = "exit" });
		}

		private void Send(JObject command)
		{
			try
			{
				link.Process.StandardInput.WriteLine(JsonConvert.SerializeObject(command, Formatting.None, Ascii));
				link.Process.StandardInput.Flush();
			}
			catch (Exception exception) when (exception is IOException || exception is InvalidOperationException || exception is ObjectDisposedException)
			{
				if (!link.Closing)
				{
					Error = "The webcam process does not respond: " + exception.Message;
				}
			}
		}

		private static Process Launch(MotionSettings settings)
		{
			ComfyLayout layout = ComfyLayout.Resolve(settings);
			var start = new ProcessStartInfo(layout.Python, "-B -u " + MotionProcess.Quote(Script) + " " + MotionProcess.Quote(Path.Combine(layout.Managed, "python-libs")))
			{
				UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
				RedirectStandardOutput = true, RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
			};
			return Process.Start(start);
		}

		private static string Tail(Task<string> errors)
		{
			return errors != null && errors.Status == TaskStatus.RanToCompletion ? Tail(errors.Result) : "";
		}

		private static string Tail(string text)
		{
			text = text.Trim();
			return text.Length == 0 ? "" : "\n" + (text.Length > 600 ? text.Substring(text.Length - 600) : text);
		}
	}
}
