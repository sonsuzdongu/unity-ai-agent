using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Providers.Mcp
{
    /// <summary>A connection to an MCP server, local (stdio) or remote (Streamable HTTP).</summary>
    public interface IMcpConnection : IDisposable
    {
        string ServerName { get; }
        /// <summary>What the server tells clients about using it (from initialize); may be null.</summary>
        string Instructions { get; }
        bool Alive { get; }
        Task<JObject> Request(string method, JObject parameters, TimeSpan timeout, CancellationToken ct);
        Task<List<JObject>> ListTools(CancellationToken ct);
        Task<JObject> CallTool(string name, JObject arguments, TimeSpan timeout, CancellationToken ct);
    }

    /// <summary>The server wants a signed-in user: Preferences › AI Agent › MCP servers › Sign in.</summary>
    public sealed class McpSignInRequiredException : Exception
    {
        public McpSignInRequiredException(string message) : base(message) { }
    }

    /// <summary>
    /// A remote MCP server over Streamable HTTP (MCP 2025-06-18): every JSON-RPC message is a POST to one URL; answers
    /// come back as JSON or as a short server-sent event stream. OAuth tokens come from <see cref="McpOAuth"/>.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public sealed class McpHttpClient : IMcpConnection
    {
        static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        readonly McpServerConfig config;
        string sessionId;
        string protocolVersion;
        long nextId;
        bool disposed;

        public string ServerName { get; private set; }
        public string Instructions { get; private set; }
        public bool Alive => !disposed;

        McpHttpClient(McpServerConfig config) { this.config = config; }

        public static async Task<McpHttpClient> Start(McpServerConfig config, CancellationToken ct)
        {
            var client = new McpHttpClient(config);
            await client.Initialize(ct).ConfigureAwait(false);
            return client;
        }

        async Task Initialize(CancellationToken ct)
        {
            sessionId = null;
            protocolVersion = null;
            var init = await Request("initialize", new JObject
            {
                ["protocolVersion"] = McpClient.ProtocolVersion,
                ["capabilities"] = new JObject(),
                ["clientInfo"] = new JObject { ["name"] = "Sonsuzdongu AI Agent for Unity", ["version"] = "0.1.1" },
            }, TimeSpan.FromSeconds(60), ct, retrySession: false).ConfigureAwait(false);
            protocolVersion = init.Value<string>("protocolVersion") ?? McpClient.ProtocolVersion;
            ServerName = init["serverInfo"]?.Value<string>("name");
            Instructions = init.Value<string>("instructions");
            await Post(new JObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, null, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }

        public Task<JObject> Request(string method, JObject parameters, TimeSpan timeout, CancellationToken ct) =>
            Request(method, parameters, timeout, ct, retrySession: true);

        async Task<JObject> Request(string method, JObject parameters, TimeSpan timeout, CancellationToken ct, bool retrySession)
        {
            var id = Interlocked.Increment(ref nextId);
            var message = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JObject() };
            try { return await Post(message, id, timeout, ct).ConfigureAwait(false); }
            catch (SessionExpiredException) when (retrySession)
            {
                // The server forgot the session (restart, idle timeout): start a new one and send again.
                await Initialize(ct).ConfigureAwait(false);
                return await Post(message, id, timeout, ct).ConfigureAwait(false);
            }
        }

        public async Task<List<JObject>> ListTools(CancellationToken ct)
        {
            var tools = new List<JObject>();
            string cursor = null;
            do
            {
                var p = new JObject();
                if (cursor != null) p["cursor"] = cursor;
                var result = await Request("tools/list", p, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                tools.AddRange((result["tools"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>());
                cursor = result.Value<string>("nextCursor");
            } while (!string.IsNullOrEmpty(cursor) && tools.Count < 500);
            return tools;
        }

        public Task<JObject> CallTool(string name, JObject arguments, TimeSpan timeout, CancellationToken ct) =>
            Request("tools/call", new JObject { ["name"] = name, ["arguments"] = arguments ?? new JObject() }, timeout, ct);

        sealed class SessionExpiredException : Exception { }

        /// <summary>Sends one message; for a request, returns its result (or throws its error).</summary>
        async Task<JObject> Post(JObject message, long? id, TimeSpan timeout, CancellationToken ct)
        {
            using (var timer = new CancellationTokenSource(timeout))
            using (var link = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, ct))
            {
                try
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        var token = await McpOAuth.AccessToken(config, link.Token).ConfigureAwait(false);
                        using (var request = new HttpRequestMessage(HttpMethod.Post, config.Url))
                        {
                            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                            if (token != null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                            if (sessionId != null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
                            if (protocolVersion != null) request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);
                            request.Content = new StringContent(message.ToString(Formatting.None), Encoding.UTF8, "application/json");
                            using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, link.Token).ConfigureAwait(false))
                            {
                                if (response.StatusCode == HttpStatusCode.Unauthorized)
                                {
                                    // An expired token is refreshed once; otherwise the user has to sign in (never mid-run in a browser).
                                    if (attempt == 0 && token != null && await McpOAuth.Refresh(config, link.Token).ConfigureAwait(false)) continue;
                                    throw new McpSignInRequiredException($"'{config.Name}' needs you to sign in: Preferences › AI Agent › MCP servers › Sign in.");
                                }
                                if (response.StatusCode == HttpStatusCode.NotFound && sessionId != null) throw new SessionExpiredException();
                                if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) sessionId = ids.FirstOrDefault() ?? sessionId;
                                if (id == null) return null; // a notification: 202 Accepted
                                if (!response.IsSuccessStatusCode)
                                {
                                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    throw new McpException($"HTTP {(int)response.StatusCode}: {Short(text)}");
                                }
                                var type = response.Content.Headers.ContentType?.MediaType ?? "";
                                var answer = type.Contains("event-stream")
                                    ? await ReadEvents(response, id.Value, link.Token).ConfigureAwait(false)
                                    : FindAnswer(JToken.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false)), id.Value);
                                if (answer == null) throw new McpException("The server's answer had no result for the request.");
                                if (answer["error"] is JObject error) throw new McpException(error.Value<string>("message") ?? error.ToString(Formatting.None));
                                return answer["result"] as JObject ?? new JObject();
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    throw new McpException($"'{config.Name}' did not answer '{message.Value<string>("method")}' within {timeout.TotalSeconds:0} s.");
                }
            }
        }

        static JObject FindAnswer(JToken token, long id)
        {
            foreach (var item in token is JArray array ? array.OfType<JObject>() : new[] { token as JObject })
                if (item != null && item["id"] != null && item["id"].ToString() == id.ToString() && (item["result"] != null || item["error"] != null))
                    return item;
            return null;
        }

        /// <summary>Reads server-sent events until the answer to this request arrives (notifications on the way are skipped).</summary>
        static async Task<JObject> ReadEvents(HttpResponseMessage response, long id, CancellationToken ct)
        {
            var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using (ct.Register(() => { try { response.Dispose(); } catch { /* gone */ } }))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var data = new StringBuilder();
                while (true)
                {
                    string line;
                    try { line = await reader.ReadLineAsync().ConfigureAwait(false); }
                    catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                    if (line == null) return null;
                    if (line.StartsWith("data:", StringComparison.Ordinal)) { data.Append(line.Substring(5).TrimStart()); continue; }
                    if (line.Length > 0 || data.Length == 0) continue;
                    JToken parsed = null;
                    try { parsed = JToken.Parse(data.ToString()); } catch (JsonException) { }
                    data.Clear();
                    var answer = parsed == null ? null : FindAnswer(parsed, id);
                    if (answer != null) return answer;
                }
            }
        }

        static string Short(string text) => string.IsNullOrEmpty(text) ? "(empty)" : text.Length > 400 ? text.Substring(0, 400) + "…" : text;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            var id = sessionId;
            if (id == null) return;
            // Tell the server the session is over (best effort, not awaited).
            Task.Run(async () =>
            {
                try
                {
                    var token = await McpOAuth.AccessToken(config, CancellationToken.None).ConfigureAwait(false);
                    using (var request = new HttpRequestMessage(HttpMethod.Delete, config.Url))
                    {
                        request.Headers.TryAddWithoutValidation("Mcp-Session-Id", id);
                        if (token != null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                            (await Http.SendAsync(request, cts.Token).ConfigureAwait(false)).Dispose();
                    }
                }
                catch (Exception) { /* the session times out on its own */ }
            });
        }
    }
}
