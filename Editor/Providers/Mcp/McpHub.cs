using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;
using UnityEditor;

namespace Sonsuzdongu.AIAgent.Providers.Mcp
{
    /// <summary>An MCP server the user added in Preferences: kept per computer, like the API keys.</summary>
    public sealed class McpServerConfig
    {
        public string Name;
        public string Command;
        public List<string> Args = new List<string>();
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        public bool Enabled = true;
        /// <summary>A remote server (Streamable HTTP) instead of a command.</summary>
        public string Url;
        /// <summary>Remote servers that sign the user in with OAuth; an empty client id means Dynamic Client Registration.</summary>
        public bool OAuth;
        public string OAuthClientId;

        [JsonIgnore] public bool Remote => !string.IsNullOrWhiteSpace(Url);
        [JsonIgnore] public bool Usable => Remote || !string.IsNullOrWhiteSpace(Command);
        /// <summary>What identifies the connection: a change restarts it.</summary>
        [JsonIgnore] public string Identity => Remote ? Url.Trim() : CommandLine + "|" + EnvLine;

        public string CommandLine
        {
            get => string.Join(" ", new[] { Command }.Concat(Args).Select(a => a != null && a.Contains(" ") ? $"\"{a}\"" : a));
            set
            {
                var parts = Regex.Matches(value ?? "", "\"([^\"]*)\"|(\\S+)").Cast<Match>().Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToList();
                Command = parts.FirstOrDefault() ?? "";
                Args = parts.Skip(1).ToList();
            }
        }

        public string EnvLine
        {
            get => string.Join("; ", Env.Select(p => $"{p.Key}={p.Value}"));
            set => Env = (value ?? "").Split(';').Select(p => p.Trim()).Where(p => p.Contains("="))
                .ToDictionary(p => p.Substring(0, p.IndexOf('=')).Trim(), p => p.Substring(p.IndexOf('=') + 1).Trim());
        }

        /// <summary>The Blender MCP server (mcp-for-blender): Blender must run with its add-on's server started.</summary>
        public static McpServerConfig Blender() => new McpServerConfig
        {
            Name = "blender",
            Command = "uvx",
            Args = new List<string> { "mcp-for-blender" },
            Env = new Dictionary<string, string> { ["DISABLE_TELEMETRY"] = "1" },
        };

        /// <summary>Tripo Studio's own MCP server: 3D generation, editing, rigging and export on the user's Studio account and credits.</summary>
        public static McpServerConfig Tripo() => new McpServerConfig
        {
            Name = TripoName,
            Url = "https://msapi.tripo3d.ai/mcp",
            OAuth = true,
        };

        public const string TripoName = "tripo";
    }

    /// <summary>
    /// Runs the enabled MCP servers and offers their tools to the model as "server__tool". Servers start on the first request
    /// that needs them and stop before a domain reload (they start again on the next request).
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    [InitializeOnLoad]
    public static class McpHub
    {
        const string Pref = "Sonsuzdongu.AIAgent.McpServers";

        public sealed class Server
        {
            public McpServerConfig Config;
            public IMcpConnection Client;
            public List<McpToolProxy> Tools = new List<McpToolProxy>();
            public string Status = "not started";
            public DateTime LastFailure;
        }

        static readonly Dictionary<string, Server> Servers = new Dictionary<string, Server>();
        public static event Action Changed;

        static McpHub()
        {
            AssemblyReloadEvents.beforeAssemblyReload += StopAll;
            EditorApplication.quitting += StopAll;
            EditorApplication.delayCall += () => McpOAuth.Preload(Configs);
        }

        public static List<McpServerConfig> Configs
        {
            get
            {
                try { return JsonConvert.DeserializeObject<List<McpServerConfig>>(EditorPrefs.GetString(Pref, "[]")) ?? new List<McpServerConfig>(); }
                catch (JsonException) { return new List<McpServerConfig>(); }
            }
            set
            {
                EditorPrefs.SetString(Pref, JsonConvert.SerializeObject(value ?? new List<McpServerConfig>()));
                // Changed configs: stop what no longer matches; the next request starts the rest.
                foreach (var name in Servers.Keys.ToList())
                {
                    var config = value?.FirstOrDefault(c => c.Name == name);
                    if (config == null || !config.Enabled || config.Identity != Servers[name].Config.Identity) Stop(name);
                }
                Changed?.Invoke();
            }
        }

        public static bool HasEnabled => Configs.Any(c => c.Enabled && c.Usable);

        /// <summary>A remote OAuth server nobody signed in to yet: it waits for Sign in instead of failing every run.</summary>
        public static bool NeedsSignIn(McpServerConfig config) => config.Remote && config.OAuth && !McpOAuth.SignedIn(config);

        public static string StatusOf(string name) => Servers.TryGetValue(name, out var s) ? s.Status : "not started";

        public static IEnumerable<McpToolProxy> AllTools => Servers.Values.Where(s => s.Client != null && s.Client.Alive).SelectMany(s => s.Tools).OrderBy(t => t.Name, StringComparer.Ordinal);

        public static McpToolProxy Find(string name) => AllTools.FirstOrDefault(t => t.Name == name);

        /// <summary>The connected server that has the given tool (e.g. Blender's execute_blender_code), or null.</summary>
        public static Server WithTool(string toolName) => Servers.Values.FirstOrDefault(s => s.Client != null && s.Client.Alive && s.Tools.Any(t => t.RemoteName == toolName));

        /// <summary>Starts every enabled server that is not running (failed ones are retried after a minute).</summary>
        public static async Task EnsureStarted(CancellationToken ct)
        {
            var configs = Configs;
            McpOAuth.Preload(configs);
            foreach (var config in configs.Where(c => c.Enabled && c.Usable))
            {
                if (NeedsSignIn(config))
                {
                    SetStatus(config, "sign-in needed");
                    continue;
                }
                if (Servers.TryGetValue(config.Name, out var running) && running.Client != null && running.Client.Alive) continue;
                if (running != null && (DateTime.UtcNow - running.LastFailure).TotalSeconds < 60) continue;
                await Start(config, ct).ConfigureAwait(false);
            }
        }

        public static async Task<Server> Start(McpServerConfig config, CancellationToken ct)
        {
            Stop(config.Name);
            var server = new Server { Config = config, Status = "starting…" };
            lock (Servers) Servers[config.Name] = server;
            Changed?.Invoke();
            try
            {
                server.Client = config.Remote
                    ? (IMcpConnection)await McpHttpClient.Start(config, ct).ConfigureAwait(false)
                    : await McpClient.Start(config.Command, config.Args, config.Env, ct).ConfigureAwait(false);
                var tools = await server.Client.ListTools(ct).ConfigureAwait(false);
                server.Tools = tools.Select(t => new McpToolProxy(config.Name, t)).ToList();
                server.Status = $"connected ({server.Client.ServerName ?? "server"}, {server.Tools.Count} tools)";
            }
            catch (McpSignInRequiredException)
            {
                server.Client?.Dispose();
                server.Client = null;
                server.Status = "sign-in needed";
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                server.Client?.Dispose();
                server.Client = null;
                server.LastFailure = DateTime.UtcNow;
                server.Status = "failed: " + e.Message;
            }
            Changed?.Invoke();
            return server;
        }

        static void SetStatus(McpServerConfig config, string status)
        {
            lock (Servers)
            {
                if (Servers.TryGetValue(config.Name, out var known) && known.Status == status) return;
                if (known?.Client != null) return;
                Servers[config.Name] = new Server { Config = config, Status = status };
            }
            Changed?.Invoke();
        }

        /// <summary>Signs in to a remote server in the browser, then connects (main thread: it opens the browser).</summary>
        public static async Task<string> SignIn(McpServerConfig config, CancellationToken ct)
        {
            SetStatusNow(config, "waiting for the browser sign-in…");
            try
            {
                var result = await McpOAuth.SignIn(config, ct);
                SetStatusNow(config, result);
                var server = await Start(config, ct);
                return server.Status;
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                SetStatusNow(config, "sign-in failed: " + e.Message);
                return "sign-in failed: " + e.Message;
            }
        }

        public static async Task SignOut(McpServerConfig config)
        {
            Stop(config.Name);
            await McpOAuth.SignOut(config);
            SetStatusNow(config, "signed out");
        }

        static void SetStatusNow(McpServerConfig config, string status)
        {
            lock (Servers)
            {
                if (Servers.TryGetValue(config.Name, out var known) && known.Client != null) known.Status = status;
                else Servers[config.Name] = new Server { Config = config, Status = status };
            }
            Changed?.Invoke();
        }

        public static void Stop(string name)
        {
            Server server;
            lock (Servers)
            {
                if (!Servers.TryGetValue(name, out server)) return;
                Servers.Remove(name);
            }
            server.Client?.Dispose();
        }

        public static void StopAll()
        {
            foreach (var name in Servers.Keys.ToList()) Stop(name);
        }

        /// <summary>Calls a tool on a named server and turns its content into a ToolResult (text and images).</summary>
        public static async Task<ToolResult> Call(string serverName, string toolName, JObject arguments, TimeSpan timeout, CancellationToken ct)
        {
            var result = await CallRaw(serverName, toolName, arguments, timeout, ct).ConfigureAwait(false);
            if (result.error != null) return ToolResult.Error(result.error);
            return ToResult(result.result);
        }

        /// <summary>A tool call that returns the server's raw result (content, structuredContent, isError), for tools that chain calls.</summary>
        public static async Task<(JObject result, string error)> CallRaw(string serverName, string toolName, JObject arguments, TimeSpan timeout, CancellationToken ct)
        {
            if (!Servers.TryGetValue(serverName, out var server) || server.Client == null || !server.Client.Alive)
            {
                var config = Configs.FirstOrDefault(c => c.Name == serverName);
                if (config == null) return (null, $"No MCP server '{serverName}' (Preferences › AI Agent › MCP servers).");
                if (AgentRunner.IsMainThread) McpOAuth.Preload(new[] { config });
                if (NeedsSignIn(config)) return (null, $"'{serverName}' needs you to sign in: Preferences › AI Agent › MCP servers › Sign in.");
                server = await Start(config, ct).ConfigureAwait(false);
                if (server.Client == null) return (null, $"MCP server '{serverName}' {server.Status}");
            }
            try { return (await server.Client.CallTool(toolName, arguments, timeout, ct).ConfigureAwait(false), null); }
            catch (McpException e) { return (null, $"{serverName}: {e.Message}"); }
            catch (McpSignInRequiredException e)
            {
                server.Status = "sign-in needed";
                Changed?.Invoke();
                return (null, e.Message);
            }
        }

        /// <summary>An MCP tool result as a ToolResult (text and up to four images).</summary>
        public static ToolResult ToResult(JObject result)
        {
            var text = new StringBuilder();
            var output = new ToolResult();
            foreach (var item in (result["content"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                switch (item.Value<string>("type"))
                {
                    case "text": text.AppendLine(item.Value<string>("text")); break;
                    case "image":
                        var data = item.Value<string>("data");
                        if (ImageData.Sniff(data) != null && output.Images.Count < 4) output.Images.Add((ImageData.Sniff(data), data));
                        break;
                    case "resource":
                        text.AppendLine(item["resource"]?.Value<string>("text") ?? item["resource"]?.Value<string>("uri"));
                        break;
                    default: text.AppendLine(item.ToString(Formatting.None)); break;
                }
            }
            if (result["structuredContent"] != null && text.Length == 0) text.Append(result["structuredContent"].ToString(Formatting.None));
            var body = text.ToString().TrimEnd();
            if (body.Length > 60_000) body = body.Substring(0, 60_000) + "\n… (cut: the result was longer)";
            output.Text = body.Length > 0 ? body : "(no text)";
            output.IsError = result.Value<bool?>("isError") == true;
            return output;
        }
    }

    /// <summary>An MCP server's tool, seen by the model as "server__tool". It runs outside the project's sandbox, so it asks first.</summary>
    public sealed class McpToolProxy : AgentTool
    {
        public readonly string ServerName;
        public readonly string RemoteName;
        readonly string description;
        readonly JObject schema;
        readonly bool readOnly;

        public McpToolProxy(string server, JObject tool)
        {
            ServerName = server;
            RemoteName = tool.Value<string>("name") ?? "tool";
            var name = Regex.Replace($"{server}__{RemoteName}", "[^a-zA-Z0-9_-]", "_");
            ProxyName = name.Length > 64 ? name.Substring(0, 64) : name;
            description = $"[MCP server '{server}', runs outside the Unity project] " + (tool.Value<string>("description") ?? "").Trim();
            if (description.Length > 4000) description = description.Substring(0, 4000);
            schema = tool["inputSchema"] as JObject ?? new JObject { ["type"] = "object", ["properties"] = new JObject() };
            if (schema["type"] == null) schema["type"] = "object";
            readOnly = tool["annotations"]?.Value<bool?>("readOnlyHint") == true;
        }

        readonly string ProxyName;
        public override string Name => ProxyName;
        public override string Description => description;
        public override JObject InputSchema => schema;
        public override ToolRisk Risk => readOnly ? ToolRisk.ReadOnly : ToolRisk.Dangerous;
        public override string ApproveLabel => "Run";
        public override string Summarize(JObject input)
        {
            var code = input.Value<string>("code");
            if (code != null) return $"{ServerName}: {RemoteName} · {code.Split('\n').Length} lines of code";
            return $"{ServerName}: {RemoteName} " + Short(input.ToString(Formatting.None), 80);
        }

        public override Task<ToolResult> Run(JObject input, ToolContext context) =>
            McpHub.Call(ServerName, RemoteName, input, TimeSpan.FromMinutes(5), context.Cancellation);
    }
}
