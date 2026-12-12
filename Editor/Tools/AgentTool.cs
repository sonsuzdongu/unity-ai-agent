using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Sonsuzdongu.AIAgent.Tools
{
    public enum ToolRisk
    {
        /// <summary>Reads the project; never asks.</summary>
        ReadOnly,
        /// <summary>Changes the project through Undo; never asks.</summary>
        Modifies,
        /// <summary>Deletes things or runs code; asks first when "Confirm risky tools" is on.</summary>
        Dangerous,
    }

    /// <summary>What a tool needs the runner to do after every tool of the turn has run.</summary>
    public static class DeferKind
    {
        public const string Compile = "compile";
        public const string EnterPlayMode = "enter_play";
        public const string ExitPlayMode = "exit_play";
    }

    public sealed class ToolContext
    {
        /// <summary>Set by a tool that needs a domain reload or play-mode change before its result is final.</summary>
        public string DeferKind { get; private set; }
        public readonly List<string> PathsToImport = new List<string>();

        /// <summary>Cancelled when the user presses Stop.</summary>
        public System.Threading.CancellationToken Cancellation;

        /// <summary>Shows a progress line under the chat (thread-safe), e.g. "Generating 3D model… 40 s".</summary>
        public Action<string> Progress = _ => { };
        public void Report(string text) => Progress?.Invoke(text);

        /// <summary>Asks the runner to wait (compile, enter or exit play mode) once all tools ran. False if another kind is already pending.</summary>
        public bool Defer(string kind)
        {
            if (DeferKind != null && DeferKind != kind) return false;
            DeferKind = kind;
            return true;
        }
    }

    public sealed class ToolResult
    {
        public string Text;
        public bool IsError;
        public readonly List<(string mediaType, string base64)> Images = new List<(string, string)>();
        public bool Deferred;
        /// <summary>Money this call spent outside the model (shown in the request's cost line).</summary>
        public double CostUsd;
        /// <summary>ElevenLabs credits this call used (its dollar estimate is in CostUsd).</summary>
        public int ElevenLabsCredits;
        /// <summary>Tripo Studio credits from the user's plan (reference rates; no dollars).</summary>
        public int TripoCredits;

        public static ToolResult Ok(string text) => new ToolResult { Text = text };
        public static ToolResult Error(string text) => new ToolResult { Text = text, IsError = true };

        public const int MaxTextLength = 30000;

        public JObject ToBlock(string toolUseId)
        {
            var text = string.IsNullOrEmpty(Text) ? (IsError ? "Error." : "Done.") : Text;
            if (text.Length > MaxTextLength)
                text = text.Substring(0, MaxTextLength) + $"\n… [cut: {text.Length - MaxTextLength} more characters]";

            var block = new JObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = toolUseId,
            };
            if (Images.Count == 0)
            {
                block["content"] = text;
            }
            else
            {
                var content = new JArray { new JObject { ["type"] = "text", ["text"] = text } };
                foreach (var (_, data) in Images)
                {
                    // The bytes decide the type: servers often label a WebP preview as PNG.
                    var real = ImageData.Sniff(data);
                    if (real == null) continue;
                    content.Add(new JObject
                    {
                        ["type"] = "image",
                        ["source"] = new JObject { ["type"] = "base64", ["media_type"] = real, ["data"] = data },
                    });
                }
                block["content"] = content;
            }
            if (IsError) block["is_error"] = true;
            return block;
        }
    }

    /// <summary>
    /// A tool Claude can call. Every non-abstract subclass with a parameterless constructor in any
    /// loaded assembly is found automatically, so other packages (fal.ai, ElevenLabs, ...) can add tools.
    /// Run is called on the main thread.
    /// </summary>
    public abstract class AgentTool
    {
        public abstract string Name { get; }
        public abstract string Description { get; }
        public abstract JObject InputSchema { get; }
        public virtual ToolRisk Risk => ToolRisk.Modifies;

        /// <summary>Whether this call asks the user first (when "Confirm risky tools" is on).</summary>
        public virtual bool IsRisky(JObject input) => Risk == ToolRisk.Dangerous;

        /// <summary>Text of the approve button, e.g. "Install" or "Run".</summary>
        public virtual string ApproveLabel => "Allow";
        public virtual string ApproveLabelFor(JObject input) => ApproveLabel;

        /// <summary>Calls that always ask, whatever the settings say (spending money, installing packages).</summary>
        public virtual bool AlwaysAsk(JObject input) => false;

        public abstract Task<ToolResult> Run(JObject input, ToolContext context);

        /// <summary>One line shown in the chat window for a call.</summary>
        public virtual string Summarize(JObject input)
        {
            var parts = input.Properties()
                .Where(p => p.Value.Type == JTokenType.String || p.Value.Type == JTokenType.Integer
                            || p.Value.Type == JTokenType.Float || p.Value.Type == JTokenType.Boolean)
                .Take(3)
                .Select(p => $"{p.Name}: {Short(p.Value.ToString(), 40)}");
            return string.Join(", ", parts);
        }

        protected static string Short(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\n", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        // ── Schema helpers ──────────────────────────────────────────────────────────────

        protected static JObject Schema(params (string name, JObject schema, bool required)[] properties)
        {
            var props = new JObject();
            var required = new JArray();
            foreach (var (name, schema, isRequired) in properties)
            {
                props[name] = schema;
                if (isRequired) required.Add(name);
            }
            var result = new JObject { ["type"] = "object", ["properties"] = props };
            if (required.Count > 0) result["required"] = required;
            return result;
        }

        protected static JObject Str(string description) => new JObject { ["type"] = "string", ["description"] = description };
        protected static JObject Num(string description) => new JObject { ["type"] = "number", ["description"] = description };
        protected static JObject Int(string description) => new JObject { ["type"] = "integer", ["description"] = description };
        protected static JObject Bool(string description) => new JObject { ["type"] = "boolean", ["description"] = description };
        protected static JObject Obj(string description) => new JObject { ["type"] = "object", ["description"] = description };

        protected static JObject OneOf(string description, params string[] values) =>
            new JObject { ["type"] = "string", ["enum"] = new JArray(values), ["description"] = description };

        protected static JObject Arr(JObject items, string description) =>
            new JObject { ["type"] = "array", ["items"] = items, ["description"] = description };

        protected static JObject Vec3(string description) =>
            new JObject
            {
                ["type"] = "array",
                ["items"] = new JObject { ["type"] = "number" },
                ["minItems"] = 3,
                ["maxItems"] = 3,
                ["description"] = description,
            };
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ToolRegistry
    {
        static List<AgentTool> tools;

        public static IReadOnlyList<AgentTool> All
        {
            get
            {
                if (tools != null) return tools;
                tools = new List<AgentTool>();
                foreach (var type in TypeCache.GetTypesDerivedFrom<AgentTool>())
                {
                    if (type.IsAbstract || type.GetConstructor(Type.EmptyTypes) == null) continue;
                    try { tools.Add((AgentTool)Activator.CreateInstance(type)); }
                    catch (Exception e) { UnityEngine.Debug.LogWarning($"[AI Agent] Tool {type.Name} could not be created: {e.Message}"); }
                }
                // A stable order keeps the prompt cache warm.
                tools.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return tools;
            }
        }

        public static AgentTool Get(string name) => All.FirstOrDefault(t => t.Name == name) ?? (AgentTool)Providers.Mcp.McpHub.Find(name);

        public static JArray ApiDefinitions(bool webSearch = false)
        {
            var list = new JArray();
            if (webSearch)
                // Anthropic's server-side search, kept to the Asset Store and Unity's docs (about $0.01 a search).
                list.Add(new JObject
                {
                    ["type"] = "web_search_20260318",
                    ["name"] = "web_search",
                    ["max_uses"] = 5,
                    ["allowed_domains"] = new JArray("assetstore.unity.com", "docs.unity3d.com"),
                });
            foreach (var tool in All)
                list.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = tool.InputSchema,
                    // Large inputs (scripts, code) start streaming at once; inputs are validated here instead.
                    ["eager_input_streaming"] = true,
                });
            // Tools of the connected MCP servers (Blender…), after the built-in ones so the cached prefix stays the same.
            foreach (var tool in Providers.Mcp.McpHub.AllTools)
                list.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = tool.InputSchema,
                    ["eager_input_streaming"] = true,
                });
            return list;
        }
    }

    /// <summary>Checks a tool input against its schema (top level and array items), since eager input streaming skips server-side validation.</summary>
    public static class SchemaCheck
    {
        public static bool Validate(JObject schema, JObject input, out string problem)
        {
            problem = null;
            if (schema == null) return true;
            if (schema["required"] is JArray required)
                foreach (var name in required.Values<string>())
                    if (input[name] == null || input[name].Type == JTokenType.Null)
                    {
                        problem = $"missing required field '{name}'";
                        return false;
                    }

            if (!(schema["properties"] is JObject props)) return true;
            foreach (var p in input.Properties())
            {
                if (!(props[p.Name] is JObject propSchema)) continue; // unknown fields are ignored
                if (p.Value.Type == JTokenType.Null) continue;
                if (!Matches(propSchema, p.Value, out var why))
                {
                    problem = $"field '{p.Name}' {why}";
                    return false;
                }
            }
            return true;
        }

        static bool Matches(JObject schema, JToken value, out string why)
        {
            why = null;
            var type = schema.Value<string>("type");
            switch (type)
            {
                case "string":
                    if (value.Type != JTokenType.String) { why = "must be a string"; return false; }
                    if (schema["enum"] is JArray allowed && !allowed.Values<string>().Contains(value.Value<string>()))
                    {
                        why = "must be one of: " + string.Join(", ", allowed.Values<string>());
                        return false;
                    }
                    return true;
                case "number":
                    if (value.Type != JTokenType.Float && value.Type != JTokenType.Integer) { why = "must be a number"; return false; }
                    return true;
                case "integer":
                    if (value.Type != JTokenType.Integer) { why = "must be an integer"; return false; }
                    return true;
                case "boolean":
                    if (value.Type != JTokenType.Boolean) { why = "must be true or false"; return false; }
                    return true;
                case "object":
                    if (value.Type != JTokenType.Object) { why = "must be an object"; return false; }
                    return true;
                case "array":
                    if (value.Type != JTokenType.Array) { why = "must be an array"; return false; }
                    var array = (JArray)value;
                    if (schema["minItems"] != null && array.Count < schema.Value<int>("minItems")) { why = $"needs at least {schema.Value<int>("minItems")} items"; return false; }
                    if (schema["maxItems"] != null && array.Count > schema.Value<int>("maxItems")) { why = $"takes at most {schema.Value<int>("maxItems")} items"; return false; }
                    if (schema["items"] is JObject itemSchema)
                        foreach (var item in array)
                            if (!Matches(itemSchema, item, out var itemWhy)) { why = "has an item that " + itemWhy; return false; }
                    return true;
                default:
                    return true;
            }
        }
    }
}
