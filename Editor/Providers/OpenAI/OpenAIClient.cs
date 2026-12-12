using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Anthropic;

namespace Sonsuzdongu.AIAgent.Providers.OpenAI
{
    public sealed class OpenAIException : Exception
    {
        public readonly int Status;
        public bool Retryable => Status == 429 || Status >= 500 || Status == 0;
        public OpenAIException(int status, string message) : base(message) { Status = status; }
    }

    /// <summary>
    /// Any service that speaks the OpenAI Chat Completions API (OpenAI, OpenRouter, Gemini, DeepSeek, Mistral, xAI,
    /// Ollama, LM Studio…). The chat history stays in the Anthropic block format the rest of the plugin uses: requests
    /// are converted on the way out and the streamed answer is assembled back into text and tool_use blocks.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public static class OpenAIClient
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        const int MaxAttempts = 4;

        // ── Models ───────────────────────────────────────────────────────────────────────

        public sealed class RemoteModel
        {
            public string Id;
            public string Name;
            public double InputPerMillion, OutputPerMillion;
            /// <summary>Shown in the pick list only, e.g. "tool calling".</summary>
            public string Note;
        }

        static void AddHeaders(HttpRequestMessage request, string apiKey, IDictionary<string, string> headers)
        {
            if (!string.IsNullOrEmpty(apiKey)) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
            if (headers != null)
                foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        /// <summary>Cloudflare's REST root (…/client/v4/accounts/{id}/ai/v1): its catalog is …/ai/models/search, not /models.</summary>
        static readonly Regex CloudflareRest = new Regex(@"^(?<root>.*/client/v4/accounts/[^/]+/ai)/v1/?$", RegexOptions.IgnoreCase);

        /// <summary>
        /// GET {base}/models. OpenRouter also returns names and prices (per token), which fill the pool entry. Cloudflare's
        /// REST root falls back to the Workers AI catalog (text generation models, marked when they call tools).
        /// </summary>
        public static Task<List<RemoteModel>> ListModels(string baseUrl, string apiKey, CancellationToken ct, IDictionary<string, string> headers = null) => Task.Run(async () =>
        {
            var cloudflare = CloudflareRest.Match(baseUrl.Trim());
            try { return await ListFrom(baseUrl.TrimEnd('/') + "/models", apiKey, headers, ct).ConfigureAwait(false); }
            catch (OpenAIException) when (cloudflare.Success)
            {
                return await ListFrom(cloudflare.Groups["root"].Value + "/models/search?task=Text%20Generation&per_page=1000", apiKey, headers, ct).ConfigureAwait(false);
            }
        }, ct);

        static async Task<List<RemoteModel>> ListFrom(string url, string apiKey, IDictionary<string, string> headers, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                AddHeaders(request, apiKey, headers);
                using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) throw new OpenAIException((int)response.StatusCode, ErrorMessage((int)response.StatusCode, text));
                    var json = JToken.Parse(text);
                    if (json is JObject wrapped && wrapped["success"]?.Type == JTokenType.Boolean && !wrapped.Value<bool>("success"))
                        throw new OpenAIException(0, wrapped["errors"]?.ToString(Formatting.None) ?? text);
                    var items = (json is JObject o ? o["data"] ?? o["models"] ?? o["result"] : json) as JArray ?? new JArray();
                    double Number(JToken t) => t != null && double.TryParse(t.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                    return items.OfType<JObject>()
                        .Select(m =>
                        {
                            var name = m.Value<string>("name");
                            var id = m.Value<string>("id");
                            // Cloudflare's catalog: the model id is the name (@cf/…); id is an internal uuid.
                            bool catalog = name != null && name.StartsWith("@", StringComparison.Ordinal);
                            var model = new RemoteModel
                            {
                                Id = catalog ? name : id ?? name,
                                Name = catalog ? null : name ?? m.Value<string>("display_name"),
                                InputPerMillion = Number(m["pricing"]?["prompt"]) * 1_000_000,
                                OutputPerMillion = Number(m["pricing"]?["completion"]) * 1_000_000,
                            };
                            var notes = new List<string>();
                            foreach (var property in (m["properties"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                            {
                                var key = property.Value<string>("property_id");
                                var value = property["value"];
                                if (key == "function_calling" && value?.ToString() == "true") notes.Add("tool calling");
                                else if (key == "beta" && value?.ToString() == "true") notes.Add("beta");
                                else if (key == "price" && value is JArray prices)
                                    foreach (var price in prices.OfType<JObject>())
                                    {
                                        var unit = price.Value<string>("unit") ?? "";
                                        if (unit.IndexOf("input", StringComparison.OrdinalIgnoreCase) >= 0) model.InputPerMillion = Number(price["price"]);
                                        else if (unit.IndexOf("output", StringComparison.OrdinalIgnoreCase) >= 0) model.OutputPerMillion = Number(price["price"]);
                                    }
                            }
                            if (notes.Count > 0) model.Note = string.Join(", ", notes);
                            return model;
                        })
                        .Where(m => !string.IsNullOrEmpty(m.Id))
                        .OrderBy(m => m.Note != null && m.Note.Contains("tool calling") ? 0 : 1)
                        .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
        }

        // ── Requests ─────────────────────────────────────────────────────────────────────

        /// <summary>Builds the Chat Completions body from the system text, the history and the plugin's tools.</summary>
        public static JObject BuildRequest(string model, string system, IEnumerable<JObject> history, JArray anthropicTools, int maxTokens, bool usageInStream, bool maxCompletionTokens)
        {
            var body = new JObject
            {
                ["model"] = model,
                ["stream"] = true,
                ["messages"] = Messages(system, history),
            };
            var tools = Tools(anthropicTools);
            if (tools.Count > 0)
            {
                body["tools"] = tools;
                body["tool_choice"] = "auto";
            }
            if (usageInStream) body["stream_options"] = new JObject { ["include_usage"] = true };
            body[maxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = maxTokens;
            return body;
        }

        /// <summary>The plugin's tools as functions; Anthropic's server tools (web search) have no equivalent and are left out.</summary>
        public static JArray Tools(JArray anthropicTools)
        {
            var list = new JArray();
            foreach (var tool in anthropicTools?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                if (tool["type"] != null || tool["input_schema"] == null) continue;
                list.Add(new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = tool.Value<string>("name"),
                        ["description"] = tool.Value<string>("description") ?? "",
                        ["parameters"] = tool["input_schema"].DeepClone(),
                    },
                });
            }
            return list;
        }

        /// <summary>Anthropic-format history → Chat Completions messages.</summary>
        public static JArray Messages(string system, IEnumerable<JObject> history)
        {
            var messages = new JArray();
            if (!string.IsNullOrWhiteSpace(system)) messages.Add(new JObject { ["role"] = "system", ["content"] = system });
            foreach (var message in history)
            {
                var role = message.Value<string>("role");
                var content = message["content"];
                if (content == null) continue;
                if (content.Type == JTokenType.String)
                {
                    messages.Add(new JObject { ["role"] = role == "assistant" ? "assistant" : role == "system" ? "system" : "user", ["content"] = content.ToString() });
                    continue;
                }
                var blocks = (content as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
                if (role == "assistant")
                {
                    var text = string.Join("\n\n", blocks.Where(b => b.Value<string>("type") == "text").Select(b => b.Value<string>("text")).Where(t => !string.IsNullOrEmpty(t)));
                    var calls = new JArray(blocks.Where(b => b.Value<string>("type") == "tool_use").Select(b => new JObject
                    {
                        ["id"] = b.Value<string>("id"),
                        ["type"] = "function",
                        ["function"] = new JObject
                        {
                            ["name"] = b.Value<string>("name"),
                            ["arguments"] = (b["input"] ?? new JObject()).ToString(Formatting.None),
                        },
                    }));
                    if (text.Length == 0 && calls.Count == 0) continue;
                    var assistant = new JObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? (JToken)text : JValue.CreateNull() };
                    if (calls.Count > 0) assistant["tool_calls"] = calls;
                    messages.Add(assistant);
                    continue;
                }
                if (role == "system")
                {
                    var text = string.Join("\n", blocks.Where(b => b.Value<string>("type") == "text").Select(b => b.Value<string>("text")));
                    if (text.Length > 0) messages.Add(new JObject { ["role"] = "system", ["content"] = text });
                    continue;
                }

                // A user turn: tool results first (each its own "tool" message), then text and images.
                var toolImages = new JArray();
                foreach (var result in blocks.Where(b => b.Value<string>("type") == "tool_result"))
                {
                    var resultText = new StringBuilder();
                    if (result.Value<bool?>("is_error") == true) resultText.Append("[error] ");
                    var inner = result["content"];
                    if (inner?.Type == JTokenType.String) resultText.Append(inner);
                    else
                        foreach (var item in (inner as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                        {
                            if (item.Value<string>("type") == "text") resultText.AppendLine(item.Value<string>("text"));
                            else if (item.Value<string>("type") == "image") toolImages.Add(ImagePart(item));
                        }
                    messages.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = result.Value<string>("tool_use_id"), ["content"] = resultText.ToString().TrimEnd() });
                }
                var parts = new JArray();
                foreach (var block in blocks)
                {
                    switch (block.Value<string>("type"))
                    {
                        case "text": parts.Add(new JObject { ["type"] = "text", ["text"] = block.Value<string>("text") ?? "" }); break;
                        case "image": parts.Add(ImagePart(block)); break;
                    }
                }
                // Tool messages cannot carry pictures: they follow as a user message (captures, previews).
                if (toolImages.Count > 0)
                {
                    parts.Insert(0, new JObject { ["type"] = "text", ["text"] = "Images returned by the tools above:" });
                    foreach (var image in toolImages.Reverse()) parts.Insert(1, image);
                }
                parts = new JArray(parts.Where(p => p != null && p.Type != JTokenType.Null));
                if (parts.Count == 0) continue;
                bool onlyText = parts.All(p => p.Value<string>("type") == "text");
                messages.Add(new JObject
                {
                    ["role"] = "user",
                    ["content"] = onlyText ? (JToken)string.Join("\n\n", parts.Select(p => p.Value<string>("text"))) : parts,
                });
            }
            return messages;
        }

        static JObject ImagePart(JObject block)
        {
            var source = block["source"] as JObject;
            if (source == null) return null;
            var url = source.Value<string>("type") == "base64"
                ? $"data:{source.Value<string>("media_type")};base64,{source.Value<string>("data")}"
                : source.Value<string>("url");
            return url == null ? null : new JObject { ["type"] = "image_url", ["image_url"] = new JObject { ["url"] = url } };
        }

        // ── Streaming ────────────────────────────────────────────────────────────────────

        public static Task<AnthropicResponse> StreamAsync(string baseUrl, string apiKey, JObject body, IStreamListener listener, CancellationToken ct, IDictionary<string, string> headers = null)
        {
            var json = body.ToString(Formatting.None);
            var model = body.Value<string>("model");
            return Task.Run(async () =>
            {
                for (int attempt = 1; ; attempt++)
                {
                    try { return await StreamOnce(baseUrl, apiKey, json, model, listener, ct, headers).ConfigureAwait(false); }
                    catch (OpenAIException e) when (e.Retryable && attempt < MaxAttempts && !ct.IsCancellationRequested)
                    {
                        await Backoff(attempt, e.Message, listener, ct).ConfigureAwait(false);
                    }
                    catch (HttpRequestException e) when (attempt < MaxAttempts && !ct.IsCancellationRequested)
                    {
                        await Backoff(attempt, "network error: " + e.Message, listener, ct).ConfigureAwait(false);
                    }
                    catch (IOException e) when (attempt < MaxAttempts && !ct.IsCancellationRequested)
                    {
                        await Backoff(attempt, "connection lost: " + e.Message, listener, ct).ConfigureAwait(false);
                    }
                }
            }, ct);
        }

        static async Task Backoff(int attempt, string reason, IStreamListener listener, CancellationToken ct)
        {
            var delay = TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Pow(2, attempt - 1)));
            listener.OnRetry(attempt, delay, reason);
            await Task.Delay(delay, ct).ConfigureAwait(false);
            listener.OnReset();
        }

        sealed class ToolCall
        {
            public int Block;
            public string Id, Name;
            public readonly StringBuilder Arguments = new StringBuilder();
        }

        static async Task<AnthropicResponse> StreamOnce(string baseUrl, string apiKey, string json, string model, IStreamListener listener, CancellationToken ct, IDictionary<string, string> headers)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions"))
            {
                AddHeaders(request, apiKey, headers);
                request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        throw new OpenAIException((int)response.StatusCode, ErrorMessage((int)response.StatusCode, text));
                    }
                    var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using (ct.Register(() => { try { response.Dispose(); } catch { /* already gone */ } }))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var result = new AnthropicResponse { Model = model };
                        var text = new StringBuilder();
                        var thinking = new StringBuilder();
                        int textBlock = -1, thinkingBlock = -1, nextBlock = 0;
                        var calls = new SortedDictionary<int, ToolCall>();
                        string finish = null;
                        bool done = false;
                        while (!done)
                        {
                            string line;
                            try { line = await reader.ReadLineAsync().ConfigureAwait(false); }
                            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                            if (line == null) break;
                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            var data = line.Substring(5).Trim();
                            if (data == "[DONE]") { done = true; break; }
                            JObject chunk;
                            try { chunk = JObject.Parse(data); }
                            catch (JsonException) { continue; }
                            if (chunk["error"] is JObject streamError)
                                throw new OpenAIException(streamError.Value<int?>("code") ?? 0, streamError.Value<string>("message") ?? streamError.ToString(Formatting.None));
                            if (chunk["usage"] is JObject usage && usage.HasValues) result.Usage = Usage(usage);
                            if (chunk.Value<string>("model") is string m && m.Length > 0) result.Model = m;
                            var choice = (chunk["choices"] as JArray)?.OfType<JObject>().FirstOrDefault();
                            if (choice == null) continue;
                            var delta = choice["delta"] as JObject ?? choice["message"] as JObject;
                            if (delta != null)
                            {
                                // Reasoning text some services stream (DeepSeek, OpenRouter, Ollama): shown, never sent back.
                                var reasoning = delta.Value<string>("reasoning_content") ?? delta.Value<string>("reasoning");
                                if (!string.IsNullOrEmpty(reasoning))
                                {
                                    if (thinkingBlock < 0) { thinkingBlock = nextBlock++; listener.OnBlockStart(thinkingBlock, "thinking", null); }
                                    thinking.Append(reasoning);
                                    listener.OnDelta(thinkingBlock, "thinking", reasoning);
                                }
                                var content = delta.Value<string>("content");
                                if (!string.IsNullOrEmpty(content))
                                {
                                    if (textBlock < 0) { textBlock = nextBlock++; listener.OnBlockStart(textBlock, "text", null); }
                                    text.Append(content);
                                    listener.OnDelta(textBlock, "text", content);
                                }
                                foreach (var call in (delta["tool_calls"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                                {
                                    var index = call.Value<int?>("index") ?? calls.Count;
                                    if (!calls.TryGetValue(index, out var entry))
                                    {
                                        entry = new ToolCall { Block = nextBlock++ };
                                        calls[index] = entry;
                                    }
                                    var id = call.Value<string>("id");
                                    if (!string.IsNullOrEmpty(id) && entry.Id == null) entry.Id = id;
                                    var function = call["function"] as JObject;
                                    var name = function?.Value<string>("name");
                                    if (!string.IsNullOrEmpty(name) && entry.Name == null)
                                    {
                                        entry.Name = name;
                                        listener.OnBlockStart(entry.Block, "tool_use", name);
                                    }
                                    var args = function?["arguments"];
                                    if (args != null)
                                    {
                                        // Most send a string piece by piece; a few send the whole object at once.
                                        var piece = args.Type == JTokenType.String ? args.ToString() : args.ToString(Formatting.None);
                                        entry.Arguments.Append(piece);
                                        listener.OnDelta(entry.Block, "input_json", piece);
                                    }
                                }
                            }
                            var reason = choice.Value<string>("finish_reason");
                            if (!string.IsNullOrEmpty(reason)) finish = reason;
                        }
                        ct.ThrowIfCancellationRequested();
                        if (!done && finish == null) throw new OpenAIException(0, "The response stream ended before the answer was complete.");

                        if (thinking.Length > 0)
                            result.Content.Add(new JObject { ["type"] = "thinking", ["thinking"] = thinking.ToString(), ["source"] = "openai" });
                        if (text.Length > 0) result.Content.Add(new JObject { ["type"] = "text", ["text"] = text.ToString() });
                        foreach (var call in calls.Values)
                        {
                            if (string.IsNullOrEmpty(call.Name)) continue;
                            var id = SafeId(call.Id);
                            JObject input;
                            var raw = call.Arguments.ToString();
                            try { input = raw.Trim().Length == 0 ? new JObject() : JObject.Parse(raw); }
                            catch (JsonException)
                            {
                                input = new JObject();
                                result.InvalidToolInput[id] = raw;
                            }
                            result.Content.Add(new JObject { ["type"] = "tool_use", ["id"] = id, ["name"] = call.Name, ["input"] = input });
                        }
                        // Services that send no usage (stream_options refused, some local servers): a rough count, 4 characters a token.
                        if (result.Usage == null || !result.Usage.HasValues)
                            result.Usage = new JObject
                            {
                                ["input_tokens"] = Regex.Replace(json, "data:[^\"]{200,}", "").Length / 4 + 1000 * Regex.Matches(json, "\"image_url\"").Count,
                                ["output_tokens"] = (text.Length + thinking.Length + calls.Values.Sum(c => c.Arguments.Length)) / 4,
                                ["estimated"] = true,
                            };
                        result.StopReason = finish == "tool_calls" || finish == "function_call" || calls.Count > 0 && finish == "stop" ? "tool_use"
                            : finish == "length" ? "max_tokens"
                            : finish == "content_filter" ? "refusal"
                            : "end_turn";
                        if (result.StopReason == "refusal")
                            result.StopDetails = new JObject { ["category"] = "content_filter", ["explanation"] = "The service's content filter stopped the answer." };
                        return result;
                    }
                }
            }
        }

        /// <summary>Tool ids that Anthropic also accepts (letters, digits, _ and -), so a chat can switch services.</summary>
        static string SafeId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "call_" + Guid.NewGuid().ToString("N").Substring(0, 24);
            var clean = Regex.Replace(id, "[^a-zA-Z0-9_-]", "_");
            return clean.Length > 64 ? clean.Substring(0, 64) : clean;
        }

        /// <summary>Usage in the field names the cost code reads (Anthropic's).</summary>
        static JObject Usage(JObject usage)
        {
            long prompt = usage.Value<long?>("prompt_tokens") ?? usage.Value<long?>("input_tokens") ?? 0;
            long cached = usage["prompt_tokens_details"]?.Value<long?>("cached_tokens") ?? 0;
            long output = usage.Value<long?>("completion_tokens") ?? usage.Value<long?>("output_tokens") ?? 0;
            return new JObject
            {
                ["input_tokens"] = Math.Max(0, prompt - cached),
                ["cache_read_input_tokens"] = cached,
                ["output_tokens"] = output,
            };
        }

        static string ErrorMessage(int status, string body)
        {
            string message = body;
            try
            {
                var json = JToken.Parse(body);
                var error = json is JArray a ? a.FirstOrDefault()?["error"] : json["error"];
                message = error?.Type == JTokenType.String ? error.ToString() : error?["message"]?.ToString() ?? body;
            }
            catch (JsonException) { /* not JSON */ }
            if (message != null && message.Length > 600) message = message.Substring(0, 600) + "…";
            if (status == 401 || status == 403) return $"The service refused the key ({status}): {message}. Check it in Preferences › AI Agent › Models.";
            if (status == 404) return $"Not found (404): {message}. Check the model id and the API address.";
            if (status == 429) return "Rate limited (429): " + message;
            return $"Error {status}: {message}";
        }
    }
}
