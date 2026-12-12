using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent
{
    public sealed class ModelInfo
    {
        public readonly string Id;
        public readonly string Label;
        // US dollars per million tokens, for the cost estimate shown in the window.
        public readonly double InputPerMillion;
        public readonly double OutputPerMillion;
        public readonly double CacheReadPerMillion;
        public readonly double CacheWritePerMillion;
        /// <summary>Server-side refusal fallback (fallbacks: "default") is offered for this model.</summary>
        public readonly bool ServerFallback;

        public ModelInfo(string id, string label, double input, double output, double cacheRead, double cacheWrite, bool serverFallback)
        {
            Id = id; Label = label;
            InputPerMillion = input; OutputPerMillion = output;
            CacheReadPerMillion = cacheRead; CacheWritePerMillion = cacheWrite;
            ServerFallback = serverFallback;
        }

        public double Cost(JObject usage)
        {
            if (usage == null) return 0;
            double Tokens(string name) => usage.Value<double?>(name) ?? 0;
            return (Tokens("input_tokens") * InputPerMillion
                    + Tokens("output_tokens") * OutputPerMillion
                    + Tokens("cache_read_input_tokens") * CacheReadPerMillion
                    + Tokens("cache_creation_input_tokens") * CacheWritePerMillion) / 1_000_000.0
                   + (usage["server_tool_use"]?.Value<double?>("web_search_requests") ?? 0) * 0.01;
        }
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ModelCatalog
    {
        public const string DefaultModel = "claude-opus-5-5";

        public static readonly ModelInfo[] Models =
        {
            new ModelInfo("claude-opus-5-5", "Claude Opus 5.5", 4, 20, 0.20, 5, true),
            new ModelInfo("claude-sonnet-5-5", "Claude Sonnet 5.5", 2, 10, 0.10, 2.5, true),
            new ModelInfo("claude-haiku-5-5", "Claude Haiku 5.5", 0.10, 0.50, 0.01, 0.125, false),
            new ModelInfo("claude-fable-5-2", "Claude Fable 5.2", 8, 40, 0.20, 10, true),
        };

        public static ModelInfo Find(string id)
        {
            var known = Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            return known ?? new ModelInfo(id, id, 0, 0, 0, 0, false);
        }
    }
}
