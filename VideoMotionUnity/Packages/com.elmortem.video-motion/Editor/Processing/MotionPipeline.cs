using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace VideoMotion
{
	public sealed class MotionPipeline
	{
		public Action<string, float> Progress;
		public Action SaveSession;

		public async Task<MotionClipData> Convert(MotionSession session, VideoSource source, string camera, CancellationToken token)
		{
			session.ValidateRange();
			if (!File.Exists(source.Path))
			{
				throw new FileNotFoundException("Video not found", source.Path);
			}
			if (string.IsNullOrWhiteSpace(session.OutputPath))
			{
				throw new InvalidOperationException("Save a session before processing.");
			}
			ComfyLayout layout = ComfyLayout.Resolve(session.Settings);
			await ComfyInstaller.EnsureRunning(layout, session.Settings.Port, Report, token);
			string signature = MotionStore.Signature(source, session);
			if (source.Signature != signature)
			{
				source.PromptId = "";
				source.Signature = signature;
			}
			string folder = Path.Combine(session.OutputPath, camera + "-" + signature.Substring(0, 12));
			Directory.CreateDirectory(folder);
			string inputFolder = Path.Combine(layout.Managed, "input", "video_motion");
			Directory.CreateDirectory(inputFolder);
			string inputName = MotionStore.SourceKey(source) + Path.GetExtension(source.Path).ToLowerInvariant();
			string input = Path.Combine(inputFolder, inputName);
			if (!File.Exists(input))
			{
				Report("Copying camera " + camera + " video", 0);
				using (Stream from = File.OpenRead(source.Path))
				using (Stream to = new FileStream(input + ".partial", FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
				{
					await from.CopyToAsync(to, 81920, token);
				}
				File.Move(input + ".partial", input);
			}
			int fps = session.Settings.Fps;
			int totalFrames = (int)Math.Floor((session.End - session.Start) * fps + 0.00001);
			if (totalFrames < 2)
			{
				throw new InvalidOperationException("Select at least two output frames.");
			}
			var frames = new List<MotionFrame>();
			MotionClipData result = null;
			source.State = "Processing";
			source.Error = "";
			SaveSession?.Invoke();
			using (var client = new ComfyClient(session.Settings.Port))
			{
				try
				{
					int chunkFrames = fps * 5;
					for (int first = 0; first < totalFrames; first += chunkFrames)
					{
						token.ThrowIfCancellationRequested();
						int count = Math.Min(chunkFrames, totalFrames - first);
						string chunk = Path.Combine(folder, "frames-" + first.ToString("D7") + ".json");
						string receipt = Path.Combine(folder, "frames-" + first.ToString("D7") + ".job.json");
						Report("Camera " + camera + " · frames " + first + "–" + (first + count) + " / " + totalFrames, (float)first / totalFrames);
						if (!File.Exists(chunk))
						{
							string promptId = "";
							if (File.Exists(receipt))
							{
								promptId = (string)JObject.Parse(File.ReadAllText(receipt))["prompt_id"];
							}
							if (string.IsNullOrEmpty(promptId))
							{
								MotionSettings settings = UnityEngine.JsonUtility.FromJson<MotionSettings>(UnityEngine.JsonUtility.ToJson(session.Settings));
								if (result != null)
								{
									settings.ManualFov = result.Fov;
								}
								JObject graph = ComfyGraph.Build("video_motion/" + inputName, source.Marker + session.Start + (double)first / fps, (double)count / fps, signature + "-" + first, "video_motion/" + signature + "-" + first, settings);
								JObject accepted = await client.Post("prompt", new JObject { ["prompt"] = graph, ["client_id"] = "video-motion-" + signature }, token);
								promptId = (string)accepted["prompt_id"];
								if (string.IsNullOrEmpty(promptId))
								{
									throw new InvalidOperationException("ComfyUI did not accept the capture: " + accepted);
								}
								File.WriteAllText(receipt, accepted.ToString());
							}
							source.PromptId = promptId;
							SaveSession?.Invoke();
							JToken artifact = await Wait(client, promptId, token);
							await client.Download(artifact, chunk, token);
							source.PromptId = "";
						}
						MotionClipData part = MotionStore.ReadClip(chunk);
						if (part.Frames.Length != count)
						{
							throw new InvalidDataException("ComfyUI returned the wrong number of frames.");
						}
						if (result == null)
						{
							result = part;
						}
						else
						{
							MotionMath.MatchRig(result.Rig, part.Rig);
						}
						foreach (MotionFrame frame in part.Frames)
						{
							frame.Time += (double)first / fps;
							frames.Add(frame);
						}
					}
					result.Frames = frames.ToArray();
					result.SourceSignature = signature;
					result.Validate();
					source.ResultPath = Path.Combine(folder, "capture.json");
					MotionStore.Save(source.ResultPath, result);
					source.State = "Ready";
					source.PromptId = "";
					SaveSession?.Invoke();
					Report("Camera " + camera + " ready", 1);
					return result;
				}
				catch (Exception exception)
				{
					source.State = exception is OperationCanceledException ? "Cancelled" : "Failed";
					source.Error = exception.Message;
					if (!string.IsNullOrEmpty(source.PromptId))
					{
						try
						{
							await client.Cancel(source.PromptId, CancellationToken.None);
						}
						catch (Exception cancelError)
						{
							source.Error += "\nCancel: " + cancelError.Message;
						}
					}
					foreach (string receipt in Directory.GetFiles(folder, "*.job.json"))
					{
						if ((string)JObject.Parse(File.ReadAllText(receipt))["prompt_id"] == source.PromptId)
						{
							File.Move(receipt, receipt + ".ended-" + DateTime.UtcNow.Ticks);
						}
					}
					source.PromptId = "";
					SaveSession?.Invoke();
					throw;
				}
			}
		}

		private static async Task<JToken> Wait(ComfyClient client, string id, CancellationToken token)
		{
			while (true)
			{
				token.ThrowIfCancellationRequested();
				JObject history = await client.Get("history/" + id, token);
				JToken item = history[id];
				if (item != null)
				{
					JToken artifact = item["outputs"]?["10"]?["video_motion"]?[0];
					if (artifact != null)
					{
						return artifact;
					}
					throw new InvalidOperationException("Capture failed: " + item["status"]);
				}
				JObject queue = await client.Get("queue", token);
				bool present = false;
				foreach (string key in new[] { "queue_running", "queue_pending" })
				{
					foreach (JToken entry in (JArray)queue[key])
					{
						present |= (string)entry[1] == id;
					}
				}
				if (!present)
				{
					await Task.Delay(300, token);
					history = await client.Get("history/" + id, token);
					if (history[id] == null)
					{
						throw new InvalidOperationException("The capture is no longer in ComfyUI. Run this camera again to resume from saved chunks.");
					}
					continue;
				}
				await Task.Delay(500, token);
			}
		}

		private void Report(string message, float progress) => Progress?.Invoke(message, progress);
	}
}
