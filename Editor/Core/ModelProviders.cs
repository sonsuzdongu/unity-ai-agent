using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Sonsuzdongu.AIAgent
{
    public enum ProviderKind { Anthropic, OpenAI }

    /// <summary>A model the user put in a provider's pool: the chat's model box lists exactly these.</summary>
    public sealed class PoolModel
    {
        public string Id;
        public string Label;
        /// <summary>US dollars per million tokens, for the cost line; 0 when unknown.</summary>
        public double InputPerMillion;
        public double OutputPerMillion;
        /// <summary>How hard it thinks: Claude's effort, or reasoning_effort for other services; empty = the default.</summary>
        public string Effort;

        [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(Label) ? Id : Label;
        /// <summary>What the chat stores: the model id, with "@effort" when the entry has one (the same model can be in the list twice).</summary>
        [JsonIgnore] public string Key => string.IsNullOrEmpty(Effort) ? Id : Id + "@" + Effort;
        /// <summary>As the chat's menu shows it, e.g. "Claude Opus 5.5 - Medium" (a name that already ends so is kept).</summary>
        [JsonIgnore] public string Title =>
            string.IsNullOrEmpty(Effort) || Display.EndsWith(" - " + EffortName(Effort), StringComparison.OrdinalIgnoreCase) ? Display : Display + " - " + EffortName(Effort);

        /// <summary>The name without its effort suffix, e.g. "Claude Opus 5.5".</summary>
        [JsonIgnore] public string BaseName =>
            !string.IsNullOrEmpty(Effort) && Display.EndsWith(" - " + EffortName(Effort), StringComparison.OrdinalIgnoreCase)
                ? Display.Substring(0, Display.Length - EffortName(Effort).Length - 3) : Display;

        public static string EffortName(string effort)
        {
            switch (effort)
            {
                case null: case "": return "";
                case "xhigh": return "Extra High";
                default: return char.ToUpperInvariant(effort[0]) + effort.Substring(1);
            }
        }

        /// <summary>Sets the effort and, when the name carries the old one (or none), the name with it.</summary>
        public void SetEffort(string effort)
        {
            var name = BaseName;
            bool autoName = string.IsNullOrWhiteSpace(Label) || Label == Display && (string.IsNullOrEmpty(Effort) || Display.EndsWith(" - " + EffortName(Effort), StringComparison.OrdinalIgnoreCase));
            Effort = string.IsNullOrEmpty(effort) ? null : effort;
            if (autoName && !string.IsNullOrWhiteSpace(Label)) Label = string.IsNullOrEmpty(Effort) ? name : name + " - " + EffortName(Effort);
        }

        public static readonly string[] OtherEfforts = { "minimal", "low", "medium", "high" };

        /// <summary>A stored key back to id and effort ("@cf/…" Cloudflare ids start with @ and have no effort).</summary>
        public static PoolModel FromKey(string key)
        {
            var at = key?.LastIndexOf('@') ?? -1;
            if (at > 0)
            {
                var effort = key.Substring(at + 1);
                if (AgentSettings.EffortLevels.Contains(effort) || OtherEfforts.Contains(effort))
                    return new PoolModel { Id = key.Substring(0, at), Effort = effort };
            }
            return new PoolModel { Id = key };
        }
    }

    /// <summary>A model service with its own key: Anthropic, or anything that speaks the OpenAI Chat Completions API.</summary>
    public sealed class ProviderConfig
    {
        public string Id;
        public string Name;
        public ProviderKind Kind;
        /// <summary>For OpenAI-compatible services, the API root that has /chat/completions and /models (ends in /v1 or similar).</summary>
        public string BaseUrl;
        /// <summary>Local servers (Ollama, LM Studio) need no key; nor does a Cloudflare gateway that holds the provider key.</summary>
        public bool NeedsKey = true;
        /// <summary>Cloudflare services: "workers" (Workers AI and other models through api.cloudflare.com) or "gateway"
        /// (another provider's own API through gateway.ai.cloudflare.com); the address is built from the ids.</summary>
        public string Cloudflare;
        public string AccountId;
        public string GatewayId;
        /// <summary>For "gateway": the provider's path after the gateway id, e.g. openai or compat.</summary>
        public string Route;
        public List<PoolModel> Models = new List<PoolModel>();
    }

    /// <summary>
    /// The model services and their model pools, kept on this computer (EditorPrefs, like the keys). Anthropic is always
    /// there; OpenAI-compatible services are added from presets or by hand. Each chat names its provider and model.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public static class ModelProviders
    {
        const string Pref = "Sonsuzdongu.AIAgent.Providers";
        const string DefaultProviderPref = "Sonsuzdongu.AIAgent.DefaultProvider";
        public const string AnthropicId = AgentSettings.AnthropicProvider;
        public static event Action Changed;
        static List<ProviderConfig> cache;
        static string cacheRaw;

        /// <summary>Ready-made OpenAI-compatible services: name, API root, whether a key is needed, where to get one.</summary>
        public static readonly (string id, string name, string url, bool key, string keysPage)[] Presets =
        {
            ("openai", "OpenAI", "https://api.openai.com/v1", true, "https://platform.openai.com/api-keys"),
            ("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", true, "https://openrouter.ai/settings/keys"),
            ("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", true, "https://aistudio.google.com/apikey"),
            ("deepseek", "DeepSeek", "https://api.deepseek.com/v1", true, "https://platform.deepseek.com/api_keys"),
            ("mistral", "Mistral", "https://api.mistral.ai/v1", true, "https://console.mistral.ai/api-keys"),
            ("xai", "xAI", "https://api.x.ai/v1", true, "https://console.x.ai"),
            ("ollama", "Ollama (local)", "http://localhost:11434/v1", false, null),
            ("lmstudio", "LM Studio (local)", "http://localhost:1234/v1", false, null),
            ("cloudflare", "Cloudflare Workers AI", null, true, "https://dash.cloudflare.com/profile/api-tokens"),
            ("cfgateway", "Cloudflare AI Gateway (a provider through it)", null, true, null),
        };

        public const string CloudflareGatewayHost = "gateway.ai.cloudflare.com";

        /// <summary>The address a Cloudflare service's ids make (placeholders while an id is missing).</summary>
        public static string CloudflareUrl(ProviderConfig p)
        {
            string Part(string value, string placeholder) => string.IsNullOrWhiteSpace(value) ? placeholder : value.Trim();
            if (p.Cloudflare == "workers")
                return $"https://api.cloudflare.com/client/v4/accounts/{Part(p.AccountId, "<account-id>")}/ai/v1";
            return $"https://{CloudflareGatewayHost}/v1/{Part(p.AccountId, "<account-id>")}/{Part(p.GatewayId, "<gateway-id>")}/{Part(p.Route, "openai").Trim('/')}";
        }

        public static string BaseUrlOf(ProviderConfig p) => p == null ? null : p.Kind == ProviderKind.Anthropic ? AgentSettings.AnthropicBaseUrl : p.BaseUrl;

        public static bool IsCloudflareGateway(string url) =>
            Uri.TryCreate(url ?? "", UriKind.Absolute, out var uri) && uri.Host.Equals(CloudflareGatewayHost, StringComparison.OrdinalIgnoreCase);

        /// <summary>Where a service's gateway token is kept (EditorPrefs, like the keys).</summary>
        public static string GatewayTokenSlot(ProviderConfig p) => p.Id + ".gateway";

        /// <summary>
        /// The Cloudflare AI Gateway token for an authenticated gateway: the service's own, else CF_AIG_TOKEN, which is only
        /// ever sent to gateway.ai.cloudflare.com.
        /// </summary>
        public static string GatewayToken(ProviderConfig p)
        {
            if (p == null) return null;
            var token = AgentSettings.GetApiKey(GatewayTokenSlot(p));
            if (string.IsNullOrEmpty(token) && IsCloudflareGateway(BaseUrlOf(p)))
                token = (Environment.GetEnvironmentVariable("CF_AIG_TOKEN") ?? "").Trim();
            return string.IsNullOrEmpty(token) ? null : token;
        }

        /// <summary>Headers a request to this service carries beyond its key.</summary>
        public static Dictionary<string, string> ExtraHeaders(ProviderConfig p)
        {
            var headers = new Dictionary<string, string>();
            var token = GatewayToken(p);
            if (token != null) headers["cf-aig-authorization"] = "Bearer " + token;
            // Workers AI through api.cloudflare.com: the gateway (logs, caching, limits) goes by id.
            if (p?.Cloudflare == "workers" && !string.IsNullOrWhiteSpace(p.GatewayId)) headers["cf-aig-gateway-id"] = p.GatewayId.Trim();
            return headers;
        }

        public static List<ProviderConfig> All
        {
            get
            {
                // EditorPrefs are shared by every open editor: re-read when another one saved.
                var raw = EditorPrefs.GetString(Pref, "");
                if (cache != null && raw == cacheRaw) return cache;
                cacheRaw = raw;
                try { cache = JsonConvert.DeserializeObject<List<ProviderConfig>>(raw); }
                catch (JsonException) { cache = null; }
                cache = cache ?? new List<ProviderConfig>();
                if (!cache.Any(p => p.Id == AnthropicId))
                    cache.Insert(0, new ProviderConfig
                    {
                        Id = AnthropicId,
                        Name = "Anthropic",
                        Kind = ProviderKind.Anthropic,
                        Models = DefaultClaudePool(),
                    });
                return cache;
            }
        }

        /// <summary>The first Claude list: each model with a sensible effort, Opus also at medium for everyday work.</summary>
        static List<PoolModel> DefaultClaudePool()
        {
            var list = new List<PoolModel>();
            foreach (var (id, effort) in new[] { ("claude-opus-5-5", "high"), ("claude-opus-5-5", "medium"), ("claude-sonnet-5-5", "high"), ("claude-haiku-5-5", "medium"), ("claude-fable-5-2", "high") })
            {
                var m = ModelCatalog.Models.FirstOrDefault(x => x.Id == id);
                if (m != null) list.Add(new PoolModel { Id = m.Id, Label = m.Label + " - " + PoolModel.EffortName(effort), InputPerMillion = m.InputPerMillion, OutputPerMillion = m.OutputPerMillion, Effort = effort });
            }
            return list;
        }

        public static void Save()
        {
            cacheRaw = JsonConvert.SerializeObject(All);
            EditorPrefs.SetString(Pref, cacheRaw);
            Changed?.Invoke();
        }

        public static ProviderConfig Find(string id) => All.FirstOrDefault(p => p.Id == id);

        public static ProviderConfig Add(string presetId)
        {
            var preset = Presets.FirstOrDefault(p => p.id == presetId);
            var id = preset.id ?? "custom";
            var n = 1;
            var unique = id;
            while (Find(unique) != null) unique = id + (++n);
            var config = new ProviderConfig
            {
                Id = unique,
                Name = preset.name ?? "Custom (OpenAI-compatible)",
                Kind = ProviderKind.OpenAI,
                BaseUrl = preset.url ?? "http://localhost:8000/v1",
                NeedsKey = preset.id == null || preset.key,
                Cloudflare = preset.id == "cloudflare" ? "workers" : preset.id == "cfgateway" ? "gateway" : null,
                Route = preset.id == "cfgateway" ? "openai" : null,
            };
            if (config.Cloudflare != null) config.BaseUrl = CloudflareUrl(config);
            All.Add(config);
            Save();
            return config;
        }

        public static void Remove(ProviderConfig config)
        {
            if (config == null || config.Id == AnthropicId) return;
            All.Remove(config);
            AgentSettings.SetApiKey(config.Id, null);
            AgentSettings.SetApiKey(GatewayTokenSlot(config), null);
            Save();
        }

        public static string KeyFor(ProviderConfig provider) => provider == null ? null : AgentSettings.GetApiKey(provider.Id);

        public static bool Ready(ProviderConfig provider)
        {
            if (provider == null) return false;
            if (provider.Cloudflare != null && (string.IsNullOrWhiteSpace(provider.AccountId) || provider.Cloudflare == "gateway" && string.IsNullOrWhiteSpace(provider.GatewayId))) return false;
            // A Cloudflare gateway with stored keys or Unified Billing needs only its own token.
            return !provider.NeedsKey || !string.IsNullOrEmpty(KeyFor(provider))
                   || IsCloudflareGateway(BaseUrlOf(provider)) && GatewayToken(provider) != null;
        }

        /// <summary>Why a service cannot be used yet, for the chat's notice; null when it can.</summary>
        public static string NotReadyReason(ProviderConfig provider)
        {
            if (Ready(provider)) return null;
            if (provider.Cloudflare != null && string.IsNullOrWhiteSpace(provider.AccountId))
                return $"{provider.Name} needs your Cloudflare account id. Add it in Preferences > AI Agent > Chat models.";
            if (provider.Cloudflare == "gateway" && string.IsNullOrWhiteSpace(provider.GatewayId))
                return $"{provider.Name} needs the gateway's id. Add it in Preferences > AI Agent > Chat models.";
            return provider.Kind == ProviderKind.Anthropic
                ? "No Anthropic API key yet. Add yours in Preferences > AI Agent (or set ANTHROPIC_API_KEY), then send again."
                : $"No API key for {provider.Name} yet. Add it in Preferences > AI Agent > Chat models, or pick another model in the window's header.";
        }

        /// <summary>The default for new chats (Preferences); the model setting keeps its old meaning for Anthropic.</summary>
        public static string DefaultProviderId
        {
            get => EditorPrefs.GetString(DefaultProviderPref, AnthropicId);
            set { EditorPrefs.SetString(DefaultProviderPref, value ?? AnthropicId); Changed?.Invoke(); }
        }

        const string DefaultModelPref = "Sonsuzdongu.AIAgent.DefaultModelKey";

        /// <summary>The default entry for new chats (a pool key: id with "@effort"); the old model setting keeps the bare id.</summary>
        public static string DefaultModelKey
        {
            get => EditorPrefs.GetString(DefaultModelPref, "") is string key && key.Length > 0 ? key : AgentSettings.Model;
            set
            {
                EditorPrefs.SetString(DefaultModelPref, value ?? "");
                if (!string.IsNullOrEmpty(value)) AgentSettings.Model = PoolModel.FromKey(value).Id;
            }
        }

        /// <summary>A chat's provider and model entry, falling back to the defaults when the chat names none or something gone.</summary>
        public static (ProviderConfig provider, PoolModel model) Resolve(string providerId, string modelKey)
        {
            var provider = Find(providerId) ?? Find(DefaultProviderId) ?? Find(AnthropicId);
            var key = string.IsNullOrWhiteSpace(modelKey) ? (provider.Id == DefaultProviderId ? DefaultModelKey : provider.Models.FirstOrDefault()?.Key) : modelKey;
            var model = provider.Models.FirstOrDefault(m => m.Key == key)
                        ?? provider.Models.FirstOrDefault(m => m.Id == key)
                        ?? (key != null ? PoolModel.FromKey(key) : null)
                        ?? provider.Models.FirstOrDefault()
                        ?? new PoolModel { Id = ModelCatalog.DefaultModel };
            if (string.IsNullOrWhiteSpace(model.Id)) model = new PoolModel { Id = ModelCatalog.DefaultModel };
            if (provider.Kind == ProviderKind.Anthropic && string.IsNullOrWhiteSpace(model.Label) && !provider.Models.Contains(model))
                model.Label = ModelCatalog.Find(model.Id).Label;
            return (provider, model);
        }

        public static string Describe(string providerId, string modelKey)
        {
            var (provider, model) = Resolve(providerId, modelKey);
            return provider.Id == AnthropicId ? model.Title : $"{model.Title} · {provider.Name}";
        }

        /// <summary>Cost of one response: Anthropic models by their price table, the others by the pool's prices.</summary>
        public static double Cost(ProviderConfig provider, PoolModel model, string responseModel, JObject usage)
        {
            if (usage == null) return 0;
            if (provider.Kind == ProviderKind.Anthropic)
            {
                var known = ModelCatalog.Find(responseModel ?? model.Id);
                if (known.InputPerMillion > 0 || model.InputPerMillion <= 0) return known.Cost(usage);
            }
            double Tokens(string name) => usage.Value<double?>(name) ?? 0;
            // Cached input is billed below the input price by most services; the input price keeps the estimate on the safe side.
            return ((Tokens("input_tokens") + Tokens("cache_read_input_tokens")) * model.InputPerMillion + Tokens("output_tokens") * model.OutputPerMillion) / 1_000_000.0;
        }
    }
}
