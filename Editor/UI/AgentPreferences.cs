using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.UI
{
    /// <summary>Preferences > AI Agent: API key (bring your own), model, effort and safety settings.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class AgentPreferences
    {
        static readonly System.Collections.Generic.Dictionary<string, string> drafts = new System.Collections.Generic.Dictionary<string, string>();
        static bool showKey;
        static readonly Dictionary<string, bool> open = new Dictionary<string, bool>();
        static bool anthropicGateway;
        static string gatewayAccount = "", gatewayId = "";
        static readonly Dictionary<string, List<Providers.OpenAI.OpenAIClient.RemoteModel>> fetched = new Dictionary<string, List<Providers.OpenAI.OpenAIClient.RemoteModel>>();
        static readonly Dictionary<string, string> fetchState = new Dictionary<string, string>();
        static readonly Dictionary<string, string> filters = new Dictionary<string, string>();
        static readonly Dictionary<string, string> manual = new Dictionary<string, string>();
        static readonly Dictionary<string, Vector2> scrolls = new Dictionary<string, Vector2>();

        [SettingsProvider]
        static SettingsProvider Create() =>
            new SettingsProvider("Preferences/AI Agent", SettingsScope.User)
            {
                label = "AI Agent",
                keywords = new HashSet<string>(new[] { "AI", "Agent", "Claude", "Anthropic", "API key", "BYOK" }),
                guiHandler = _ => Draw(),
            };

        static readonly string[] Tabs = { "Chat models", "Assets and sound", "MCP servers", "Safety and project" };

        static int Tab
        {
            get => SessionState.GetInt("Sonsuzdongu.AIAgent.PreferencesTab", 0);
            set => SessionState.SetInt("Sonsuzdongu.AIAgent.PreferencesTab", value);
        }

        static void Draw()
        {
            EditorGUIUtility.labelWidth = 170;
            GUILayout.Space(6);
            var tab = GUILayout.Toolbar(Mathf.Clamp(Tab, 0, Tabs.Length - 1), Tabs, GUILayout.Height(24));
            if (tab != Tab) { Tab = tab; GUI.FocusControl(null); }
            GUILayout.Space(10);
            switch (tab)
            {
                case 0: DrawChatModelsTab(); break;
                case 1: DrawAssetsTab(); break;
                case 2: DrawMcp(); break;
                default: DrawSafetyTab(); break;
            }
        }

        static void Intro(string text)
        {
            EditorGUILayout.LabelField(text, EditorStyles.wordWrappedMiniLabel);
            GUILayout.Space(4);
        }

        static void Heading(string text)
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField(text, EditorStyles.boldLabel);
        }

        // ── Chat models: what the agent thinks and codes with ────────────────────────────

        static void DrawChatModelsTab()
        {
            Intro("Bring your own key: requests go straight from this editor to the service and are billed to your account. " +
                  "Keys stay on this computer (Unity EditorPrefs), never in the project.");
            EditorGUILayout.LabelField("Anthropic (Claude)", EditorStyles.boldLabel);
            DrawKey(AgentSettings.AnthropicProvider, "https://console.anthropic.com/settings/keys", "API key", "Without a stored key ANTHROPIC_API_KEY is used.");
            AgentSettings.AnthropicBaseUrl = EditorGUILayout.DelayedTextField(
                new GUIContent("API base URL", "Change only for a gateway or proxy that speaks the Anthropic Messages API."),
                AgentSettings.AnthropicBaseUrl);
            DrawAnthropicGateway();
            AgentSettings.WebSearch = EditorGUILayout.ToggleLeft(
                new GUIContent("Let Claude search the Asset Store and Unity docs", "Anthropic's web search, limited to assetstore.unity.com and docs.unity3d.com; about $0.01 a search."),
                AgentSettings.WebSearch);

            Heading("Models");
            DrawModels();
        }

        // ── Assets and sound: who makes models, pictures and sounds ──────────────────────

        static void DrawAssetsTab()
        {
            Intro("Paid generation always asks first and shows the price or credits. Set up the services you use, then pick which one does each job.");

            EditorGUILayout.LabelField("Which service for what", EditorStyles.boldLabel);
            foreach (ServiceRoutes.Job job in Enum.GetValues(typeof(ServiceRoutes.Job))) DrawRoute(job);

            Heading("fal.ai · assets and sound, pay per use");
            Intro("3D models, pictures, textures, skyboxes, icons, rigging and animations, and ElevenLabs' sound models.");
            DrawKey(AgentSettings.FalProvider, "https://fal.ai/dashboard/keys", "API key", "Without a stored key FAL_KEY is used.");
            AgentSettings.FalBaseUrl = EditorGUILayout.DelayedTextField(new GUIContent("Queue URL", "Change only for a proxy."), AgentSettings.FalBaseUrl);

            Heading("ElevenLabs · sound only, your plan's credits");
            Intro("Sound effects, voices (dialogues with several voices) and music. The key needs sound_generation, text_to_speech, " +
                  "music_generation and, to list your voices, voices_read.");
            DrawKey(AgentSettings.ElevenLabsProvider, "https://elevenlabs.io/app/developers/api-keys", "API key", "Without a stored key ELEVENLABS_API_KEY is used.");
            AgentSettings.ElevenLabsUsdPer1kCredits = EditorGUILayout.DelayedFloatField(new GUIContent("$ per 1,000 credits",
                "Your plan's price, for the cost shown in the chat (Creator: $22 / 100,000 credits = 0.22). The credits themselves come from ElevenLabs when the key has user_read."),
                AgentSettings.ElevenLabsUsdPer1kCredits);
            AgentSettings.ElevenLabsBaseUrl = EditorGUILayout.DelayedTextField(new GUIContent("API host", "e.g. https://api.eu.residency.elevenlabs.io for EU data residency."), AgentSettings.ElevenLabsBaseUrl);

            Heading("Tripo Studio · 3D on your plan's credits");
            DrawTripoCard(Providers.Mcp.McpHub.Configs);
        }

        static void DrawRoute(ServiceRoutes.Job job)
        {
            var options = ServiceRoutes.Options[job];
            var resolved = ServiceRoutes.Resolve(job);
            var chosen = ServiceRoutes.Chosen(job);
            var labels = new[] { "Automatic" + (resolved != null ? $" (now {resolved.Label.Split('·')[0].Trim()})" : "") }
                .Concat(options.Select(o => o.Label + (o.Ready() ? "" : $"  (needs {o.Needs})"))).ToArray();
            int index = chosen == ServiceRoutes.Auto ? 0 : Math.Max(0, Array.FindIndex(options, o => o.Id == chosen) + 1);
            int picked = EditorGUILayout.Popup(ServiceRoutes.Title(job), index, labels);
            if (picked != index) ServiceRoutes.Choose(job, picked == 0 ? ServiceRoutes.Auto : options[picked - 1].Id);
            if (resolved == null)
                EditorGUILayout.LabelField(" ", "Nothing set up yet: add " + string.Join(" or ", options.Select(o => o.Needs).Distinct()) + ".", EditorStyles.miniLabel);
            else if (chosen != ServiceRoutes.Auto && resolved.Id != chosen)
                EditorGUILayout.LabelField(" ", $"The chosen service is not ready, so {resolved.Label.Split('·')[0].Trim()} is used.", EditorStyles.miniLabel);
        }

        // ── Safety and project ──────────────────────────────────────────────────────────

        static void DrawSafetyTab()
        {
            EditorGUILayout.LabelField("Safety", EditorStyles.boldLabel);
            AgentSettings.Sandbox = EditorGUILayout.ToggleLeft(
                new GUIContent("Sandbox: keep the agent inside this project", "Tools write only under Assets/; C# the agent runs or writes is checked and may not use files, the network, processes or reflection directly."),
                AgentSettings.Sandbox);
            if (!AgentSettings.Sandbox)
                EditorGUILayout.HelpBox("Sandbox off: C# the agent runs or writes can do anything your user account can, including outside this project.", MessageType.Warning);
            AgentSettings.ConfirmRiskyTools = EditorGUILayout.ToggleLeft(
                new GUIContent("Ask before risky actions (default)", "Running C# code, writing scripts, deleting objects, discarding unsaved scenes. Each project can set every tool to Ask or Always allow."),
                AgentSettings.ConfirmRiskyTools);
            if (GUILayout.Button("Tool permissions for this project…", GUILayout.Width(230)))
                AgentProjectSettings.Open("Permissions");
            Intro("Every request's changes form one undo step. Overwritten files are backed up in Library/AIAgent/Backups.");

            Heading("Project");
            Intro("Chats are kept in AIAgent/Chats and standing instructions in AIAgent/Instructions.md, next to Assets. " +
                  "Commit them to share the conversations and rules with whoever opens the project.");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Instructions and memory…", GUILayout.Width(180)))
                    AgentProjectSettings.Open("Instructions");
                if (GUILayout.Button("Show chats folder", GUILayout.Width(130)))
                {
                    System.IO.Directory.CreateDirectory(AgentSession.ChatsFolder);
                    EditorUtility.RevealInFinder(System.IO.Path.GetFullPath(AgentSession.ChatsFolder));
                }
            }
        }

        /// <summary>MCP servers: ready-made cards for Blender and Tripo Studio, every server (and others) under Advanced.</summary>
        static void DrawMcp()
        {
            Intro("Programs and web services whose tools the agent can use. They run outside the project and the sandbox, so their " +
                  "tools ask before running (read-only ones excepted).");
            var configs = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs;
            DrawBlenderCard(configs);
            DrawTripoCard(configs);
            GUILayout.Space(8);
            showAllServers = EditorGUILayout.Foldout(showAllServers, $"Advanced: all servers ({configs.Count}) and adding others", true);
            if (showAllServers)
                using (new EditorGUI.IndentLevelScope())
                    DrawMcpList();
        }

        static bool showAllServers;
        static double nextCheck;
        static bool uvFound, blenderListening;

        static Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig BlenderConfig(List<Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig> configs) =>
            configs.FirstOrDefault(c => !c.Remote && c.Args.Any(a => a.StartsWith("mcp-for-blender") || a.StartsWith("blender-mcp")));

        /// <summary>What Blender MCP needs: uv on this computer, and Blender listening with the add-on's server (port 9876).</summary>
        static void CheckBlender()
        {
            if (EditorApplication.timeSinceStartup < nextCheck) return;
            nextCheck = EditorApplication.timeSinceStartup + 5;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            uvFound = new[] { System.IO.Path.Combine(home, ".local/bin/uvx"), System.IO.Path.Combine(home, ".cargo/bin/uvx"), "/opt/homebrew/bin/uvx", "/usr/local/bin/uvx" }
                          .Any(System.IO.File.Exists)
                      || (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator).Any(d => d.Length > 0 && (System.IO.File.Exists(System.IO.Path.Combine(d, "uvx")) || System.IO.File.Exists(System.IO.Path.Combine(d, "uvx.exe"))));
            try
            {
                using (var client = new System.Net.Sockets.TcpClient())
                    blenderListening = client.ConnectAsync("127.0.0.1", 9876).Wait(150) && client.Connected;
            }
            catch (Exception) { blenderListening = false; }
        }

        static void Card(string title, string about, Action buttons, string status)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(title, EditorStyles.boldLabel, GUILayout.Width(120));
                    GUILayout.Label(status, EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    buttons();
                }
                EditorGUILayout.LabelField(about, EditorStyles.wordWrappedMiniLabel);
            }
        }

        static void Check(bool ok, string text)
        {
            var color = GUI.color;
            GUI.color = ok ? new Color(0.55f, 0.85f, 0.55f) : new Color(1f, 0.75f, 0.45f);
            GUILayout.Space(16);
            GUILayout.Label((ok ? "✓ " : "✗ ") + text, EditorStyles.miniLabel);
            GUI.color = color;
        }

        static void DrawBlenderCard(List<Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig> configs)
        {
            CheckBlender();
            var config = BlenderConfig(configs);
            var status = config == null ? "not connected" : !config.Enabled ? "off" : Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.StatusOf(config.Name);
            Card("Blender", "Model, fix and export in Blender: the agent sends a project model there, works on it and brings it back.", () =>
            {
                if (config == null)
                {
                    if (GUILayout.Button("Connect Blender", GUILayout.Width(130)))
                    {
                        var blender = Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig.Blender();
                        while (configs.Any(c => c.Name == blender.Name)) blender.Name += "2";
                        configs.Add(blender);
                        Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                        if (uvFound && blenderListening) _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Start(blender, System.Threading.CancellationToken.None);
                    }
                    return;
                }
                if (config.Enabled && GUILayout.Button("Connect now", EditorStyles.miniButtonLeft, GUILayout.Width(90)))
                    _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Start(config, System.Threading.CancellationToken.None);
                if (GUILayout.Button(config.Enabled ? "Turn off" : "Turn on", config.Enabled ? EditorStyles.miniButtonMid : EditorStyles.miniButtonLeft, GUILayout.Width(70)))
                {
                    config.Enabled = !config.Enabled;
                    Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                }
                if (GUILayout.Button("Remove", EditorStyles.miniButtonRight, GUILayout.Width(64)))
                {
                    configs.Remove(config);
                    Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                }
            }, status);
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Check(uvFound, uvFound ? "uv is installed" : "uv is not installed (it runs the Blender MCP server)");
                    if (!uvFound && GUILayout.Button("How to install uv", EditorStyles.linkLabel)) Application.OpenURL("https://docs.astral.sh/uv/getting-started/installation/");
                    GUILayout.FlexibleSpace();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    Check(blenderListening, blenderListening ? "Blender is open with the Blender MCP add-on" : "Open Blender, install the Blender MCP add-on and press Connect in its sidebar (N › BlenderMCP)");
                    if (!blenderListening && GUILayout.Button("Get the add-on", EditorStyles.linkLabel)) Application.OpenURL("https://github.com/ahujasid/blender-mcp");
                    GUILayout.FlexibleSpace();
                }
            }
        }

        static void DrawTripoCard(List<Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig> configs)
        {
            var config = configs.FirstOrDefault(c => c.Remote && c.Url.IndexOf("tripo3d.ai", StringComparison.OrdinalIgnoreCase) >= 0);
            bool signedIn = false;
            if (config != null)
            {
                Sonsuzdongu.AIAgent.Providers.Mcp.McpOAuth.Preload(new[] { config });
                signedIn = Sonsuzdongu.AIAgent.Providers.Mcp.McpOAuth.SignedIn(config);
            }
            var hubStatus = config == null ? "" : Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.StatusOf(config.Name);
            var status = config == null ? "not connected"
                : !config.Enabled ? "off"
                : !signedIn ? (hubStatus.StartsWith("waiting") || hubStatus.StartsWith("sign-in failed") ? hubStatus : "not signed in")
                : hubStatus == "not started" ? "signed in" : hubStatus;
            Card("Tripo Studio", "3D models from text, a picture or several views, textures, rigging and export on your Tripo Studio plan. " +
                                 "No key: you sign in with your Tripo account in the browser.", () =>
            {
                if (config == null || !signedIn)
                {
                    if (GUILayout.Button("Sign in with Tripo", GUILayout.Width(140)))
                    {
                        if (config == null)
                        {
                            config = Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig.Tripo();
                            while (configs.Any(c => c.Name == config.Name)) config.Name += "2";
                            configs.Add(config);
                        }
                        config.Enabled = true;
                        Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                        SignIn(config);
                    }
                    if (config != null && GUILayout.Button("Remove", GUILayout.Width(64)))
                    {
                        configs.Remove(config);
                        Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                    }
                    return;
                }
                if (GUILayout.Button(config.Enabled ? "Turn off" : "Turn on", EditorStyles.miniButtonLeft, GUILayout.Width(70)))
                {
                    config.Enabled = !config.Enabled;
                    Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                }
                if (GUILayout.Button("Sign out", EditorStyles.miniButtonMid, GUILayout.Width(70)))
                    _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.SignOut(config);
                if (GUILayout.Button("Remove", EditorStyles.miniButtonRight, GUILayout.Width(64)))
                {
                    _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.SignOut(config);
                    configs.Remove(config);
                    Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
                }
            }, status);
        }

        /// <summary>Every server with its raw settings, and adding any other (a program here, or a web service).</summary>
        static void DrawMcpList()
        {
            var configs = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs;
            bool changed = false;
            for (int i = 0; i < configs.Count; i++)
            {
                var c = configs[i];
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var enabled = EditorGUILayout.ToggleLeft(c.Name, c.Enabled, EditorStyles.boldLabel, GUILayout.Width(160));
                        if (enabled != c.Enabled) { c.Enabled = enabled; changed = true; }
                        GUILayout.Label(Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.StatusOf(c.Name), EditorStyles.miniLabel);
                        GUILayout.FlexibleSpace();
                        if (c.Remote && c.OAuth)
                        {
                            var signedIn = Sonsuzdongu.AIAgent.Providers.Mcp.McpOAuth.SignedIn(c);
                            if (!signedIn && GUILayout.Button(new GUIContent("Sign in", "Opens the browser to sign in; the tokens stay on this computer."), EditorStyles.miniButtonLeft, GUILayout.Width(64)))
                                SignIn(c);
                            if (signedIn && GUILayout.Button("Sign out", EditorStyles.miniButtonLeft, GUILayout.Width(64)))
                                _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.SignOut(c);
                        }
                        if (GUILayout.Button("Connect", c.Remote && c.OAuth ? EditorStyles.miniButtonMid : EditorStyles.miniButtonLeft, GUILayout.Width(64)))
                            _ = Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Start(c, System.Threading.CancellationToken.None);
                        if (GUILayout.Button("Remove", EditorStyles.miniButtonRight, GUILayout.Width(64)))
                        {
                            configs.RemoveAt(i);
                            changed = true;
                            break;
                        }
                    }
                    var name = EditorGUILayout.DelayedTextField(new GUIContent("Name", "Short, letters and digits: the agent sees its tools as <name>__<tool>."), c.Name);
                    name = System.Text.RegularExpressions.Regex.Replace(name ?? "", "[^a-zA-Z0-9_-]", "");
                    if (name.Length > 0 && name != c.Name && configs.All(x => x.Name != name)) { c.Name = name; changed = true; }
                    if (c.Remote)
                    {
                        var url = EditorGUILayout.DelayedTextField(new GUIContent("Address", "The server's Streamable HTTP address, e.g. https://msapi.tripo3d.ai/mcp"), c.Url);
                        if (url != c.Url && !string.IsNullOrWhiteSpace(url)) { c.Url = url.Trim(); changed = true; }
                        var oauth = EditorGUILayout.Toggle(new GUIContent("Sign in (OAuth)", "The server signs you in in the browser; no key to paste."), c.OAuth);
                        if (oauth != c.OAuth) { c.OAuth = oauth; changed = true; }
                        if (c.OAuth)
                        {
                            var clientId = EditorGUILayout.DelayedTextField(new GUIContent("Client id (optional)", "Only if the server has no dynamic client registration."), c.OAuthClientId ?? "");
                            if (clientId != (c.OAuthClientId ?? "")) { c.OAuthClientId = clientId.Trim(); changed = true; }
                        }
                    }
                    else
                    {
                        var line = EditorGUILayout.DelayedTextField(new GUIContent("Command", "The program and its arguments, e.g. uvx mcp-for-blender"), c.CommandLine);
                        if (line != c.CommandLine) { c.CommandLine = line; changed = true; }
                        var env = EditorGUILayout.DelayedTextField(new GUIContent("Environment", "KEY=value; KEY2=value2"), c.EnvLine);
                        if (env != c.EnvLine) { c.EnvLine = env; changed = true; }
                    }
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Add server", "A program on this computer (stdio).")))
                {
                    var n = 1;
                    while (configs.Any(c => c.Name == "server" + n)) n++;
                    configs.Add(new Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig { Name = "server" + n, Command = "" });
                    changed = true;
                }
                if (GUILayout.Button(new GUIContent("Add remote server", "A server on the web (Streamable HTTP), optionally with OAuth sign-in.")))
                {
                    var n = 1;
                    while (configs.Any(c => c.Name == "remote" + n)) n++;
                    configs.Add(new Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig { Name = "remote" + n, Url = "https://", OAuth = true });
                    changed = true;
                }
                GUILayout.FlexibleSpace();
            }
            if (changed) Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.Configs = configs;
        }

        static async void SignIn(Sonsuzdongu.AIAgent.Providers.Mcp.McpServerConfig config)
        {
            await Sonsuzdongu.AIAgent.Providers.Mcp.McpHub.SignIn(config, System.Threading.CancellationToken.None);
            SettingsService.RepaintAllSettingsWindow();
        }

        /// <summary>Claude through a Cloudflare AI Gateway: the address from two ids, and the gateway's token.</summary>
        static void DrawAnthropicGateway()
        {
            var anthropic = ModelProviders.Find(ModelProviders.AnthropicId);
            bool through = ModelProviders.IsCloudflareGateway(AgentSettings.AnthropicBaseUrl);
            anthropicGateway = EditorGUILayout.Foldout(anthropicGateway, through ? "Through a Cloudflare AI Gateway (on)" : "Through a Cloudflare AI Gateway", true);
            if (!anthropicGateway) return;
            if (through && gatewayAccount.Length == 0 && gatewayId.Length == 0)
            {
                // …/v1/<account>/<gateway>/anthropic
                var parts = new Uri(AgentSettings.AnthropicBaseUrl).AbsolutePath.Trim('/').Split('/');
                if (parts.Length >= 3) { gatewayAccount = parts[1]; gatewayId = parts[2]; }
            }
            using (new EditorGUI.IndentLevelScope())
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Requests go to gateway.ai.cloudflare.com/v1/<account>/<gateway>/anthropic: logs, caching, rate limits and " +
                                           "spend in Cloudflare. If the gateway holds your Anthropic key (stored keys) or bills Claude itself " +
                                           "(Unified Billing), the Anthropic key above can stay empty.", EditorStyles.wordWrappedMiniLabel);
                gatewayAccount = EditorGUILayout.TextField(new GUIContent("Account ID", "Cloudflare dashboard › AI › AI Gateway, or the account's overview page."), gatewayAccount);
                gatewayId = EditorGUILayout.TextField(new GUIContent("Gateway ID", "The gateway's name in AI Gateway."), gatewayId);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(gatewayAccount) || string.IsNullOrWhiteSpace(gatewayId)))
                        if (GUILayout.Button("Use this gateway", GUILayout.Width(130)))
                        {
                            AgentSettings.AnthropicBaseUrl = $"https://{ModelProviders.CloudflareGatewayHost}/v1/{gatewayAccount.Trim()}/{gatewayId.Trim()}/anthropic";
                            GUI.FocusControl(null);
                        }
                    using (new EditorGUI.DisabledScope(!through))
                        if (GUILayout.Button("Back to Anthropic directly", GUILayout.Width(180)))
                            AgentSettings.AnthropicBaseUrl = "https://api.anthropic.com";
                }
                DrawKey(ModelProviders.GatewayTokenSlot(anthropic), "https://dash.cloudflare.com/", "Gateway token",
                    "Only for an authenticated gateway: sent as cf-aig-authorization. Without one stored, CF_AIG_TOKEN is used (only for gateway.ai.cloudflare.com).");
            }
        }

        // ── Models: services and the model pool each chat chooses from ─────────────────────

        static void DrawModels()
        {
            Intro("Each chat picks its model in the model menu in the chat window's header; it lists the models you keep here. Other services " +
                  "(OpenAI, OpenRouter, Gemini, DeepSeek, Mistral, xAI, Cloudflare, Ollama, LM Studio…) work without Claude's extras " +
                  "(prompt caching, web search, thinking): treat them as experimental.");

            var choices = ModelProviders.All.SelectMany(p => p.Models.Select(m => (p, m))).ToList();
            var labels = choices.Select(c => $"{c.p.Name} · {c.m.Title}").ToArray();
            int current = choices.FindIndex(c => c.p.Id == ModelProviders.DefaultProviderId && c.m.Key == ModelProviders.DefaultModelKey);
            if (current < 0) current = choices.FindIndex(c => c.p.Id == ModelProviders.DefaultProviderId && c.m.Id == PoolModel.FromKey(ModelProviders.DefaultModelKey).Id);
            int picked = EditorGUILayout.Popup(new GUIContent("Default for new chats", "Chats can change it in the window's header box."), Math.Max(0, current), labels);
            if (picked != current && picked >= 0 && picked < choices.Count)
            {
                ModelProviders.DefaultProviderId = choices[picked].p.Id;
                ModelProviders.DefaultModelKey = choices[picked].m.Key;
            }

            var levels = AgentSettings.EffortLevels;
            int effort = Math.Max(0, Array.IndexOf(levels, AgentSettings.Effort));
            int newEffort = EditorGUILayout.Popup(new GUIContent("Default effort (Claude)", "For Claude entries in the list without their own effort. Higher is slower and uses more tokens."), effort, levels);
            if (newEffort != effort) AgentSettings.Effort = levels[newEffort];
            int maxTokens = EditorGUILayout.DelayedIntField(new GUIContent("Max output tokens", "Per response (other services get at most 16,384)."), AgentSettings.MaxOutputTokens);
            if (maxTokens != AgentSettings.MaxOutputTokens) AgentSettings.MaxOutputTokens = maxTokens;

            GUILayout.Space(4);
            foreach (var provider in ModelProviders.All.ToList()) DrawProvider(provider);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button("Add a service…", GUILayout.Width(140)))
                {
                    var menu = new GenericMenu();
                    foreach (var preset in ModelProviders.Presets)
                    {
                        var id = preset.id;
                        menu.AddItem(new GUIContent(preset.name), false, () => { var added = ModelProviders.Add(id); open[added.Id] = true; });
                    }
                    menu.AddSeparator("");
                    menu.AddItem(new GUIContent("Other OpenAI-compatible service"), false, () => { var added = ModelProviders.Add(null); open[added.Id] = true; });
                    menu.ShowAsContext();
                }
            }
        }

        static void DrawProvider(ProviderConfig provider)
        {
            open.TryGetValue(provider.Id, out var expanded);
            var ready = ModelProviders.Ready(provider) ? "" : provider.NeedsKey ? "  — no key" : "";
            expanded = EditorGUILayout.Foldout(expanded, $"{provider.Name}  ({provider.Models.Count} model{(provider.Models.Count == 1 ? "" : "s")}){ready}", true);
            open[provider.Id] = expanded;
            if (!expanded) return;
            using (new EditorGUI.IndentLevelScope())
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool changed = false;
                if (provider.Kind == ProviderKind.OpenAI)
                {
                    var name = EditorGUILayout.DelayedTextField("Name", provider.Name);
                    if (name != provider.Name && !string.IsNullOrWhiteSpace(name)) { provider.Name = name.Trim(); changed = true; }
                    if (provider.Cloudflare != null) changed |= DrawCloudflare(provider);
                    else
                    {
                        var url = EditorGUILayout.DelayedTextField(new GUIContent("API address", "The root with /chat/completions and /models, e.g. https://api.openai.com/v1"), provider.BaseUrl);
                        if (url != provider.BaseUrl && !string.IsNullOrWhiteSpace(url)) { provider.BaseUrl = url.Trim().TrimEnd('/'); changed = true; }
                    }
                    bool workers = provider.Cloudflare == "workers";
                    if (!workers)
                    {
                        var needsKey = EditorGUILayout.Toggle(new GUIContent(provider.Cloudflare == "gateway" ? "Send a provider key" : "Needs a key",
                            provider.Cloudflare == "gateway" ? "Off when the gateway holds the provider's key (stored keys) or bills it (Unified Billing)." : "Off for local servers such as Ollama or LM Studio."), provider.NeedsKey);
                        if (needsKey != provider.NeedsKey) { provider.NeedsKey = needsKey; changed = true; }
                    }
                    if (provider.NeedsKey || workers)
                        DrawKey(provider.Id, ModelProviders.Presets.FirstOrDefault(p => p.id == provider.Id.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')).keysPage,
                            workers ? "Cloudflare API token" : "API key", workers ? "A token with Account › Workers AI › Read." : null);
                    if (provider.Cloudflare != null || ModelProviders.IsCloudflareGateway(provider.BaseUrl))
                        DrawKey(ModelProviders.GatewayTokenSlot(provider), "https://dash.cloudflare.com/", "Gateway token",
                            "Only for an authenticated AI Gateway: sent as cf-aig-authorization.");
                }
                else EditorGUILayout.LabelField("Key", "set in the Anthropic section above", EditorStyles.miniLabel);

                GUILayout.Space(4);
                EditorGUILayout.LabelField("Models in the chat's list", EditorStyles.miniBoldLabel);
                foreach (var model in provider.Models.ToList())
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        // The full name as the chat shows it ("Claude Opus 5.5 - High"); the effort part follows the effort picker.
                        var label = EditorGUILayout.DelayedTextField(new GUIContent("", "The name shown in the chat's model list. The effort is added to it from the effort picker."), model.Title, GUILayout.Width(260));
                        if (label != model.Title) { model.Label = label == model.Id ? null : label; changed = true; }
                        GUILayout.Label(new GUIContent(model.Id, "The id sent to the service."), EditorStyles.miniLabel, GUILayout.MinWidth(80));
                        int indent = EditorGUI.indentLevel;
                        EditorGUI.indentLevel = 0;
                        // Effort: the chat's menu shows the entry as "<name> / <effort>"; the same model can be listed with several.
                        var efforts = provider.Kind == ProviderKind.Anthropic ? AgentSettings.EffortLevels : PoolModel.OtherEfforts;
                        var effortLabels = new[] { provider.Kind == ProviderKind.Anthropic ? $"effort: default ({AgentSettings.Effort})" : "effort: default" }.Concat(efforts.Select(e => "effort: " + e)).ToArray();
                        int effortIndex = string.IsNullOrEmpty(model.Effort) ? 0 : Array.IndexOf(efforts, model.Effort) + 1;
                        int pickedEffort = EditorGUILayout.Popup(Math.Max(0, effortIndex), effortLabels, GUILayout.Width(140));
                        if (pickedEffort != effortIndex)
                        {
                            var newValue = pickedEffort == 0 ? null : efforts[pickedEffort - 1];
                            if (provider.Models.Any(m => m != model && m.Id == model.Id && m.Effort == newValue))
                                EditorUtility.DisplayDialog("Already in the list", $"{model.Display} is already listed with that effort.", "OK");
                            else { model.SetEffort(newValue); changed = true; }
                        }
                        if (GUILayout.Button(new GUIContent("+", "List this model once more, with another effort."), EditorStyles.miniButton, GUILayout.Width(22)))
                        {
                            var free = efforts.FirstOrDefault(e => !provider.Models.Any(m => m.Id == model.Id && m.Effort == e));
                            if (free != null)
                            {
                                var copy = new PoolModel { Id = model.Id, Label = model.Label, InputPerMillion = model.InputPerMillion, OutputPerMillion = model.OutputPerMillion, Effort = model.Effort };
                                copy.SetEffort(free);
                                if (string.IsNullOrWhiteSpace(copy.Label)) copy.Label = copy.Title;
                                provider.Models.Insert(provider.Models.IndexOf(model) + 1, copy);
                                changed = true;
                            }
                        }
                        GUILayout.Label(new GUIContent("$ per M tokens", "US dollars per million input and output tokens, for the cost line (0: unknown)."), EditorStyles.miniLabel, GUILayout.Width(80));
                        EditorGUIUtility.labelWidth = 16;
                        var input = EditorGUILayout.DelayedDoubleField(new GUIContent("in", "Input"), model.InputPerMillion, GUILayout.Width(64));
                        EditorGUIUtility.labelWidth = 24;
                        var output = EditorGUILayout.DelayedDoubleField(new GUIContent("out", "Output"), model.OutputPerMillion, GUILayout.Width(72));
                        EditorGUIUtility.labelWidth = 170;
                        EditorGUI.indentLevel = indent;
                        if (input != model.InputPerMillion || output != model.OutputPerMillion) { model.InputPerMillion = Math.Max(0, input); model.OutputPerMillion = Math.Max(0, output); changed = true; }
                        if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(22))) { provider.Models.Remove(model); changed = true; }
                    }
                if (provider.Models.Count == 0) EditorGUILayout.LabelField(" ", "No models yet: get the list below or type an id.", EditorStyles.miniLabel);

                using (new EditorGUILayout.HorizontalScope())
                {
                    manual.TryGetValue(provider.Id, out var typed);
                    typed = EditorGUILayout.TextField(new GUIContent("Add a model id", "Exactly as the service names it, e.g. gpt-5 or meta-llama/llama-4-maverick"), typed ?? "");
                    manual[provider.Id] = typed;
                    using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(typed)))
                        if (GUILayout.Button("Add", GUILayout.Width(50)))
                        {
                            AddToPool(provider, new Providers.OpenAI.OpenAIClient.RemoteModel { Id = typed.Trim() });
                            manual[provider.Id] = "";
                            GUI.FocusControl(null);
                            changed = true;
                        }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    using (new EditorGUI.DisabledScope(!ModelProviders.Ready(provider)))
                        if (GUILayout.Button("Get the service's models", GUILayout.Width(180))) Fetch(provider);
                    fetchState.TryGetValue(provider.Id, out var state);
                    if (!string.IsNullOrEmpty(state)) GUILayout.Label(state, EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    if (provider.Id != ModelProviders.AnthropicId && GUILayout.Button("Remove service", EditorStyles.miniButton, GUILayout.Width(110)))
                    {
                        if (EditorUtility.DisplayDialog("Remove service", $"Remove {provider.Name}, its model list and its stored key from this computer?", "Remove", "Cancel"))
                        {
                            ModelProviders.Remove(provider);
                            return;
                        }
                    }
                }

                if (fetched.TryGetValue(provider.Id, out var list) && list.Count > 0)
                {
                    filters.TryGetValue(provider.Id, out var filter);
                    filter = EditorGUILayout.TextField(new GUIContent($"Find ({list.Count} models)", "Tick the ones the chat should offer."), filter ?? "");
                    filters[provider.Id] = filter;
                    var shown = list.Where(m => string.IsNullOrWhiteSpace(filter) || (m.Id + " " + m.Name).IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).Take(200).ToList();
                    scrolls.TryGetValue(provider.Id, out var scroll);
                    scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.Height(Math.Min(220, 22 + shown.Count * 20)));
                    foreach (var remote in shown)
                    {
                        bool inPool = provider.Models.Any(m => m.Id == remote.Id);
                        var price = remote.InputPerMillion > 0 || remote.OutputPerMillion > 0 ? $"  ${remote.InputPerMillion:0.##} / ${remote.OutputPerMillion:0.##} per M" : "";
                        var note = string.IsNullOrEmpty(remote.Note) ? "" : $"  [{remote.Note}]";
                        var tick = EditorGUILayout.ToggleLeft((string.IsNullOrEmpty(remote.Name) || remote.Name == remote.Id ? remote.Id : $"{remote.Name}  ({remote.Id})") + note + price, inPool);
                        if (tick != inPool)
                        {
                            if (tick) AddToPool(provider, remote);
                            else provider.Models.RemoveAll(m => m.Id == remote.Id);
                            changed = true;
                        }
                    }
                    EditorGUILayout.EndScrollView();
                    scrolls[provider.Id] = scroll;
                }
                if (changed) ModelProviders.Save();
            }
        }

        /// <summary>A Cloudflare service's ids; the address follows them. Returns whether anything changed.</summary>
        static bool DrawCloudflare(ProviderConfig provider)
        {
            bool workers = provider.Cloudflare == "workers";
            EditorGUILayout.LabelField(" ", workers
                ? "Workers AI models (@cf/…) with 10,000 free Neurons a day, and other providers' models (openai/…, anthropic/…) billed through Cloudflare credits."
                : "Another provider's own API through your gateway: openai, compat (any provider/model), google-ai-studio/v1beta/openai…",
                EditorStyles.wordWrappedMiniLabel);
            var account = EditorGUILayout.DelayedTextField(new GUIContent("Account ID", "Cloudflare dashboard: the account's overview page, or AI › Workers AI › Use REST API."), provider.AccountId ?? "");
            var gateway = EditorGUILayout.DelayedTextField(new GUIContent(workers ? "Gateway ID (optional)" : "Gateway ID",
                workers ? "Route through an AI Gateway for logs, caching and limits (sent as cf-aig-gateway-id)." : "The gateway's name in AI Gateway."), provider.GatewayId ?? "");
            var route = workers ? provider.Route : EditorGUILayout.DelayedTextField(new GUIContent("Provider path", "What follows the gateway id: openai, compat, mistral, groq, google-ai-studio/v1beta/openai…"), provider.Route ?? "openai");
            bool changed = account != (provider.AccountId ?? "") || gateway != (provider.GatewayId ?? "") || route != provider.Route;
            if (changed)
            {
                provider.AccountId = account.Trim();
                provider.GatewayId = gateway.Trim();
                provider.Route = route?.Trim().Trim('/');
                provider.BaseUrl = ModelProviders.CloudflareUrl(provider);
            }
            EditorGUILayout.LabelField("Address", provider.BaseUrl, EditorStyles.miniLabel);
            return changed;
        }

        static void AddToPool(ProviderConfig provider, Providers.OpenAI.OpenAIClient.RemoteModel remote)
        {
            if (provider.Models.Any(m => m.Id == remote.Id)) return;
            var known = provider.Kind == ProviderKind.Anthropic ? ModelCatalog.Models.FirstOrDefault(m => m.Id == remote.Id) : null;
            provider.Models.Add(new PoolModel
            {
                Id = remote.Id,
                Label = known?.Label ?? (string.IsNullOrEmpty(remote.Name) || remote.Name == remote.Id ? null : remote.Name),
                InputPerMillion = known?.InputPerMillion ?? remote.InputPerMillion,
                OutputPerMillion = known?.OutputPerMillion ?? remote.OutputPerMillion,
            });
        }

        static async void Fetch(ProviderConfig provider)
        {
            fetchState[provider.Id] = "Loading…";
            try
            {
                List<Providers.OpenAI.OpenAIClient.RemoteModel> list;
                // EditorPrefs (keys, the API address) are read here on the main thread; the request runs on a worker.
                if (provider.Kind == ProviderKind.Anthropic) list = await AnthropicModels(AgentSettings.AnthropicBaseUrl, ModelProviders.KeyFor(provider), ModelProviders.ExtraHeaders(provider));
                else list = await Providers.OpenAI.OpenAIClient.ListModels(provider.BaseUrl, ModelProviders.KeyFor(provider), System.Threading.CancellationToken.None, ModelProviders.ExtraHeaders(provider));
                fetched[provider.Id] = list;
                fetchState[provider.Id] = $"{list.Count} models";
            }
            catch (Exception e) { fetchState[provider.Id] = "Failed: " + e.Message; }
            SettingsService.RepaintAllSettingsWindow();
        }

        static readonly System.Net.Http.HttpClient Http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>Anthropic's model list (GET /v1/models): ids and display names.</summary>
        static System.Threading.Tasks.Task<List<Providers.OpenAI.OpenAIClient.RemoteModel>> AnthropicModels(string baseUrl, string key, Dictionary<string, string> headers) => System.Threading.Tasks.Task.Run(async () =>
        {
            using (var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, baseUrl.TrimEnd('/') + "/v1/models?limit=100"))
            {
                if (!string.IsNullOrEmpty(key)) request.Headers.TryAddWithoutValidation("x-api-key", key);
                foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Headers.TryAddWithoutValidation("anthropic-version", Providers.Anthropic.AnthropicClient.ApiVersion);
                using (var response = await Http.SendAsync(request))
                {
                    var text = await response.Content.ReadAsStringAsync();
                    if (!response.IsSuccessStatusCode) throw new Exception($"{(int)response.StatusCode} {text}");
                    var data = Newtonsoft.Json.Linq.JObject.Parse(text)["data"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
                    return data.OfType<Newtonsoft.Json.Linq.JObject>()
                        .Select(m => new Providers.OpenAI.OpenAIClient.RemoteModel { Id = m.Value<string>("id"), Name = m.Value<string>("display_name") })
                        .Where(m => !string.IsNullOrEmpty(m.Id)).ToList();
                }
            }
        });

        static void DrawKey(string provider, string url, string label = "API key", string tooltip = null)
        {
            var env = AgentSettings.EnvironmentVariableFor(provider);
            var source = AgentSettings.HasStoredKey(provider) ? "stored in EditorPrefs"
                : !string.IsNullOrEmpty(AgentSettings.GetApiKey(provider)) ? "from " + env
                : "none";
            EditorGUILayout.LabelField(label == "API key" ? "Current key" : label + " now", source);
            drafts.TryGetValue(provider, out var draft);
            using (new EditorGUILayout.HorizontalScope())
            {
                var content = new GUIContent(label, tooltip);
                draft = showKey ? EditorGUILayout.TextField(content, draft ?? "") : EditorGUILayout.PasswordField(content, draft ?? "");
                drafts[provider] = draft;
                showKey = GUILayout.Toggle(showKey, "Show", EditorStyles.miniButton, GUILayout.Width(50));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(draft)))
                    if (GUILayout.Button("Save key", GUILayout.Width(90)))
                    {
                        AgentSettings.SetApiKey(provider, draft);
                        drafts[provider] = "";
                        GUI.FocusControl(null);
                    }
                using (new EditorGUI.DisabledScope(!AgentSettings.HasStoredKey(provider)))
                    if (GUILayout.Button("Remove stored key", GUILayout.Width(130)))
                        AgentSettings.SetApiKey(provider, null);
                if (!string.IsNullOrEmpty(url) && GUILayout.Button(label == "API key" ? "Get a key…" : "Get one…", EditorStyles.linkLabel)) Application.OpenURL(url);
            }
        }
    }
}
