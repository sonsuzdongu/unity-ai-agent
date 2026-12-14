using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Providers.Mcp
{
    public sealed class McpException : Exception
    {
        public McpException(string message) : base(message) { }
    }

    /// <summary>One MCP server run as a child process, spoken to with JSON-RPC 2.0 over stdin/stdout (one message per line).</summary>
    public sealed class McpClient : IMcpConnection
    {
        public const string ProtocolVersion = "2025-06-18";

        readonly Process process;
        readonly ConcurrentDictionary<long, TaskCompletionSource<JObject>> pending = new ConcurrentDictionary<long, TaskCompletionSource<JObject>>();
        readonly StringBuilder errors = new StringBuilder();
        readonly object writeLock = new object();
        long nextId;
        bool disposed;

        public string ServerName { get; private set; }
        public string Instructions { get; private set; }
        public bool Alive => !disposed && process != null && !process.HasExited;
        public string RecentErrors { get { lock (errors) return errors.ToString(); } }

        McpClient(Process process) { this.process = process; }

        /// <summary>Starts the server and runs the MCP handshake.</summary>
        public static async Task<McpClient> Start(string command, IEnumerable<string> args, IDictionary<string, string> env, CancellationToken ct)
        {
            var info = new ProcessStartInfo
            {
                FileName = Resolve(command),
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                WorkingDirectory = Directory.GetCurrentDirectory(),
            };
            info.Arguments = string.Join(" ", args.Select(Quote));
            // Unity started from the Dock has a short PATH: add the usual tool folders so uvx, npx and python are found.
            info.Environment["PATH"] = string.Join(Path.PathSeparator.ToString(), ExtraPaths().Concat(new[] { info.Environment.TryGetValue("PATH", out var path) ? path : "" }));
            if (env != null) foreach (var pair in env) info.Environment[pair.Key] = pair.Value;

            Process process;
            try { process = Process.Start(info); }
            catch (Exception e) { throw new McpException($"Could not start '{command}': {e.Message}. Is it installed (for uvx: https://docs.astral.sh/uv)?"); }
            if (process == null) throw new McpException($"Could not start '{command}'.");
            var client = new McpClient(process);
            client.StartReading();
            try
            {
                var init = await client.Request("initialize", new JObject
                {
                    ["protocolVersion"] = ProtocolVersion,
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "Sonsuzdongu AI Agent for Unity", ["version"] = "0.1.1" },
                }, TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
                client.ServerName = init["serverInfo"]?.Value<string>("name");
                client.Instructions = init.Value<string>("instructions");
                client.Notify("notifications/initialized", new JObject());
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"', '\'' }) < 0) return arg;
            return "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        static IEnumerable<string> ExtraPaths()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new[] { Path.Combine(home, ".local", "bin"), Path.Combine(home, ".cargo", "bin"), "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin" };
        }

        static string Resolve(string command)
        {
            if (Path.IsPathRooted(command) || command.Contains("/")) return command;
            foreach (var dir in ExtraPaths().Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                var candidate = Path.Combine(dir, command);
                if (File.Exists(candidate)) return candidate;
                if (File.Exists(candidate + ".exe")) return candidate + ".exe";
                if (File.Exists(candidate + ".cmd")) return candidate + ".cmd";
            }
            return command;
        }

        void StartReading()
        {
            var reader = new Thread(() =>
            {
                try
                {
                    string line;
                    while ((line = process.StandardOutput.ReadLine()) != null) Handle(line);
                }
                catch (Exception) { /* the process ended */ }
                foreach (var waiting in pending.Values) waiting.TrySetException(new McpException("The MCP server stopped. " + Tail(RecentErrors)));
            }) { IsBackground = true, Name = "MCP reader" };
            reader.Start();
            var errorReader = new Thread(() =>
            {
                try
                {
                    string line;
                    while ((line = process.StandardError.ReadLine()) != null)
                        lock (errors)
                        {
                            errors.AppendLine(line);
                            if (errors.Length > 8000) errors.Remove(0, errors.Length - 8000);
                        }
                }
                catch (Exception) { }
            }) { IsBackground = true, Name = "MCP stderr" };
            errorReader.Start();
        }

        static string Tail(string text) => text.Length > 600 ? "…" + text.Substring(text.Length - 600) : text;

        void Handle(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            JObject message;
            try { message = JObject.Parse(line); }
            catch (JsonException) { return; } // a server that logs to stdout
            var id = message["id"];
            if (message["method"] != null)
            {
                // A request from the server (ping, roots…): answer pings, refuse the rest.
                if (id == null) return;
                if (message.Value<string>("method") == "ping") Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JObject() });
                else Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32601, ["message"] = "Not supported by this client" } });
                return;
            }
            if (id == null || id.Type != JTokenType.Integer) return;
            if (!pending.TryRemove(id.Value<long>(), out var tcs)) return;
            if (message["error"] is JObject error) tcs.TrySetException(new McpException(error.Value<string>("message") ?? error.ToString(Formatting.None)));
            else tcs.TrySetResult(message["result"] as JObject ?? new JObject());
        }

        void Send(JObject message)
        {
            if (!Alive) throw new McpException("The MCP server is not running. " + Tail(RecentErrors));
            var text = message.ToString(Formatting.None);
            lock (writeLock)
            {
                process.StandardInput.Write(text);
                process.StandardInput.Write('\n');
                process.StandardInput.Flush();
            }
        }

        void Notify(string method, JObject parameters) => Send(new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

        public async Task<JObject> Request(string method, JObject parameters, TimeSpan timeout, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref nextId);
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = tcs;
            Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JObject() });
            using (var timer = new CancellationTokenSource(timeout))
            using (var link = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, ct))
            using (link.Token.Register(() => tcs.TrySetCanceled()))
            {
                try { return await tcs.Task.ConfigureAwait(false); }
                catch (TaskCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    pending.TryRemove(id, out _);
                    try { Notify("notifications/cancelled", new JObject { ["requestId"] = id, ["reason"] = "timeout" }); } catch (Exception) { }
                    throw new McpException($"The MCP server did not answer '{method}' within {timeout.TotalSeconds:0} s.");
                }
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

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { if (!process.HasExited) { process.StandardInput.Close(); if (!process.WaitForExit(1500)) process.Kill(); } }
            catch (Exception) { }
            foreach (var waiting in pending.Values) waiting.TrySetCanceled();
            process.Dispose();
        }
    }
}
