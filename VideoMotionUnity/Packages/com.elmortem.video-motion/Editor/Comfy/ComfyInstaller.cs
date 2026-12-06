using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace VideoMotion
{
	public static class ComfyInstaller
	{
		public const string CoreRevision = "3541246a9c997f4b8c32f9f88f3c985d02021c79";
		private static readonly string[,] Models =
		{
			{ "detection", "sam_3d_body_dinov3_bf16.safetensors", "https://huggingface.co/Comfy-Org/sam-3d-body/resolve/7c974aea58e062252a6cb5b6f9b7f639d545b729/detection/sam_3d_body_dinov3_bf16.safetensors", "59fa45200c504c5b56625004d7d3385daf48c616613e88099e43bf83b3e249cf" },
			{ "geometry_estimation", "moge_2_vitl_normal_fp16.safetensors", "https://huggingface.co/Comfy-Org/MoGe/resolve/1484985258ba7ef45c314144fcf0e90924ffbf44/geometry_estimation/moge_2_vitl_normal_fp16.safetensors", "cb1a692d03235671e959e81360d7b4d9f44aefadb1f852d6ca6aa17799d5e31f" },
			{ "diffusion_models", "rt_detr_v4-x-hgnet_fp32.safetensors", "https://huggingface.co/Comfy-Org/SDPose/resolve/acb43fbe8142b54d9ebd52b720b81dd4e14c8d81/diffusion_models/rt_detr_v4-x-hgnet_fp32.safetensors", "1ba4a7794c2f8b176327c887ba38fbe0f977049cbef149960288aa923d0239f3" }
		};

		public static string PackageRoot
		{
			get
			{
				UnityEditor.PackageManager.PackageInfo info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ComfyInstaller).Assembly);
				if (info == null)
				{
					throw new InvalidOperationException("Video Motion Studio must be installed as a UPM package.");
				}
				return info.resolvedPath;
			}
		}

		public static async Task<ComfyLayout> Prepare(MotionSettings settings, Action<string, float> report, CancellationToken token)
		{
			ComfyLayout layout = ComfyLayout.Resolve(settings);
			Directory.CreateDirectory(layout.Managed);
			string runtime = layout.Core;
			if (!File.Exists(Path.Combine(runtime, "comfy_extras", "sam3d_body", "export", "glb_shared.py")) || !File.ReadAllText(Path.Combine(runtime, "comfy_extras", "sam3d_body", "export", "glb_shared.py")).Contains("class Rig:"))
			{
				runtime = Path.Combine(layout.Managed, "ComfyUI-" + CoreRevision);
				if (!File.Exists(Path.Combine(runtime, "main.py")))
				{
					report("Downloading compatible ComfyUI runtime", 0);
					string archive = Path.Combine(layout.Managed, "comfy-runtime.zip");
					await Download("https://github.com/Comfy-Org/ComfyUI/archive/" + CoreRevision + ".zip", archive, "", report, token);
					await Task.Run(() => ZipFile.ExtractToDirectory(archive, layout.Managed), token);
				}
				report("Preparing isolated runtime dependencies", 0);
				string bootstrap = Path.Combine(layout.Managed, "prepare_runtime.py");
				File.Copy(Path.Combine(PackageRoot, "Comfy", "prepare_runtime.py"), bootstrap, true);
				await MotionProcess.Run(layout.Python, MotionProcess.Quote(bootstrap) + " " + MotionProcess.Quote(runtime) + " " + MotionProcess.Quote(layout.Managed), layout.Root, Path.Combine(layout.Managed, "install.log"), token);
			}
			string nodeDirectory = Path.Combine(layout.Managed, "custom_nodes", "video_motion");
			Directory.CreateDirectory(nodeDirectory);
			string node = Path.Combine(PackageRoot, "Comfy", "video_motion", "__init__.py");
			bool changed = CopyManaged(node, Path.Combine(nodeDirectory, "__init__.py"));
			changed |= CopyManaged(Path.Combine(PackageRoot, "Comfy", "launch.py"), Path.Combine(layout.Managed, "launch.py"));
			if (changed)
			{
				File.WriteAllText(Path.Combine(layout.Managed, "restart-required"), "Worker files changed");
			}
			for (int i = 0; i < Models.GetLength(0); i++)
			{
				string file = Models[i, 1];
				string existing = Path.Combine(layout.Core, "models", Models[i, 0], file);
				string destination = Path.Combine(layout.Managed, "models", Models[i, 0], file);
				report("Verifying " + file, 0);
				if (File.Exists(existing) && await Verify(existing, Models[i, 3], layout.Managed, token))
				{
					continue;
				}
				if (!File.Exists(destination) || !await Verify(destination, Models[i, 3], layout.Managed, token))
				{
					await Download(Models[i, 2], destination, Models[i, 3], report, token);
				}
			}
			var paths = new StringBuilder("video_motion_existing:\n  base_path: ");
			paths.AppendLine(Newtonsoft.Json.JsonConvert.SerializeObject(layout.Core.Replace('\\', '/')));
			foreach (string directory in new[] { "detection", "geometry_estimation", "diffusion_models" })
			{
				paths.AppendLine("  " + directory + ": models/" + directory);
			}
			File.WriteAllText(Path.Combine(layout.Managed, "models.yaml"), paths.ToString(), new UTF8Encoding(false));
			File.WriteAllText(Path.Combine(layout.Managed, "runtime-path.txt"), runtime);
			report("Components ready", 1);
			return layout;
		}

		public static async Task EnsureRunning(ComfyLayout layout, int port, Action<string, float> report, CancellationToken token)
		{
			string restart = Path.Combine(layout.Managed, "restart-required");
			if (File.Exists(restart))
			{
				await StopOwnedWorker(layout, token);
				File.Delete(restart);
			}
			using (var client = new ComfyClient(port))
			{
				try
				{
					JObject nodes = await client.Get("object_info", token);
					CheckNodes(nodes);
					await CheckWorker(client, layout, token);
					report("ComfyUI connected", 1);
					return;
				}
				catch (HttpRequestException)
				{
				}
				string runtime = File.ReadAllText(Path.Combine(layout.Managed, "runtime-path.txt")).Trim();
				string log = Path.Combine(layout.Managed, "worker.log");
				Directory.CreateDirectory(Path.Combine(layout.Managed, "input"));
				Directory.CreateDirectory(Path.Combine(layout.Managed, "output"));
				string arguments = MotionProcess.Quote(Path.Combine(layout.Managed, "launch.py")) + " " + MotionProcess.Quote(runtime) + " " + MotionProcess.Quote(layout.Managed) + " --listen 127.0.0.1 --port " + port + " --disable-auto-launch --base-directory " + MotionProcess.Quote(layout.Managed) + " --extra-model-paths-config " + MotionProcess.Quote(Path.Combine(layout.Managed, "models.yaml")) + " --disable-all-custom-nodes --whitelist-custom-nodes video_motion";
				Process process = MotionProcess.Start(layout.Python, arguments, runtime, log);
				File.WriteAllText(Path.Combine(layout.Managed, "worker.json"), new JObject { ["pid"] = process.Id, ["started"] = process.StartTime.ToUniversalTime().ToString("O"), ["port"] = port }.ToString());
				report("Starting ComfyUI worker", 0);
				DateTime deadline = DateTime.UtcNow.AddMinutes(3);
				while (DateTime.UtcNow < deadline)
				{
					token.ThrowIfCancellationRequested();
					if (process.HasExited)
					{
						throw new InvalidOperationException("ComfyUI worker stopped. See " + log);
					}
					await Task.Delay(1000, token);
					try
					{
						JObject nodes = await client.Get("object_info", token);
						CheckNodes(nodes);
						await CheckWorker(client, layout, token);
						report("Ready", 1);
						return;
					}
					catch (HttpRequestException)
					{
					}
				}
				throw new TimeoutException("ComfyUI has not become ready. See " + log);
			}
		}

		private static bool CopyManaged(string source, string destination)
		{
			string content = File.ReadAllText(source);
			if (File.Exists(destination) && File.ReadAllText(destination) == content)
			{
				return false;
			}
			File.WriteAllText(destination, content, new UTF8Encoding(false));
			return true;
		}

		private static async Task CheckWorker(ComfyClient client, ComfyLayout layout, CancellationToken token)
		{
			JObject identity = await client.Get("video_motion/status", token);
			if ((int?)identity["version"] != 1 || !string.Equals((string)identity["managed"], Path.GetFullPath(layout.Managed), StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidOperationException("This port belongs to a different worker. Choose an unused port.");
			}
		}

		public static async Task StopOwnedWorker(ComfyLayout layout, CancellationToken token)
		{
			string receipt = Path.Combine(layout.Managed, "worker.json");
			if (!File.Exists(receipt))
			{
				return;
			}
			JObject record = JObject.Parse(File.ReadAllText(receipt));
			Process process;
			try
			{
				process = Process.GetProcessById((int)record["pid"]);
			}
			catch (ArgumentException)
			{
				return;
			}
			using (process)
			{
				DateTime started = record.Value<DateTime>("started").ToUniversalTime();
				if (Math.Abs((process.StartTime.ToUniversalTime() - started).TotalSeconds) > 0.01)
				{
					return;
				}
				using (var client = new ComfyClient((int)record["port"]))
				{
					try
					{
						JObject queue = await client.Get("queue", token);
						if (((JArray)queue["queue_running"]).Count > 0 || ((JArray)queue["queue_pending"]).Count > 0)
						{
							throw new InvalidOperationException("Finish or cancel active captures before restarting the Video Motion worker.");
						}
					}
					catch (HttpRequestException)
					{
					}
				}
				process.Kill();
				for (int i = 0; i < 50 && !process.HasExited; i++)
				{
					await Task.Delay(100, token);
				}
			}
		}

		public static void CheckNodes(JObject nodes)
		{
			foreach (string name in new[] { "VideoMotionFrames", "VideoMotionSelectPerson", "VideoMotionSave", "SAM3DBody_Loader", "SAM3DBody_Predict", "RTDETR_detect", "LoadMoGeModel", "MoGeInference", "MoGeGeometryToFOV" })
			{
				if (nodes[name] == null)
				{
					throw new InvalidOperationException("The server on this port is missing " + name + ". Use an unused port for the Video Motion worker.");
				}
			}
		}

		private static async Task<bool> Verify(string path, string expected, string managed, CancellationToken token)
		{
			var file = new FileInfo(path);
			string receipt = Path.Combine(managed, "verified-" + expected + ".json");
			long length = file.Length;
			long modified = file.LastWriteTimeUtc.Ticks;
			if (File.Exists(receipt))
			{
				try
				{
					JObject record = JObject.Parse(File.ReadAllText(receipt));
					if ((string)record["path"] == file.FullName && (long?)record["length"] == length && (long?)record["modified"] == modified)
					{
						return true;
					}
				}
				catch (Newtonsoft.Json.JsonException)
				{
				}
			}
			bool valid = await Hash(path, token) == expected;
			file.Refresh();
			if (valid && file.Length == length && file.LastWriteTimeUtc.Ticks == modified)
			{
				File.WriteAllText(receipt, new JObject { ["path"] = file.FullName, ["length"] = length, ["modified"] = modified }.ToString());
				return true;
			}
			return false;
		}

		private static async Task<string> Hash(string path, CancellationToken token)
		{
			return await Task.Run(() =>
			{
				using (SHA256 hash = SHA256.Create())
				using (Stream stream = File.OpenRead(path))
				{
					var buffer = new byte[1024 * 1024];
					int read;
					while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
					{
						token.ThrowIfCancellationRequested();
						hash.TransformBlock(buffer, 0, read, buffer, 0);
					}
					hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
					return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
				}
			}, token);
		}

		private static async Task Download(string url, string path, string expectedHash, Action<string, float> report, CancellationToken token)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			string part = path + ".partial";
			long offset = File.Exists(part) ? new FileInfo(part).Length : 0;
			using (var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
			using (var request = new HttpRequestMessage(HttpMethod.Get, url))
			{
				if (offset > 0)
				{
					request.Headers.Range = new RangeHeaderValue(offset, null);
				}
				using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
				{
					response.EnsureSuccessStatusCode();
					if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
					{
						offset = 0;
					}
					long total = (response.Content.Headers.ContentLength ?? 0) + offset;
					using (Stream source = await response.Content.ReadAsStreamAsync())
					using (Stream target = new FileStream(part, offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
					{
						var buffer = new byte[1024 * 1024];
						int count;
						while ((count = await source.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
						{
							await target.WriteAsync(buffer, 0, count, token);
							offset += count;
							report("Downloading " + Path.GetFileName(path) + " · " + (offset / 1048576) + " MB", total > 0 ? (float)((double)offset / total) : 0);
						}
					}
				}
			}
			if (expectedHash.Length > 0 && await Hash(part, token) != expectedHash)
			{
				File.Move(part, part + ".invalid-" + DateTime.UtcNow.Ticks);
				throw new InvalidDataException("Downloaded file failed SHA256 validation: " + path);
			}
			if (File.Exists(path))
			{
				File.Replace(part, path, null);
			}
			else
			{
				File.Move(part, path);
			}
		}
	}
}
