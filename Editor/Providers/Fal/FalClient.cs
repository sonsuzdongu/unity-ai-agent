using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Providers.Fal
{
    public sealed class FalException : Exception
    {
        public FalException(string message) : base(message) { }
    }

    /// <summary>
    /// fal.ai queue API: submit a request, poll its status, then read the result
    /// (https://fal.ai/docs/model-apis/model-endpoints/queue). Runs on a worker thread.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class FalClient
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        /// <summary>Runs an endpoint (e.g. "tripo3d/h3.5/text-to-3d") and returns its output JSON. progress gets short status lines.</summary>
        public static Task<(JObject output, string requestId)> Run(string baseUrl, string key, string endpoint, JObject input,
            Action<string> progress, CancellationToken ct, TimeSpan? timeout = null)
        {
            return Task.Run(() => RunAsync(baseUrl, key, endpoint, input, progress, ct, timeout ?? TimeSpan.FromMinutes(20)), ct);
        }

        static async Task<(JObject, string)> RunAsync(string baseUrl, string key, string endpoint, JObject input,
            Action<string> progress, CancellationToken ct, TimeSpan timeout)
        {
            var submitted = await Send(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/{endpoint}", key, input, ct).ConfigureAwait(false);
            var requestId = submitted.Value<string>("request_id");
            var statusUrl = submitted.Value<string>("status_url");
            var responseUrl = submitted.Value<string>("response_url");
            var cancelUrl = submitted.Value<string>("cancel_url");
            if (statusUrl == null || responseUrl == null) throw new FalException("fal.ai did not return a request to follow: " + Clip(submitted.ToString(Formatting.None)));

            var started = DateTime.UtcNow;
            var delay = TimeSpan.FromSeconds(1.5);
            try
            {
                while (true)
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    if (delay < TimeSpan.FromSeconds(4)) delay += TimeSpan.FromMilliseconds(500);
                    var status = await Send(HttpMethod.Get, statusUrl, key, null, ct).ConfigureAwait(false);
                    var seconds = (int)(DateTime.UtcNow - started).TotalSeconds;
                    switch (status.Value<string>("status"))
                    {
                        case "IN_QUEUE":
                            progress?.Invoke($"Waiting in fal.ai's queue (position {status.Value<int?>("queue_position") ?? 0}), {seconds} s");
                            break;
                        case "IN_PROGRESS":
                            progress?.Invoke($"Generating on fal.ai, {seconds} s");
                            break;
                        case "COMPLETED":
                            // A failed request is also COMPLETED: the result request carries the error.
                            return (await Send(HttpMethod.Get, responseUrl, key, null, ct).ConfigureAwait(false), requestId);
                    }
                    if (DateTime.UtcNow - started > timeout) throw new FalException($"fal.ai did not finish in {timeout.TotalMinutes:0} minutes (request {requestId}).");
                }
            }
            catch (OperationCanceledException)
            {
                if (cancelUrl != null)
                {
                    try { await Send(HttpMethod.Put, cancelUrl, key, null, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception) { /* best effort */ }
                }
                throw;
            }
        }

        static async Task<JObject> Send(HttpMethod method, string url, string key, JObject body, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(method, url))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Key " + key);
                if (body != null) request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        var status = (int)response.StatusCode;
                        var detail = Detail(text);
                        if (status == 401 || status == 403) throw new FalException($"fal.ai refused the key ({status}). Check it in Preferences › AI Agent. {detail}");
                        if (status == 402) throw new FalException("fal.ai says the account has no balance left (402). " + detail);
                        throw new FalException($"fal.ai error {status}: {detail}");
                    }
                    try { return JObject.Parse(text); }
                    catch (JsonException) { throw new FalException("fal.ai sent something that is not JSON: " + Clip(text)); }
                }
            }
        }

        /// <summary>
        /// Puts a local file on fal's CDN for a model to read and returns its URL. The file expires after a day
        /// (it is only an input). restUrl is https://rest.fal.ai, or a test server.
        /// </summary>
        public static Task<string> Upload(string restUrl, string key, byte[] bytes, string contentType, string fileName, CancellationToken ct)
        {
            return Task.Run(async () =>
            {
                string uploadUrl, fileUrl;
                using (var request = new HttpRequestMessage(HttpMethod.Post, $"{restUrl.TrimEnd('/')}/storage/upload/initiate?storage_type=fal-cdn-v3"))
                {
                    request.Headers.TryAddWithoutValidation("Authorization", "Key " + key);
                    request.Headers.TryAddWithoutValidation("X-Fal-Object-Lifecycle", "{\"expiration_duration_seconds\":86400}");
                    var body = new JObject { ["content_type"] = contentType, ["file_name"] = fileName };
                    request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            var status = (int)response.StatusCode;
                            if (status == 401 || status == 403) throw new FalException($"fal.ai refused the key for uploads ({status}). {Detail(text)}");
                            throw new FalException($"fal.ai upload error {status}: {Detail(text)}");
                        }
                        var json = JObject.Parse(text);
                        uploadUrl = json.Value<string>("upload_url");
                        fileUrl = json.Value<string>("file_url");
                        if (uploadUrl == null || fileUrl == null) throw new FalException("fal.ai did not return an upload address: " + Clip(text));
                    }
                }
                using (var put = new HttpRequestMessage(HttpMethod.Put, uploadUrl))
                {
                    put.Content = new ByteArrayContent(bytes);
                    put.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                    using (var response = await Http.SendAsync(put, ct).ConfigureAwait(false))
                        if (!response.IsSuccessStatusCode) throw new FalException($"Uploading {fileName} to fal.ai failed ({(int)response.StatusCode}).");
                }
                return fileUrl;
            }, ct);
        }

        public static async Task<byte[]> Download(string url, CancellationToken ct)
        {
            using (var response = await Http.GetAsync(url, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) throw new FalException($"Download failed ({(int)response.StatusCode}): {url}");
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        static string Detail(string body)
        {
            try
            {
                var json = JObject.Parse(body);
                var detail = json["detail"];
                if (detail is JArray items)
                {
                    var parts = new StringBuilder();
                    foreach (var item in items)
                        parts.Append(item.Value<string>("msg") ?? item.ToString(Formatting.None))
                             .Append(item["loc"] is JArray loc ? $" ({string.Join(".", loc)})" : "").Append("; ");
                    return parts.ToString().TrimEnd(' ', ';');
                }
                if (detail != null) return detail.ToString();
                return json.Value<string>("error") ?? Clip(body);
            }
            catch (JsonException) { return Clip(body); }
        }

        static string Clip(string s) => s == null ? "" : s.Length <= 600 ? s : s.Substring(0, 600) + "…";
    }
}
