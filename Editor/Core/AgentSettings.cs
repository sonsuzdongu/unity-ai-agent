using System;
using UnityEditor;

namespace Sonsuzdongu.AIAgent
{
    /// <summary>
    /// Per-user settings. Everything lives in EditorPrefs (the user's machine), never in the
    /// project, so API keys are not committed to version control or shipped in builds.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class AgentSettings
    {
        const string Prefix = "Sonsuzdongu.AIAgent.";

        public const string AnthropicProvider = "anthropic";
        public const string FalProvider = "fal";
        public const string ElevenLabsProvider = "elevenlabs";

        public static readonly string[] EffortLevels = { "low", "medium", "high", "xhigh", "max" };

        public static event Action Changed;

        /// <summary>The stored key, or the provider's environment variable when none is stored.</summary>
        public static string GetApiKey(string provider)
        {
            var stored = EditorPrefs.GetString(Prefix + "Key." + provider, "");
            if (!string.IsNullOrWhiteSpace(stored)) return stored.Trim();
            var envName = EnvironmentVariableFor(provider);
            if (envName == null) return "";
            return (Environment.GetEnvironmentVariable(envName) ?? "").Trim();
        }

        public static bool HasStoredKey(string provider) =>
            !string.IsNullOrWhiteSpace(EditorPrefs.GetString(Prefix + "Key." + provider, ""));

        public static void SetApiKey(string provider, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) EditorPrefs.DeleteKey(Prefix + "Key." + provider);
            else EditorPrefs.SetString(Prefix + "Key." + provider, value.Trim());
            Changed?.Invoke();
        }

        public static string EnvironmentVariableFor(string provider)
        {
            switch (provider)
            {
                case AnthropicProvider: return "ANTHROPIC_API_KEY";
                case FalProvider: return "FAL_KEY";
                case ElevenLabsProvider: return "ELEVENLABS_API_KEY";
                case "openai": return "OPENAI_API_KEY";
                case "openrouter": return "OPENROUTER_API_KEY";
                case "gemini": return "GEMINI_API_KEY";
                case "deepseek": return "DEEPSEEK_API_KEY";
                case "mistral": return "MISTRAL_API_KEY";
                case "xai": return "XAI_API_KEY";
                default: return null;
            }
        }

        public static string Model
        {
            get => EditorPrefs.GetString(Prefix + "Model", ModelCatalog.DefaultModel);
            set { EditorPrefs.SetString(Prefix + "Model", value); Changed?.Invoke(); }
        }

        public static string Effort
        {
            get => EditorPrefs.GetString(Prefix + "Effort", "high");
            set { EditorPrefs.SetString(Prefix + "Effort", value); Changed?.Invoke(); }
        }

        /// <summary>Lets users point the plugin at a gateway or proxy that speaks the same API.</summary>
        public static string AnthropicBaseUrl
        {
            get => EditorPrefs.GetString(Prefix + "BaseUrl", "https://api.anthropic.com");
            set { EditorPrefs.SetString(Prefix + "BaseUrl", string.IsNullOrWhiteSpace(value) ? "https://api.anthropic.com" : value.Trim()); Changed?.Invoke(); }
        }

        /// <summary>Ask before tools that delete things or run code (execute_csharp, write_file, ...).</summary>
        public static bool ConfirmRiskyTools
        {
            get => EditorPrefs.GetBool(Prefix + "ConfirmRisky", true);
            set { EditorPrefs.SetBool(Prefix + "ConfirmRisky", value); Changed?.Invoke(); }
        }

        /// <summary>Tools may change files only inside the project, and C# the agent runs or writes may not touch files or the network directly.</summary>
        public static bool Sandbox
        {
            get => EditorPrefs.GetBool(Prefix + "Sandbox", true);
            set { EditorPrefs.SetBool(Prefix + "Sandbox", value); Changed?.Invoke(); }
        }

        /// <summary>Lets the model search the Asset Store and Unity docs (Anthropic's web search, about $0.01 a search).</summary>
        public static bool WebSearch
        {
            get => EditorPrefs.GetBool(Prefix + "WebSearch", true);
            set { EditorPrefs.SetBool(Prefix + "WebSearch", value); Changed?.Invoke(); }
        }

        /// <summary>fal.ai queue host; change only for a proxy.</summary>
        /// <summary>What 1,000 ElevenLabs credits cost on the user's plan, for the dollar estimate (Creator: $22 for 100,000).</summary>
        public static float ElevenLabsUsdPer1kCredits
        {
            get => EditorPrefs.GetFloat(Prefix + "ElevenLabsUsdPer1kCredits", 0.22f);
            set { EditorPrefs.SetFloat(Prefix + "ElevenLabsUsdPer1kCredits", Math.Max(0f, value)); Changed?.Invoke(); }
        }

        /// <summary>fal's REST host for uploads; a custom queue URL (a test server) serves uploads too.</summary>
        public static string FalRestUrl => FalBaseUrl.Contains("queue.fal.run") ? "https://rest.fal.ai" : FalBaseUrl;

        public static string FalBaseUrl
        {
            get => EditorPrefs.GetString(Prefix + "FalBaseUrl", "https://queue.fal.run");
            set { EditorPrefs.SetString(Prefix + "FalBaseUrl", string.IsNullOrWhiteSpace(value) ? "https://queue.fal.run" : value.Trim().TrimEnd('/')); Changed?.Invoke(); }
        }

        /// <summary>ElevenLabs API host (api.elevenlabs.io, or a data-residency host such as api.eu.residency.elevenlabs.io).</summary>
        public static string ElevenLabsBaseUrl
        {
            get => EditorPrefs.GetString(Prefix + "ElevenLabsBaseUrl", "https://api.elevenlabs.io");
            set { EditorPrefs.SetString(Prefix + "ElevenLabsBaseUrl", string.IsNullOrWhiteSpace(value) ? "https://api.elevenlabs.io" : value.Trim().TrimEnd('/')); Changed?.Invoke(); }
        }

        public static int MaxOutputTokens
        {
            get => EditorPrefs.GetInt(Prefix + "MaxTokens", 64000);
            set { EditorPrefs.SetInt(Prefix + "MaxTokens", Math.Max(1024, value)); Changed?.Invoke(); }
        }
    }
}
