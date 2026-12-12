using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Providers.ElevenLabs
{
    public sealed class ElevenLabsException : Exception
    {
        public readonly int Status;
        public readonly string Code;
        public ElevenLabsException(int status, string code, string message) : base(message) { Status = status; Code = code; }
    }

    /// <summary>ElevenLabs REST API (sound effects, text to speech, music, voices). Runs on a worker thread.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ElevenLabsClient
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        public sealed class AudioReply
        {
            public byte[] Bytes;
            /// <summary>Credits ElevenLabs charged, from its character-cost header when it sends one.</summary>
            public int? Cost;
        }

        /// <summary>Credits used in the current billing period (needs the key's user_read permission), or null.</summary>
        public static async Task<long?> UsedCredits(string baseUrl, string key, CancellationToken ct)
        {
            try
            {
                var json = await GetJson(baseUrl, key, "/v1/user/subscription", ct).ConfigureAwait(false);
                return json.Value<long?>("character_count");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; }
        }

        /// <summary>POSTs JSON and returns the audio bytes.</summary>
        public static Task<AudioReply> PostAudio(string baseUrl, string key, string path, string outputFormat, JObject body, CancellationToken ct)
        {
            var url = $"{baseUrl.TrimEnd('/')}{path}" + (outputFormat != null ? $"?output_format={outputFormat}" : "");
            var json = body.ToString(Formatting.None);
            return Task.Run(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    request.Headers.TryAddWithoutValidation("xi-api-key", key);
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, Encoding.UTF8.GetString(bytes));
                        int? cost = null;
                        if (response.Headers.TryGetValues("character-cost", out var values))
                            foreach (var value in values)
                                if (int.TryParse(value, out var n)) cost = n;
                        return new AudioReply { Bytes = bytes, Cost = cost };
                    }
                }
            }, ct);
        }

        public static Task<JObject> GetJson(string baseUrl, string key, string pathAndQuery, CancellationToken ct)
        {
            var url = baseUrl.TrimEnd('/') + pathAndQuery;
            return Task.Run(async () =>
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.TryAddWithoutValidation("xi-api-key", key);
                    using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, text);
                        return JObject.Parse(text);
                    }
                }
            }, ct);
        }

        /// <summary>Turns ElevenLabs' error bodies into something the user can act on.</summary>
        static ElevenLabsException Error(int status, string body)
        {
            string code = null, message = body;
            try
            {
                var detail = JObject.Parse(body)["detail"];
                if (detail is JObject d)
                {
                    code = d.Value<string>("status") ?? d.Value<string>("code");
                    message = d.Value<string>("message") ?? d.ToString(Formatting.None);
                }
                else if (detail is JArray list)
                    message = string.Join("; ", list.OfTypeJObject(o => (o.Value<string>("msg") ?? o.ToString(Formatting.None)) + (o["loc"] is JArray loc ? $" ({string.Join(".", loc)})" : "")));
                else if (detail != null) message = detail.ToString();
            }
            catch (JsonException) { /* not JSON */ }
            if (message != null && message.Length > 600) message = message.Substring(0, 600) + "…";

            var lower = (message ?? "").ToLowerInvariant();
            if (status == 401 && lower.Contains("permission"))
                return new ElevenLabsException(status, code, $"The ElevenLabs key is missing a permission: {message} Turn it on for the key at elevenlabs.io › Developers › API keys.");
            if (status == 401) return new ElevenLabsException(status, code, "ElevenLabs refused the key (401). Check it in Preferences › AI Agent. " + message);
            if (code == "quota_exceeded" || lower.Contains("quota") || lower.Contains("credits"))
                return new ElevenLabsException(status, "quota_exceeded", "Not enough ElevenLabs credits left: " + message);
            return new ElevenLabsException(status, code, $"ElevenLabs error {status}: {message}");
        }

        static string[] OfTypeJObject(this JArray array, Func<JObject, string> select)
        {
            var list = new System.Collections.Generic.List<string>();
            foreach (var item in array) if (item is JObject o) list.Add(select(o));
            return list.ToArray();
        }
    }
}
