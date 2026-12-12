using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Providers.Anthropic
{
    // Raw HTTP on purpose: the official C# SDK (NuGet "Anthropic") pulls in System.Text.Json 10,
    // Microsoft.Extensions.AI.Abstractions, System.Net.ServerSentEvents and more. Unity has no NuGet
    // resolver, and shipping those DLLs inside a package collides with other packages that ship their
    // own copies, so a Unity plugin talks to the Messages API directly.

    public sealed class AnthropicException : Exception
    {
        public readonly int Status;
        public readonly string ErrorType;
        public readonly bool Retryable;
        public readonly TimeSpan? RetryAfter;

        public AnthropicException(int status, string errorType, string message, bool retryable, TimeSpan? retryAfter = null)
            : base(message)
        {
            Status = status;
            ErrorType = errorType;
            Retryable = retryable;
            RetryAfter = retryAfter;
        }
    }

    /// <summary>
    /// Streaming events. They are raised on a worker thread: implementations hand them over to the
    /// main thread themselves.
    /// </summary>
    public interface IStreamListener
    {
        /// <summary>A retry starts from scratch: drop any partial output shown so far.</summary>
        void OnReset();
        void OnBlockStart(int index, string type, string toolName);
        /// <summary>kind is "text", "thinking" or "input_json".</summary>
        void OnDelta(int index, string kind, string text);
        void OnRetry(int attempt, TimeSpan delay, string reason);
    }

    public sealed class AnthropicResponse
    {
        public string Id;
        public string Model;
        public string StopReason;
        public JObject StopDetails;
        public JObject Usage = new JObject();
        public JArray Content = new JArray();
        /// <summary>tool_use id → raw input text that was not valid JSON (eager input streaming does not validate).</summary>
        public readonly Dictionary<string, string> InvalidToolInput = new Dictionary<string, string>();
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class AnthropicClient
    {
        public const string ApiVersion = "2026-10-21";
        const int MaxAttempts = 4;

        static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>Streams one Messages API request on a worker thread and returns the assembled message.</summary>
        /// <param name="headers">Extra headers, e.g. a Cloudflare AI Gateway's cf-aig-authorization.</param>
        public static Task<AnthropicResponse> StreamAsync(string baseUrl, string apiKey, JObject body,
            IList<string> betas, IStreamListener listener, CancellationToken ct, IDictionary<string, string> headers = null)
        {
            var json = body.ToString(Formatting.None);
            return Task.Run(() => StreamWithRetries(baseUrl, apiKey, json, betas, listener, ct, headers), ct);
        }

        static async Task<AnthropicResponse> StreamWithRetries(string baseUrl, string apiKey, string json,
            IList<string> betas, IStreamListener listener, CancellationToken ct, IDictionary<string, string> headers)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await StreamOnce(baseUrl, apiKey, json, betas, listener, ct, headers).ConfigureAwait(false);
                }
                catch (AnthropicException e) when (e.Retryable && attempt < MaxAttempts && !ct.IsCancellationRequested)
                {
                    await Backoff(attempt, e.RetryAfter, e.Message, listener, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException e) when (attempt < MaxAttempts && !ct.IsCancellationRequested)
                {
                    await Backoff(attempt, null, "network error: " + e.Message, listener, ct).ConfigureAwait(false);
                }
                catch (IOException e) when (attempt < MaxAttempts && !ct.IsCancellationRequested)
                {
                    await Backoff(attempt, null, "connection lost: " + e.Message, listener, ct).ConfigureAwait(false);
                }
            }
        }

        static async Task Backoff(int attempt, TimeSpan? retryAfter, string reason, IStreamListener listener, CancellationToken ct)
        {
            var delay = retryAfter ?? TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Pow(2, attempt - 1)));
            if (delay > TimeSpan.FromSeconds(60)) delay = TimeSpan.FromSeconds(60);
            listener.OnRetry(attempt, delay, reason);
            await Task.Delay(delay, ct).ConfigureAwait(false);
            listener.OnReset();
        }

        static async Task<AnthropicResponse> StreamOnce(string baseUrl, string apiKey, string json,
            IList<string> betas, IStreamListener listener, CancellationToken ct, IDictionary<string, string> headers)
        {
            var url = baseUrl.TrimEnd('/') + "/v1/messages";
            using (var request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                // No key through a gateway that holds it (Cloudflare stored keys or Unified Billing).
                if (!string.IsNullOrEmpty(apiKey)) request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                if (headers != null)
                    foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
                if (betas != null && betas.Count > 0)
                    request.Headers.TryAddWithoutValidation("anthropic-beta", string.Join(",", betas));
                request.Headers.TryAddWithoutValidation("accept", "text/event-stream");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        throw FromHttpError((int)response.StatusCode, text, RetryAfter(response));
                    }

                    var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    // ReadLineAsync cannot be cancelled: disposing the response unblocks it.
                    using (ct.Register(() => { try { response.Dispose(); } catch { /* already gone */ } }))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var assembler = new StreamAssembler(listener);
                        string eventName = null;
                        var data = new StringBuilder();
                        while (!assembler.Done)
                        {
                            string line;
                            try
                            {
                                line = await reader.ReadLineAsync().ConfigureAwait(false);
                            }
                            catch (Exception) when (ct.IsCancellationRequested)
                            {
                                throw new OperationCanceledException(ct);
                            }

                            if (line == null) break;
                            if (line.Length == 0)
                            {
                                if (data.Length > 0) assembler.Handle(eventName, data.ToString());
                                data.Clear();
                                eventName = null;
                                continue;
                            }
                            if (line[0] == ':') continue;
                            if (line.StartsWith("event:", StringComparison.Ordinal))
                                eventName = line.Substring(6).Trim();
                            else if (line.StartsWith("data:", StringComparison.Ordinal))
                            {
                                if (data.Length > 0) data.Append('\n');
                                data.Append(line.Substring(5).TrimStart());
                            }
                        }
                        if (!assembler.Done && data.Length > 0) assembler.Handle(eventName, data.ToString());

                        ct.ThrowIfCancellationRequested();
                        if (!assembler.Done)
                            throw new AnthropicException(0, "stream_ended", "The response stream ended before the message was complete.", true);
                        return assembler.Result;
                    }
                }
            }
        }

        static TimeSpan? RetryAfter(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            if (header == null) return null;
            if (header.Delta.HasValue) return header.Delta.Value;
            if (header.Date.HasValue)
            {
                var wait = header.Date.Value - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }
            return null;
        }

        static AnthropicException FromHttpError(int status, string body, TimeSpan? retryAfter)
        {
            string type = "http_error", message = body;
            try
            {
                var error = JObject.Parse(body)["error"] as JObject;
                if (error != null)
                {
                    type = error.Value<string>("type") ?? type;
                    message = error.Value<string>("message") ?? body;
                }
            }
            catch (JsonException) { /* not JSON: keep the raw body */ }

            if (status == 401) message = "The API key was rejected (401). Check the key in Preferences > AI Agent. " + message;
            if (status == 403) message = "This key has no permission for the request (403). " + message;
            if (message != null && message.Length > 1500) message = message.Substring(0, 1500) + "…";

            bool retryable = status == 408 || status == 409 || status == 429 || status >= 500;
            return new AnthropicException(status, type, $"{status} {type}: {message}", retryable, retryAfter);
        }

        /// <summary>Builds the final message out of server-sent events.</summary>
        sealed class StreamAssembler
        {
            sealed class Block
            {
                public JObject Start;
                public StringBuilder Text;
                public StringBuilder Thinking;
                public StringBuilder Signature;
                public StringBuilder Json;
                public JArray Citations;
            }

            readonly IStreamListener listener;
            readonly Dictionary<int, Block> open = new Dictionary<int, Block>();
            readonly SortedDictionary<int, JObject> finished = new SortedDictionary<int, JObject>();
            public readonly AnthropicResponse Result = new AnthropicResponse();
            public bool Done;

            public StreamAssembler(IStreamListener listener) { this.listener = listener; }

            public void Handle(string eventName, string data)
            {
                JObject e;
                try { e = JObject.Parse(data); }
                catch (JsonException) { return; }

                var type = e.Value<string>("type") ?? eventName;
                switch (type)
                {
                    case "message_start":
                    {
                        var message = e["message"] as JObject;
                        if (message == null) break;
                        Result.Id = message.Value<string>("id");
                        Result.Model = message.Value<string>("model");
                        if (message["usage"] is JObject usage) Result.Usage = (JObject)usage.DeepClone();
                        break;
                    }
                    case "content_block_start":
                    {
                        int index = e.Value<int>("index");
                        var block = e["content_block"] as JObject ?? new JObject();
                        open[index] = new Block { Start = (JObject)block.DeepClone() };
                        listener.OnBlockStart(index, block.Value<string>("type"), block.Value<string>("name"));
                        var initialText = block.Value<string>("text");
                        if (!string.IsNullOrEmpty(initialText)) listener.OnDelta(index, "text", initialText);
                        break;
                    }
                    case "content_block_delta":
                    {
                        int index = e.Value<int>("index");
                        if (!open.TryGetValue(index, out var b)) break;
                        var delta = e["delta"] as JObject;
                        if (delta == null) break;
                        switch (delta.Value<string>("type"))
                        {
                            case "text_delta":
                            {
                                var t = delta.Value<string>("text") ?? "";
                                (b.Text ?? (b.Text = new StringBuilder())).Append(t);
                                listener.OnDelta(index, "text", t);
                                break;
                            }
                            case "thinking_delta":
                            {
                                var t = delta.Value<string>("thinking") ?? "";
                                (b.Thinking ?? (b.Thinking = new StringBuilder())).Append(t);
                                listener.OnDelta(index, "thinking", t);
                                break;
                            }
                            case "signature_delta":
                                (b.Signature ?? (b.Signature = new StringBuilder())).Append(delta.Value<string>("signature") ?? "");
                                break;
                            case "input_json_delta":
                            {
                                var t = delta.Value<string>("partial_json") ?? "";
                                (b.Json ?? (b.Json = new StringBuilder())).Append(t);
                                listener.OnDelta(index, "input_json", t);
                                break;
                            }
                            case "citations_delta":
                                if (delta["citation"] != null)
                                    (b.Citations ?? (b.Citations = new JArray())).Add(delta["citation"].DeepClone());
                                break;
                        }
                        break;
                    }
                    case "content_block_stop":
                    {
                        int index = e.Value<int>("index");
                        Finish(index);
                        break;
                    }
                    case "message_delta":
                    {
                        if (e["delta"] is JObject delta)
                        {
                            var stop = delta.Value<string>("stop_reason");
                            if (stop != null) Result.StopReason = stop;
                            if (delta["stop_details"] is JObject details) Result.StopDetails = details;
                        }
                        if (e["usage"] is JObject usage)
                            foreach (var p in usage.Properties()) Result.Usage[p.Name] = p.Value.DeepClone();
                        break;
                    }
                    case "message_stop":
                    {
                        foreach (var index in open.Keys.ToList()) Finish(index);
                        Result.Content = new JArray(finished.Values);
                        Done = true;
                        break;
                    }
                    case "error":
                    {
                        var error = e["error"] as JObject;
                        var errorType = error?.Value<string>("type") ?? "stream_error";
                        var message = error?.Value<string>("message") ?? data;
                        bool retryable = errorType == "overloaded_error" || errorType == "api_error"
                                         || errorType == "rate_limit_error" || errorType == "timeout_error";
                        throw new AnthropicException(0, errorType, $"{errorType}: {message}", retryable);
                    }
                }
            }

            void Finish(int index)
            {
                if (!open.TryGetValue(index, out var b)) return;
                open.Remove(index);
                var final = (JObject)b.Start.DeepClone();
                if (b.Text != null) final["text"] = (final.Value<string>("text") ?? "") + b.Text;
                if (b.Thinking != null) final["thinking"] = (final.Value<string>("thinking") ?? "") + b.Thinking;
                if (b.Signature != null) final["signature"] = (final.Value<string>("signature") ?? "") + b.Signature;
                if (b.Citations != null) final["citations"] = b.Citations;
                if (b.Json != null)
                {
                    var raw = b.Json.ToString();
                    if (raw.Trim().Length == 0)
                    {
                        if (final["input"] == null) final["input"] = new JObject();
                    }
                    else
                    {
                        try
                        {
                            var parsed = JToken.Parse(raw);
                            if (parsed is JObject obj) final["input"] = obj;
                            else throw new JsonReaderException("tool input is not a JSON object");
                        }
                        catch (JsonException)
                        {
                            final["input"] = new JObject();
                            var id = final.Value<string>("id");
                            if (id != null) Result.InvalidToolInput[id] = raw;
                        }
                    }
                }
                finished[index] = final;
            }
        }
    }
}
