using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace VideoMotion
{
	public sealed class ComfyClient : IDisposable
	{
		private readonly HttpClient client;

		public ComfyClient(int port)
		{
			client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port + "/"), Timeout = TimeSpan.FromSeconds(30) };
		}

		public async Task<JObject> Get(string path, CancellationToken token)
		{
			try
			{
				using (HttpResponseMessage response = await client.GetAsync(path, token))
				{
					string text = await response.Content.ReadAsStringAsync();
					if (!response.IsSuccessStatusCode)
					{
						throw new InvalidOperationException("ComfyUI " + (int)response.StatusCode + ": " + text);
					}
					return JObject.Parse(text);
				}
			}
			catch (OperationCanceledException) when (!token.IsCancellationRequested)
			{
				throw Timeout(path);
			}
		}

		public async Task<JObject> Post(string path, JObject body, CancellationToken token)
		{
			try
			{
				using (var content = new StringContent(body.ToString(), Encoding.UTF8, "application/json"))
				using (HttpResponseMessage response = await client.PostAsync(path, content, token))
				{
					string text = await response.Content.ReadAsStringAsync();
					if (!response.IsSuccessStatusCode)
					{
						throw new InvalidOperationException("ComfyUI " + (int)response.StatusCode + ": " + text);
					}
					return string.IsNullOrWhiteSpace(text) ? new JObject() : JObject.Parse(text);
				}
			}
			catch (OperationCanceledException) when (!token.IsCancellationRequested)
			{
				throw Timeout(path);
			}
		}

		public async Task Download(JToken artifact, string destination, CancellationToken token)
		{
			string url = "view?filename=" + Uri.EscapeDataString((string)artifact["filename"]) + "&subfolder=" + Uri.EscapeDataString((string)artifact["subfolder"] ?? "") + "&type=output";
			try
			{
				using (HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
				{
					response.EnsureSuccessStatusCode();
					using (Stream source = await response.Content.ReadAsStreamAsync())
					using (Stream target = File.Create(destination + ".download"))
					{
						await source.CopyToAsync(target, 81920, token);
					}
				}
			}
			catch (OperationCanceledException) when (!token.IsCancellationRequested)
			{
				throw Timeout("view");
			}
			if (File.Exists(destination))
			{
				File.Replace(destination + ".download", destination, destination + ".backup");
			}
			else
			{
				File.Move(destination + ".download", destination);
			}
		}

		public async Task Cancel(string promptId, CancellationToken token)
		{
			await Post("queue", new JObject { ["delete"] = new JArray(promptId) }, token);
			JObject queue = await Get("queue", token);
			foreach (JToken entry in (JArray)queue["queue_running"])
			{
				if ((string)entry[1] == promptId)
				{
					await Post("interrupt", new JObject { ["prompt_id"] = promptId }, token);
					break;
				}
			}
		}

		public void Dispose() => client.Dispose();

		private TimeoutException Timeout(string path) => new TimeoutException("ComfyUI did not answer /" + path + " within " + client.Timeout.TotalSeconds + " s. Check worker.log.");
	}
}
