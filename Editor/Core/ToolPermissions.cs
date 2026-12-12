using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;

namespace Sonsuzdongu.AIAgent
{
    public enum ToolPermission
    {
        /// <summary>The tool's own default: risky, paid and installing tools ask, the rest run.</summary>
        Default,
        Ask,
        AlwaysAllow,
    }

    /// <summary>
    /// Per-project tool permissions ("Ask" / "Always allow"). Kept in UserSettings/AIAgentPermissions.json: per
    /// project, but personal, so a project someone shares cannot hand whoever opens it permission to run code
    /// without asking.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ToolPermissions
    {
        const string FilePath = "UserSettings/AIAgentPermissions.json";
        static Dictionary<string, ToolPermission> cache;

        public static event Action Changed;

        static Dictionary<string, ToolPermission> All
        {
            get
            {
                if (cache != null) return cache;
                cache = new Dictionary<string, ToolPermission>();
                try
                {
                    if (File.Exists(FilePath))
                        foreach (var p in JObject.Parse(File.ReadAllText(FilePath)).Properties())
                            if (Enum.TryParse(p.Value.ToString(), out ToolPermission value)) cache[p.Name] = value;
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning("[AI Agent] Could not read " + FilePath + ": " + e.Message);
                }
                return cache;
            }
        }

        public static ToolPermission Get(string tool) => All.TryGetValue(tool, out var value) ? value : ToolPermission.Default;

        public static void Set(string tool, ToolPermission value)
        {
            if (value == ToolPermission.Default) All.Remove(tool);
            else All[tool] = value;
            var json = new JObject();
            foreach (var pair in All) json[pair.Key] = pair.Value.ToString();
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, json.ToString(Formatting.Indented));
            Changed?.Invoke();
        }

        public static void ResetAll()
        {
            All.Clear();
            if (File.Exists(FilePath)) File.Delete(FilePath);
            Changed?.Invoke();
        }

        /// <summary>Whether the tool asks by default (before any project setting).</summary>
        public static bool AsksByDefault(AgentTool tool, JObject input) =>
            tool.AlwaysAsk(input) || AgentSettings.ConfirmRiskyTools && tool.IsRisky(input);

        public static bool ShouldAsk(AgentTool tool, JObject input)
        {
            switch (Get(tool.Name))
            {
                case ToolPermission.AlwaysAllow: return false;
                case ToolPermission.Ask: return true;
                default: return AsksByDefault(tool, input);
            }
        }
    }
}
