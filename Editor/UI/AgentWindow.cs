using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.UI
{
    /// <summary>The chat window: Window > AI Agent.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class AgentWindow : EditorWindow
    {
        static string StyleSheetPath => AgentPackage.AssetPath + "/Editor/UI/AgentWindow.uss";
        const string GalleryPref = "Sonsuzdongu.AIAgent.ShowGallery";

        [MenuItem("Window/AI Agent %#j")]
        public static void Open() => Open(false);

        /// <param name="dockByInspector">Dock it as a tab next to the Inspector (the first time after installing).</param>
        public static void Open(bool dockByInspector)
        {
            var inspector = dockByInspector ? Type.GetType("UnityEditor.InspectorWindow,UnityEditor") : null;
            var window = inspector != null ? GetWindow<AgentWindow>(inspector) : GetWindow<AgentWindow>();
            window.titleContent = new GUIContent("AI Agent", EditorGUIUtility.IconContent("d_console.infoicon.sml").image);
            window.minSize = new Vector2(340, 320);
            window.Show();
        }

        static bool Dark => EditorGUIUtility.isProSkin;
        static string CodeColor => Dark ? "#9CDCFE" : "#1F4E9E";

        static readonly string[] Examples =
        {
            "Make a 20×20 m floor and put 10 randomly colored cubes on it",
            "Add a Rigidbody to the selected objects and drop them from 5 m",
            "Write a script that slowly rotates the selected object and attach it",
            "Generate a 3D model of a wooden treasure chest",
        };

        ScrollView messages;
        VisualElement liveArea;
        VisualElement approvalPanel;
        VisualElement keyPanel;
        VisualElement attachmentRow;
        VisualElement queueRow;
        Button modelButton;
        const string KeyDraftText = "Sonsuzdongu.AIAgent.DraftText";
        const string KeyDraftImages = "Sonsuzdongu.AIAgent.DraftImages";
        const string DefaultPlaceholder = "Ask the agent…   Enter sends, Shift+Enter adds a line, + or drag to add images";
        const string BusyPlaceholder = "The agent is working: write the next message, Enter puts it in the queue";
        ScrollView gallery;
        Label statusLabel;
        Label statusMeta;
        Label chatCostLabel;
        Label projectCostLabel;
        Button continueButton;
        Button retryButton;
        Button sendButton;
        TextField input;
        ToolbarMenu chatMenu;
        VisualElement questionPanel;
        VisualElement editRow;
        Label editLabel;
        TextField editField;
        Action<string> editCommit;
        ToolbarToggle galleryToggle;

        readonly List<ImageAttachment> attachments = new List<ImageAttachment>();
        readonly Dictionary<string, Texture2D> imageCache = new Dictionary<string, Texture2D>();
        bool liveDirty, rebuildPending, galleryDirty = true;
        bool followBottom = true, wasBusy, ignoreScroll;
        int dotFrame;
        int galleryCount = -1;

        void OnEnable()
        {
            AgentRunner.Changed += OnChanged;
            AgentRunner.LiveChanged += OnLiveChanged;
            AgentSettings.Changed += OnChanged;
            EditorApplication.projectChanged += OnProjectChanged;
        }

        void OnDisable()
        {
            AgentRunner.Changed -= OnChanged;
            AgentRunner.LiveChanged -= OnLiveChanged;
            AgentSettings.Changed -= OnChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            foreach (var texture in imageCache.Values) if (texture != null) DestroyImmediate(texture);
            imageCache.Clear();
        }

        void OnChanged() => rebuildPending = true;
        void OnLiveChanged() => liveDirty = true;
        void OnProjectChanged() => galleryDirty = true;

        // ── Layout ──────────────────────────────────────────────────────────────────────

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.AddToClassList("agent-root");
            root.AddToClassList(Dark ? "dark" : "light");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (sheet != null) root.styleSheets.Add(sheet);

            root.Add(BuildHeader());
            root.Add(BuildEditRow());
            keyPanel = BuildKeyPanel();
            root.Add(keyPanel);

            messages = new ScrollView(ScrollViewMode.Vertical);
            messages.AddToClassList("messages");
            messages.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => OnContentResized());
            messages.verticalScroller.valueChanged += _ =>
            {
                if (!ignoreScroll) followBottom = IsAtBottom();
            };
            root.Add(messages);
            liveArea = new VisualElement();

            approvalPanel = new VisualElement();
            approvalPanel.AddToClassList("approval");
            root.Add(approvalPanel);
            questionPanel = new VisualElement();
            questionPanel.AddToClassList("question");
            root.Add(questionPanel);

            gallery = new ScrollView(ScrollViewMode.Horizontal);
            gallery.AddToClassList("gallery");
            root.Add(gallery);

            var statusRow = new VisualElement();
            statusRow.AddToClassList("status-row");
            statusLabel = new Label();
            statusLabel.AddToClassList("status-label");
            continueButton = new Button(AgentRunner.Continue) { text = "Continue" };
            retryButton = new Button(AgentRunner.Retry) { text = "Retry", tooltip = "Send the conversation again." };
            continueButton.AddToClassList("status-button");
            retryButton.AddToClassList("status-button");
            statusMeta = new Label();
            statusMeta.AddToClassList("status-meta");
            statusRow.Add(statusLabel);
            statusRow.Add(statusMeta);
            statusRow.Add(retryButton);
            statusRow.Add(continueButton);
            root.Add(statusRow);

            queueRow = new VisualElement();
            queueRow.AddToClassList("queue");
            root.Add(queueRow);

            attachmentRow = new VisualElement();
            attachmentRow.AddToClassList("attachments");
            root.Add(attachmentRow);

            var inputRow = new VisualElement();
            inputRow.AddToClassList("input-row");
            input = new TextField { multiline = true };
            input.AddToClassList("input");
            input.textEdition.placeholder = DefaultPlaceholder;
            input.RegisterCallback<KeyDownEvent>(OnInputKey, TrickleDown.TrickleDown);
            // What is typed survives script reloads (the agent's own compiles rebuild this window).
            input.SetValueWithoutNotify(SessionState.GetString(KeyDraftText, ""));
            input.RegisterValueChangedCallback(e => SessionState.SetString(KeyDraftText, e.newValue ?? ""));
            try
            {
                var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<List<ImageAttachment>>(SessionState.GetString(KeyDraftImages, "[]"));
                if (saved != null) attachments.AddRange(saved);
            }
            catch (Newtonsoft.Json.JsonException) { /* start without them */ }
            RebuildAttachments();
            sendButton = new Button(OnSendOrStop) { text = "Send" };
            sendButton.AddToClassList("send");
            var attach = new Button(ShowAttachMenu) { text = "+", tooltip = "Add images: a reference for a 3D model, views of one object (front, left, back, right), a screenshot to discuss…" };
            attach.AddToClassList("attach");
            inputRow.Add(attach);
            inputRow.Add(input);
            inputRow.Add(sendButton);
            root.Add(inputRow);


            root.RegisterCallback<DragUpdatedEvent>(OnDragUpdated);
            root.RegisterCallback<DragPerformEvent>(OnDragPerform);

            root.schedule.Execute(Tick).Every(80);
            wasBusy = AgentRunner.IsBusy;
            Rebuild();
            RebuildGallery();
        }

        /// <summary>
        /// Two rows: the chat (title menu with New chat inside, Undo, settings), then what it cost (this chat, the whole project) and the
        /// Assets strip toggle. Model and effort live in Preferences › AI Agent.
        /// </summary>
        VisualElement BuildHeader()
        {
            var header = new VisualElement();
            header.AddToClassList("header");

            var top = new Toolbar();
            top.AddToClassList("header-top");
            chatMenu = new ToolbarMenu { tooltip = "Chats of this project (kept in AIAgent/Chats, shared with the project)" };
            chatMenu.AddToClassList("chat-menu");
            top.Add(chatMenu);
            // The model this chat talks to; the list is the pool kept in Preferences › AI Agent › Chat models.
            modelButton = new ToolbarButton(ShowModelMenu) { tooltip = "The model this chat uses (each chat has its own). The list is the models you keep in Preferences › AI Agent › Chat models." };
            modelButton.AddToClassList("model-menu");
            top.Add(modelButton);
            top.Add(new ToolbarButton(() => Undo.PerformUndo())
            {
                text = "Undo",
                tooltip = "Undo the last step: the whole last request if you have not changed anything since (same as Ctrl/Cmd+Z).",
            });
            var settings = new ToolbarButton(OpenSettings) { tooltip = "Settings: API keys, models, services, MCP servers, this project's settings, rules, scene quality, memory, sandbox and approvals" };
            var icon = EditorGUIUtility.IconContent(Dark ? "d__Popup" : "_Popup").image as Texture2D;
            if (icon != null) settings.iconImage = Background.FromTexture2D(icon);
            else settings.text = "Settings";
            top.Add(settings);
            header.Add(top);

            var info = new VisualElement();
            info.AddToClassList("header-info");
            Label Key(string text) { var l = new Label(text); l.AddToClassList("cost-key"); return l; }
            info.Add(Key("This chat"));
            chatCostLabel = new Label();
            chatCostLabel.AddToClassList("cost-value");
            info.Add(chatCostLabel);
            info.Add(Key("Project"));
            projectCostLabel = new Label();
            projectCostLabel.AddToClassList("cost-value");
            info.Add(projectCostLabel);
            info.Add(new VisualElement { style = { flexGrow = 1 } });
            galleryToggle = new ToolbarToggle { text = "Assets", tooltip = "Show the models and sounds you generated; drag them into the Scene or onto objects.", value = EditorPrefs.GetBool(GalleryPref, true) };
            galleryToggle.AddToClassList("gallery-toggle");
            galleryToggle.RegisterValueChangedCallback(e =>
            {
                EditorPrefs.SetBool(GalleryPref, e.newValue);
                RebuildGallery();
            });
            info.Add(galleryToggle);
            header.Add(info);
            return header;
        }

        /// <summary>New chat: at the top level, in one of the groups (nested by department), or in a new group.</summary>
        void FillNewChatMenu(DropdownMenu menu, string prefix, List<ChatInfo> chats)
        {
            bool busy = AgentRunner.IsBusy;
            DropdownMenuAction.Status Enabled() => busy ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
            menu.AppendAction(prefix + "At the top level (no group)", _ => NewChat(null), _ => Enabled());
            var groups = chats.Select(c => c.Group).Where(g => !string.IsNullOrWhiteSpace(g) && g != AgentSession.ArchivedGroup).Distinct().OrderBy(g => g).ToList();
            if (groups.Count > 0) menu.AppendSeparator(prefix);
            foreach (var group in groups)
            {
                var g = group;
                menu.AppendAction(prefix + "In group/" + g.Replace("/", "∕").Replace(" · ", "/"), _ => NewChat(g), _ => Enabled());
            }
            menu.AppendSeparator(prefix);
            menu.AppendAction(prefix + "In a new group…", _ => StartEdit("New group", "", name =>
            {
                if (!string.IsNullOrWhiteSpace(name)) NewChat(name);
            }), _ => Enabled());
        }

        void UpdateCosts(AgentSession session)
        {
            var model = ModelProviders.Describe(session.Provider, session.Model);
            var chat = session.CostUsd + session.ToolCostUsd;
            var fal = Math.Max(0, session.ToolCostUsd - session.ElevenLabsCostUsd);
            chatCostLabel.text = "≈ " + ProjectCosts.Money(chat);
            chatCostLabel.tooltip = $"This chat, at list prices:\nAI model ${session.CostUsd:0.000}" +
                                    (fal > 0 ? $"\nfal.ai ${fal:0.00}" : "") +
                                    (session.ElevenLabsCredits > 0 ? $"\nElevenLabs ≈ ${session.ElevenLabsCostUsd:0.00} ({session.ElevenLabsCredits:N0} credits)" : "") +
                                    (session.TripoCredits > 0 ? $"\nTripo Studio ≈ {session.TripoCredits:N0} credits (your plan)" : "") +
                                    $"\nTokens: input {session.InputTokens:N0}, output {session.OutputTokens:N0}, cache read {session.CacheReadTokens:N0}, cache write {session.CacheWriteTokens:N0}." +
                                    $"\nModel {model} (change it in the header).";
            var totals = ProjectCosts.Compute(session);
            projectCostLabel.text = "≈ " + ProjectCosts.Money(totals.Total);
            var groups = totals.ByGroup.Where(kv => kv.Value > 0.005).OrderByDescending(kv => kv.Value).Take(8)
                .Select(kv => $"  {kv.Key}: ${kv.Value:0.00}");
            projectCostLabel.tooltip = $"Everything this project has spent, all chats ({totals.Chats}" +
                                       (totals.Archived > 0 ? $", {totals.Archived} archived" : "") +
                                       (totals.Deleted > 0 ? $", plus {totals.Deleted} deleted on this computer" : "") + "):" +
                                       $"\nAI models ${totals.Claude:0.00}\nfal.ai ${totals.Fal:0.00}" +
                                       $"\nElevenLabs ≈ ${totals.ElevenLabsUsd:0.00} ({totals.ElevenLabsCredits:N0} credits at ${AgentSettings.ElevenLabsUsdPer1kCredits:0.###} per 1,000; set your plan's rate in Settings)" +
                                       (totals.TripoCredits > 0 ? $"\nTripo Studio ≈ {totals.TripoCredits:N0} credits (your plan; not in the dollar total)" : "") +
                                       (groups.Any() ? "\nBy group:\n" + string.Join("\n", groups) : "");
        }

        static void OpenSettings() => SettingsService.OpenUserPreferences("Preferences/AI Agent");

        void NewChat(string group)
        {
            AgentRunner.NewChat(group);
            attachments.Clear();
            RebuildAttachments();
            followBottom = true;
        }

        void RebuildChatMenu()
        {
            var session = AgentRunner.Session;
            var title = string.IsNullOrEmpty(session.Title) ? "New chat" : session.Title;
            // A lead chat's title already starts with its group ("Art · Characters: lead").
            var prefix = string.IsNullOrEmpty(session.Group) || title.StartsWith(session.Group) ? "" : session.Group + " › ";
            chatMenu.text = prefix + (title.Length > 32 ? title.Substring(0, 31) + "…" : title);
            var menu = chatMenu.menu;
            menu.ClearItems();
            bool busy = AgentRunner.IsBusy;
            DropdownMenuAction.Status Enabled(bool on) => on ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;
            var chats = AgentSession.List();
            FillNewChatMenu(menu, "New chat/", chats);
            menu.AppendSeparator();
            if (!chats.Any(c => c.Id == session.Id)) chats.Insert(0, new ChatInfo { Id = session.Id, Title = session.Title, Group = session.Group, UpdatedUtc = DateTime.UtcNow });
            // Top-level chats first, then the groups by name, Archived last.
            foreach (var chat in chats.OrderBy(c => string.IsNullOrEmpty(c.Group) ? 0 : c.Group == AgentSession.ArchivedGroup ? 2 : 1)
                         .ThenBy(c => c.Group).ThenByDescending(c => c.UpdatedUtc).Take(120))
            {
                var id = chat.Id;
                var name = (string.IsNullOrEmpty(chat.Title) ? "New chat" : chat.Title).Replace("/", "∕");
                if (name.Length > 48) name = name.Substring(0, 47) + "…";
                name += $"   ·  {chat.UpdatedUtc.ToLocalTime():d MMM HH:mm}";
                // "Art · Characters" nests under Art in the menu.
                var path = string.IsNullOrEmpty(chat.Group) ? name : chat.Group.Replace("/", "∕").Replace(" · ", "/") + "/" + name;
                menu.AppendAction(path, _ => { AgentRunner.SwitchChat(id); followBottom = true; },
                    _ => id == session.Id ? DropdownMenuAction.Status.Checked : Enabled(!busy));
            }
            menu.AppendSeparator();
            menu.AppendAction("Rename this chat…", _ => StartEdit("Chat name", session.Title ?? "", AgentRunner.RenameChat));
            menu.AppendAction("Move to group…", _ => StartEdit("Group (empty for none)", session.Group ?? "", AgentRunner.SetChatGroup));
            if (session.Group == AgentSession.ArchivedGroup)
            {
                menu.AppendAction(string.IsNullOrEmpty(session.ArchivedFrom) ? "Restore from archive" : $"Restore to {session.ArchivedFrom.Replace("/", "∕")}",
                    _ => AgentRunner.RestoreChat(), _ => Enabled(!busy));
                menu.AppendAction("Delete permanently…", _ =>
                {
                    if (EditorUtility.DisplayDialog("Delete chat", $"Delete \"{session.Title ?? "New chat"}\" from the project for everyone? A copy stays on this computer in Library/AIAgent/DeletedChats.", "Delete", "Cancel"))
                        AgentRunner.DeleteChat();
                }, _ => Enabled(!busy));
            }
            else
                menu.AppendAction("Archive this chat", _ => AgentRunner.ArchiveChat(), _ => Enabled(!busy && session.Messages.Count > 0));
            menu.AppendSeparator();
            menu.AppendAction("Project settings and rules…", _ => AgentProjectSettings.Open("Project"));
            menu.AppendAction("Scene quality…", _ => AgentProjectSettings.Open("Scene quality"));
            menu.AppendAction("Project memory…", _ => AgentProjectSettings.Open("Memory"));
            menu.AppendAction("Tool permissions…", _ => AgentProjectSettings.Open("Safety"));
            menu.AppendAction("Show chats folder", _ =>
            {
                Directory.CreateDirectory(AgentSession.ChatsFolder);
                EditorUtility.RevealInFinder(Path.GetFullPath(AgentSession.ChatsFolder));
            });
        }

        VisualElement BuildEditRow()
        {
            editRow = new VisualElement();
            editRow.AddToClassList("edit-row");
            editLabel = new Label();
            editLabel.AddToClassList("edit-label");
            editField = new TextField();
            editField.AddToClassList("edit-field");
            editField.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { CommitEdit(); e.StopImmediatePropagation(); }
                else if (e.keyCode == KeyCode.Escape) { editRow.style.display = DisplayStyle.None; e.StopImmediatePropagation(); }
            }, TrickleDown.TrickleDown);
            editRow.Add(editLabel);
            editRow.Add(editField);
            editRow.Add(new Button(CommitEdit) { text = "Save" });
            editRow.Add(new Button(() => editRow.style.display = DisplayStyle.None) { text = "Cancel" });
            editRow.style.display = DisplayStyle.None;
            return editRow;
        }

        void StartEdit(string label, string value, Action<string> commit)
        {
            editLabel.text = label;
            editField.value = value;
            editCommit = commit;
            editRow.style.display = DisplayStyle.Flex;
            editField.schedule.Execute(() => { editField.Focus(); editField.SelectAll(); }).StartingIn(30);
        }

        void CommitEdit()
        {
            editRow.style.display = DisplayStyle.None;
            editCommit?.Invoke(editField.value);
        }

        VisualElement BuildKeyPanel()
        {
            var panel = new VisualElement();
            panel.AddToClassList("key-panel");
            var text = new Label("Paste your Anthropic API key to start. It is stored only on this computer (Unity EditorPrefs), never in the project, and usage is billed to your Anthropic account.");
            text.AddToClassList("key-text");
            panel.Add(text);
            var row = new VisualElement();
            row.AddToClassList("key-row");
            var field = new TextField { isPasswordField = true };
            field.AddToClassList("key-field");
            field.textEdition.placeholder = "sk-ant-…";
            row.Add(field);
            row.Add(new Button(() =>
            {
                if (string.IsNullOrWhiteSpace(field.value)) return;
                AgentSettings.SetApiKey(AgentSettings.AnthropicProvider, field.value);
                field.value = "";
            }) { text = "Save" });
            row.Add(new Button(() => Application.OpenURL("https://console.anthropic.com/settings/keys")) { text = "Get a key" });
            panel.Add(row);
            return panel;
        }

        // ── Updates ─────────────────────────────────────────────────────────────────────

        void Tick()
        {
            bool busy = AgentRunner.IsBusy;
            if (wasBusy && !busy) followBottom = true; // a finished request always ends at the bottom
            wasBusy = busy;

            if (rebuildPending)
            {
                rebuildPending = false;
                Rebuild();
            }
            else if (liveDirty)
            {
                liveDirty = false;
                RenderLive();
            }
            if (galleryDirty)
            {
                galleryDirty = false;
                RebuildGallery();
            }
            dotFrame++;
            if (AgentRunner.Live != null && dotFrame % 4 == 0) RenderLive();
            UpdateStatus();
            if (followBottom) ScrollToEnd();
        }

        void Rebuild()
        {
            if (messages == null) return;
            var session = AgentRunner.Session;

            // The Anthropic key banner, only for a chat on Claude that cannot run (not through a gateway holding the key).
            var chatProvider = ModelProviders.Resolve(session.Provider, session.Model).provider;
            keyPanel.style.display = chatProvider.Kind == ProviderKind.Anthropic && !ModelProviders.Ready(chatProvider) ? DisplayStyle.Flex : DisplayStyle.None;
            RebuildChatMenu();
            RebuildQueue();
            if (!string.IsNullOrEmpty(session.Draft) && session.Messages.Count == 0 && string.IsNullOrWhiteSpace(input.value))
            {
                input.value = session.Draft;
                session.Draft = null;
                session.Save();
            }
            UpdateCosts(session);

            var results = new Dictionary<string, JObject>();
            foreach (var message in session.Messages.Where(m => m.Value<string>("role") == "user"))
                if (message["content"] is JArray blocks)
                    foreach (var block in blocks.OfType<JObject>().Where(b => b.Value<string>("type") == "tool_result"))
                        results[block.Value<string>("tool_use_id")] = block;
            if (session.Pending != null)
                foreach (var block in session.Pending.ToolResults.OfType<JObject>())
                    results[block.Value<string>("tool_use_id")] = block;
            foreach (var pair in AgentRunner.ResultsInProgress) results[pair.Key] = pair.Value;

            ignoreScroll = true;
            messages.Clear();
            if (session.Messages.Count == 0 && session.Notices.Count == 0) messages.Add(BuildWelcome());
            ActivityGroup group = null;
            for (int i = 0; i <= session.Messages.Count; i++)
            {
                foreach (var notice in session.Notices.Where(n => n.AfterMessage == i))
                {
                    FlushGroup(ref group);
                    messages.Add(BuildNotice(notice));
                }
                if (i == session.Messages.Count) break;
                var message = session.Messages[i];
                if (message.Value<string>("role") == "user")
                {
                    var bubble = BuildUserMessage(message, i);
                    if (bubble == null) continue; // only tool results: part of the work
                    FlushGroup(ref group);
                    messages.Add(bubble);
                }
                else AddAssistantMessage(message, i, results, ref group);
            }
            FlushGroup(ref group, AgentRunner.IsBusy);
            messages.Add(liveArea);
            ignoreScroll = false;
            RenderLive();
            RenderApproval();
            RenderQuestion();
            UpdateStatus();
        }

        static readonly (string label, string tooltip)[] GameKinds =
        {
            ("3D action-adventure", "Third-person hero, exploration, combat"),
            ("Mobile casual / puzzle", "Short sessions, touch controls"),
            ("First-person horror", "Atmosphere, light and sound, chases"),
            ("Top-down shooter", "Twin-stick or tap-to-shoot, waves"),
            ("Racing / driving", "Vehicles, tracks or open roads"),
            ("2D platformer", "Jumps, levels, collectibles"),
            ("Simulation / tycoon", "Build, manage, grow"),
            ("Multiplayer party game", "Friends together, short rounds"),
        };

        VisualElement BuildWelcome()
        {
            var box = new VisualElement();
            box.AddToClassList("welcome");
            var overview = ProjectMemoryOverview();
            if (overview == null)
            {
                var title = new Label("What kind of game do you want to make?");
                title.AddToClassList("welcome-title");
                box.Add(title);
                var text = new Label("Pick one to start: the agent asks a few questions (platforms, devices, style, scope), writes the plan into the project memory and sets up the first tasks. Or just tell it what to change.");
                text.AddToClassList("welcome-text");
                box.Add(text);
                var grid = new VisualElement();
                grid.AddToClassList("kind-grid");
                foreach (var (label, tooltip) in GameKinds)
                {
                    var kind = label;
                    var button = new Button(() => StartKickoff($"I want to make a {kind.ToLowerInvariant()} game. Let's plan it.")) { text = label, tooltip = tooltip };
                    button.AddToClassList("kind");
                    grid.Add(button);
                }
                var other = new Button(() =>
                {
                    input.value = "I want to make a game where ";
                    input.Focus();
                    input.SelectRange(input.value.Length, input.value.Length);
                }) { text = "Something else…", tooltip = "Describe your idea; the agent will ask the rest." };
                other.AddToClassList("kind");
                grid.Add(other);
                box.Add(grid);
                var more = new Label("Or try: " + Examples[0]);
                more.AddToClassList("welcome-text");
                box.Add(more);
                return box;
            }

            var heading = new Label("What's next?");
            heading.AddToClassList("welcome-title");
            box.Add(heading);
            var summary = new Label(overview.Length > 280 ? overview.Substring(0, 280) + "…" : overview);
            summary.AddToClassList("welcome-text");
            box.Add(summary);
            var spent = ProjectCosts.Compute(AgentRunner.Session);
            if (spent.Total > 0.005)
            {
                var line = new Label($"Spent on this project so far: ≈ {ProjectCosts.Money(spent.Total)}  (AI models {ProjectCosts.Money(spent.Claude)} · fal.ai {ProjectCosts.Money(spent.Fal)} · ElevenLabs ≈ {ProjectCosts.Money(spent.ElevenLabsUsd)}, {spent.ElevenLabsCredits:N0} credits)");
                line.AddToClassList("welcome-text");
                box.Add(line);
            }
            var areas = AgentSession.List().Where(c => !string.IsNullOrWhiteSpace(c.Group) && c.Group != AgentSession.ArchivedGroup)
                .GroupBy(c => c.Group).OrderBy(g => g.Min(c => c.CreatedUtc)).ToList();
            if (areas.Count > 0)
            {
                var areasTitle = new Label("Studio");
                areasTitle.AddToClassList("welcome-subtitle");
                box.Add(areasTitle);
                var grid = new VisualElement();
                grid.AddToClassList("kind-grid");
                foreach (var area in areas)
                {
                    var lead = area.FirstOrDefault(c => c.Title != null && c.Title.EndsWith(": lead")) ?? area.OrderBy(c => c.CreatedUtc).First();
                    var count = area.Count();
                    var button = new Button(() => { if (!AgentRunner.IsBusy) AgentRunner.SwitchChat(lead.Id); })
                    {
                        text = $"{area.Key}  ·  {count} chat{(count == 1 ? "" : "s")}",
                        tooltip = $"Open “{lead.Title}”. All chats of the group are in the Chats menu, under its department.",
                    };
                    button.AddToClassList("kind");
                    if (area.Key == AgentRunner.Session.Group) button.AddToClassList("current-area");
                    grid.Add(button);
                }
                box.Add(grid);
            }
            foreach (var item in ProjectMemoryOpenItems().Take(4).Concat(Examples.Take(2)))
            {
                var e = item;
                var button = new Button(() => { input.value = e; input.Focus(); }) { text = e };
                button.AddToClassList("example");
                box.Add(button);
            }
            return box;
        }

        void StartKickoff(string text)
        {
            if (AgentRunner.IsBusy) return;
            followBottom = true;
            AgentRunner.Send(text, null, "game-kickoff");
        }

        static string ProjectMemoryOverview()
        {
            var overview = ProjectDocs.LoadMemory().Overview.Trim();
            return overview.Length == 0 || overview.StartsWith("(not written") ? null : overview;
        }

        static IEnumerable<string> ProjectMemoryOpenItems() =>
            ProjectDocs.LoadMemory().OpenItems.Where(i => !i.Done).Select(i => "Continue: " + i.Text);

        /// <summary>Thinking, searches and tool steps between two visible messages, shown as one collapsed line.</summary>
        sealed class ActivityGroup
        {
            public string Key;
            public readonly List<VisualElement> Items = new List<VisualElement>();
            public int Thoughts, Searches, Steps, Failed;
        }

        readonly HashSet<string> expandedGroups = new HashSet<string>();
        bool liveExpanded;

        static ActivityGroup Group(ref ActivityGroup group, string key) => group ?? (group = new ActivityGroup { Key = key });

        void FlushGroup(ref ActivityGroup group, bool working = false)
        {
            if (group == null) return;
            var g = group;
            group = null;
            if (g.Items.Count == 0) return;
            var parts = new List<string>();
            if (g.Thoughts > 0) parts.Add("thinking");
            if (g.Searches > 0) parts.Add($"{g.Searches} web search{(g.Searches == 1 ? "" : "es")}");
            if (g.Steps > 0) parts.Add($"{g.Steps} step{(g.Steps == 1 ? "" : "s")}");
            var header = (working ? "Working" : "Worked") + (parts.Count > 0 ? ": " + string.Join(", ", parts) : "");
            if (g.Failed > 0) header += $"  ·  ✗ {g.Failed} failed";
            var foldout = new Foldout { text = header, value = expandedGroups.Contains(g.Key) };
            foldout.AddToClassList("activity");
            if (g.Failed > 0) foldout.AddToClassList("activity-failed");
            foldout.RegisterValueChangedCallback(e =>
            {
                if (e.target != foldout) return; // a step's own foldout inside
                if (e.newValue) expandedGroups.Add(g.Key);
                else expandedGroups.Remove(g.Key);
            });
            foreach (var item in g.Items) foldout.Add(item);
            messages.Add(foldout);
        }

        VisualElement BuildUserMessage(JObject message, int index)
        {
            var bubble = new VisualElement();
            bubble.AddToClassList("user-bubble");
            if (message["content"] is JArray blocks)
            {
                int n = 0;
                foreach (var block in blocks.OfType<JObject>())
                {
                    var type = block.Value<string>("type");
                    if (type == "text")
                    {
                        var text = block.Value<string>("text") ?? "";
                        if (text.StartsWith("<editor_context>") || text.StartsWith("<project_memory>") || text.StartsWith("<skill_hint>") || text.StartsWith("<chat_info>") || text.StartsWith("<attachments>")) continue;
                        bubble.Add(TextLabel(MarkdownLite.Escape(text), "user-text"));
                    }
                    else if (type == "image")
                    {
                        var image = ImageElement(block, $"user{index}-{n++}", 300);
                        if (image != null)
                        {
                            image.AddToClassList("user-image");
                            bubble.Add(image);
                        }
                    }
                }
            }
            else if (message["content"]?.Type == JTokenType.String)
            {
                bubble.Add(TextLabel(MarkdownLite.Escape(message.Value<string>("content")), "user-text"));
            }
            return bubble.childCount > 0 ? bubble : null;
        }

        void AddAssistantMessage(JObject message, int index, Dictionary<string, JObject> results, ref ActivityGroup group)
        {
            if (!(message["content"] is JArray blocks)) return;
            int b = 0;
            foreach (var block in blocks.OfType<JObject>())
            {
                var key = $"{index}:{b++}";
                switch (block.Value<string>("type"))
                {
                    case "text":
                        FlushGroup(ref group);
                        AddProse(messages, block.Value<string>("text"));
                        break;
                    case "thinking":
                    {
                        var thinking = block.Value<string>("thinking");
                        if (string.IsNullOrWhiteSpace(thinking)) break;
                        var g = Group(ref group, key);
                        g.Thoughts++;
                        g.Items.Add(TextLabel(MarkdownLite.Escape(thinking.Trim()), "thinking-text"));
                        break;
                    }
                    case "tool_use":
                    {
                        results.TryGetValue(block.Value<string>("id"), out var result);
                        var g = Group(ref group, key);
                        g.Steps++;
                        if (result != null && result.Value<bool?>("is_error") == true) g.Failed++;
                        g.Items.Add(BuildToolCall(block, result));
                        var card = block.Value<string>("name") == "ask_user" ? BuildAnswerCard(block, result) : BuildAssetCard(block, result);
                        if (card != null)
                        {
                            FlushGroup(ref group);
                            messages.Add(card);
                        }
                        break;
                    }
                    case "server_tool_use":
                    {
                        var g = Group(ref group, key);
                        g.Searches++;
                        var query = block["input"]?.Value<string>("query");
                        var label = new Label($"⌕  {(string.IsNullOrEmpty(query) ? block.Value<string>("name") : query)}");
                        label.AddToClassList("activity-line");
                        g.Items.Add(label);
                        break;
                    }
                    case "web_search_tool_result":
                    {
                        if (block["content"] is JArray hits && hits.Count > 0)
                        {
                            var g = Group(ref group, key);
                            var titles = hits.OfType<JObject>().Select(h => h.Value<string>("title")).Where(t => !string.IsNullOrEmpty(t)).Take(5);
                            var label = new Label("    " + string.Join("  ·  ", titles));
                            label.AddToClassList("activity-detail");
                            g.Items.Add(label);
                        }
                        break;
                    }
                    case "fallback":
                    {
                        var g = Group(ref group, key);
                        var label = new Label($"Continued on {block["to"]?.Value<string>("model")} after {block["from"]?.Value<string>("model")} declined.");
                        label.AddToClassList("activity-line");
                        g.Items.Add(label);
                        break;
                    }
                }
            }
        }

        /// <summary>An answered ask_user, kept in view: what was asked and what the user picked.</summary>
        static VisualElement BuildAnswerCard(JObject use, JObject result)
        {
            if (result == null) return null;
            var text = result["content"] is JArray parts
                ? string.Join("\n", parts.OfType<JObject>().Where(b => b.Value<string>("type") == "text").Select(b => b.Value<string>("text")))
                : result.Value<string>("content") ?? "";
            var input = use["input"] as JObject ?? new JObject();
            var questions = (input["questions"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            string Clean(string answer) => (answer ?? "").Replace(" (Recommended)", "").Trim();

            var rows = new List<(string question, string answer)>();
            if (text.StartsWith("The user answered:"))
            {
                var lines = text.Substring("The user answered:".Length).Split('\n').Where(l => l.Contains(":")).ToList();
                foreach (var line in lines)
                {
                    var cut = line.IndexOf(':');
                    var header = line.Substring(0, cut).Trim();
                    var q = questions.FirstOrDefault(x => x.Value<string>("header") == header || x.Value<string>("question") == header);
                    rows.Add((q?.Value<string>("question") ?? header, Clean(line.Substring(cut + 1))));
                }
            }
            else if (text.StartsWith("The user chose:"))
                rows.Add((input.Value<string>("question") ?? questions.FirstOrDefault()?.Value<string>("question") ?? "", Clean(text.Substring("The user chose:".Length))));
            else if (text.StartsWith("The user answered in their own words:"))
                rows.Add((input.Value<string>("question") ?? questions.FirstOrDefault()?.Value<string>("question") ?? "", Clean(text.Substring("The user answered in their own words:".Length))));
            else return null;

            var card = new VisualElement();
            card.AddToClassList("answer-card");
            var title = new Label(rows.Count > 1 ? "You were asked, you answered:" : "You were asked:");
            title.AddToClassList("answer-title");
            card.Add(title);
            foreach (var (question, answer) in rows)
            {
                var row = new VisualElement();
                row.AddToClassList("answer-row");
                var q = new Label(question);
                q.AddToClassList("answer-question");
                var a = new Label("→ " + (answer.Length > 0 ? answer : "(no answer)"));
                a.AddToClassList("answer-text");
                row.Add(q);
                row.Add(a);
                card.Add(row);
            }
            return card;
        }

        /// <summary>Prose as rich text, ``` blocks as code boxes.</summary>
        static void AddProse(VisualElement parent, string markdown)
        {
            foreach (var (code, text) in MarkdownLite.Segments(markdown))
                parent.Add(code ? CodeBox(text) : TextLabel(MarkdownLite.ToRichText(text, CodeColor), "assistant-text"));
        }

        VisualElement BuildToolCall(JObject use, JObject result)
        {
            var name = use.Value<string>("name");
            var toolInput = use["input"] as JObject ?? new JObject();
            var tool = ToolRegistry.Get(name);
            var summary = tool != null ? tool.Summarize(toolInput) : "";
            bool pending = result == null;
            bool error = result != null && result.Value<bool?>("is_error") == true;

            var foldout = new Foldout { text = $"{(pending ? "…" : error ? "✗" : "✓")}  {name}{(string.IsNullOrEmpty(summary) ? "" : "  ·  " + summary)}", value = false };
            foldout.AddToClassList("tool");
            foldout.AddToClassList(pending ? "tool-pending" : error ? "tool-error" : "tool-ok");
            foldout.tooltip = summary;

            string inputText = name == "execute_csharp" ? toolInput.Value<string>("code")
                : name == "write_file" ? toolInput.Value<string>("path") + "\n\n" + toolInput.Value<string>("content")
                : toolInput.ToString(Newtonsoft.Json.Formatting.Indented);
            foldout.Add(SectionLabel("Input"));
            foldout.Add(CodeBox(Clip(inputText, 8000)));

            if (result != null)
            {
                foldout.Add(SectionLabel("Result"));
                var content = result["content"];
                if (content is JArray parts)
                {
                    int n = 0;
                    foreach (var part in parts.OfType<JObject>())
                    {
                        if (part.Value<string>("type") == "text") foldout.Add(CodeBox(Clip(part.Value<string>("text"), 8000)));
                        else if (part.Value<string>("type") == "image")
                        {
                            var image = ImageElement(part, use.Value<string>("id") + "-" + n++, 360);
                            if (image != null) foldout.Add(image);
                        }
                    }
                }
                else foldout.Add(CodeBox(Clip(content?.ToString() ?? "", 8000)));
            }
            return foldout;
        }

        /// <summary>A card for a generated model: preview, place button, and draggable into the Scene.</summary>
        VisualElement BuildAssetCard(JObject use, JObject result)
        {
            if (result == null || result.Value<bool?>("is_error") == true) return null;
            var text = result["content"] is JArray parts
                ? string.Join("\n", parts.OfType<JObject>().Where(p => p.Value<string>("type") == "text").Select(p => p.Value<string>("text")))
                : result["content"]?.ToString() ?? "";
            var audioLine = text.Split('\n').FirstOrDefault(l => l.StartsWith("Audio asset: "));
            if (audioLine != null) return BuildAudioCard(audioLine.Substring("Audio asset: ".Length).Trim());
            var imageLine = text.Split('\n').FirstOrDefault(l => l.StartsWith("Image asset: "));
            if (imageLine != null) return BuildImageCard(imageLine.Substring("Image asset: ".Length).Trim());
            var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("Model asset: "));
            if (line == null) return null;
            var path = line.Substring("Model asset: ".Length).Trim();
            var asset = GeneratedAssets.LoadModel(path);

            var card = new VisualElement();
            card.AddToClassList("asset-card");
            var preview = PreviewFor(path, result, use.Value<string>("id"));
            var thumb = new Image { image = preview, scaleMode = ScaleMode.ScaleAndCrop };
            thumb.AddToClassList("asset-thumb");
            card.Add(thumb);

            var info = new VisualElement();
            info.AddToClassList("asset-info");
            var title = new Label(asset != null ? asset.name : Path.GetFileName(Path.GetDirectoryName(path)));
            title.AddToClassList("asset-title");
            info.Add(title);
            var hint = new Label(asset != null ? "Drag it into the Scene or Hierarchy, or place it where the Scene view is looking." : "The file is still importing or was removed: " + path);
            hint.AddToClassList("asset-hint");
            info.Add(hint);
            var buttons = new VisualElement();
            buttons.AddToClassList("asset-buttons");
            buttons.Add(new Button(() =>
            {
                var model = GeneratedAssets.LoadModel(path);
                if (model != null) GeneratedAssets.PlaceInScene(model);
            }) { text = "Place in scene" });
            buttons.Add(new Button(() =>
            {
                var model = AssetDatabase.LoadMainAssetAtPath(path);
                if (model != null) { Selection.activeObject = model; EditorGUIUtility.PingObject(model); }
            }) { text = "Show in Project" });
            info.Add(buttons);
            card.Add(info);
            MakeDraggable(card, () => GeneratedAssets.LoadModel(path));
            return card;
        }

        /// <summary>A card for a generated sound: waveform, play/stop, add to the selected object; drag it onto an object.</summary>
        VisualElement BuildAudioCard(string path)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            var card = new VisualElement();
            card.AddToClassList("asset-card");
            card.AddToClassList("audio-card");
            Texture wave = clip != null ? (Texture)AssetPreview.GetAssetPreview(clip) ?? AssetPreview.GetMiniThumbnail(clip) : null;
            if (UnityCompat.IsLoadingPreview(clip)) rebuildPending = true;
            var thumb = new Image { image = wave, scaleMode = ScaleMode.StretchToFill };
            thumb.AddToClassList("audio-wave");
            card.Add(thumb);

            var info = new VisualElement();
            info.AddToClassList("asset-info");
            var title = new Label(clip != null ? $"{clip.name}  ·  {clip.length:0.0} s" : Path.GetFileNameWithoutExtension(path));
            title.AddToClassList("asset-title");
            info.Add(title);
            var hint = new Label(clip != null ? "Drag it onto an object in the Hierarchy or Scene to add it as a sound source." : "The file is still importing or was removed: " + path);
            hint.AddToClassList("asset-hint");
            info.Add(hint);
            var buttons = new VisualElement();
            buttons.AddToClassList("asset-buttons");
            buttons.Add(new Button(() => AudioPreview.Play(AssetDatabase.LoadAssetAtPath<AudioClip>(path))) { text = "▶ Play" });
            buttons.Add(new Button(AudioPreview.Stop) { text = "■ Stop" });
            buttons.Add(new Button(() =>
            {
                var target = Selection.activeGameObject;
                var sound = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (target == null || !target.scene.IsValid() || sound == null)
                {
                    EditorUtility.DisplayDialog("Add sound", "Select an object in the Hierarchy first.", "OK");
                    return;
                }
                var source = Undo.AddComponent<AudioSource>(target);
                source.clip = sound;
                source.playOnAwake = false;
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(target.scene);
                EditorGUIUtility.PingObject(target);
            }) { text = "Add to selected object", tooltip = "Adds an AudioSource with this clip to the selected object (undoable)." });
            buttons.Add(new Button(() =>
            {
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset != null) { Selection.activeObject = asset; EditorGUIUtility.PingObject(asset); }
            }) { text = "Show in Project" });
            info.Add(buttons);
            card.Add(info);
            MakeDraggable(card, () => AssetDatabase.LoadAssetAtPath<AudioClip>(path));
            return card;
        }

        /// <summary>A card for a generated picture or material: preview, Show in Project, drag onto objects or UI.</summary>
        VisualElement BuildImageCard(string path)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            var card = new VisualElement();
            card.AddToClassList("asset-card");
            Texture preview = asset is Texture2D t ? t : asset != null ? (Texture)AssetPreview.GetAssetPreview(asset) ?? AssetPreview.GetMiniThumbnail(asset) : null;
            if (asset != null && !(asset is Texture2D) && UnityCompat.IsLoadingPreview(asset)) rebuildPending = true;
            var thumb = new Image { image = preview, scaleMode = ScaleMode.ScaleToFit };
            thumb.AddToClassList("asset-thumb");
            card.Add(thumb);
            var info = new VisualElement();
            info.AddToClassList("asset-info");
            var title = new Label(asset != null ? asset.name : Path.GetFileNameWithoutExtension(path));
            title.AddToClassList("asset-title");
            info.Add(title);
            var hint = new Label(asset is Material
                ? "Drag it onto an object in the Scene or Hierarchy to give it this material."
                : "Drag it into a UI Image, a SpriteRenderer or the Scene.");
            hint.AddToClassList("asset-hint");
            info.Add(hint);
            var buttons = new VisualElement();
            buttons.AddToClassList("asset-buttons");
            if (asset is Material)
                buttons.Add(new Button(() =>
                {
                    var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    var targets = Selection.gameObjects.Select(g => g.GetComponent<Renderer>()).Where(r => r != null).ToList();
                    if (material == null || targets.Count == 0) { EditorUtility.DisplayDialog("Apply material", "Select objects with a Renderer first.", "OK"); return; }
                    foreach (var r in targets) { Undo.RecordObject(r, "Apply material"); r.sharedMaterial = material; }
                }) { text = "Apply to selected", tooltip = "Puts this material on the selected objects (undoable)." });
            buttons.Add(new Button(() =>
            {
                var a = AssetDatabase.LoadMainAssetAtPath(path);
                if (a != null) { Selection.activeObject = a; EditorGUIUtility.PingObject(a); }
            }) { text = "Show in Project" });
            info.Add(buttons);
            card.Add(info);
            MakeDraggable(card, () => AssetDatabase.LoadMainAssetAtPath(path));
            return card;
        }

        Texture PreviewFor(string modelPath, JObject result, string key)
        {
            var folder = Path.GetDirectoryName(modelPath)?.Replace('\\', '/');
            foreach (var name in new[] { "preview.png", "preview.jpg", "preview.webp" })
            {
                var texture = folder == null ? null : AssetDatabase.LoadAssetAtPath<Texture2D>($"{folder}/{name}");
                if (texture != null) return texture;
            }
            if (result["content"] is JArray parts)
            {
                var image = parts.OfType<JObject>().FirstOrDefault(p => p.Value<string>("type") == "image");
                if (image != null && DecodeImage(image, key + "-card") is Texture2D decoded) return decoded;
            }
            var asset = AssetDatabase.LoadMainAssetAtPath(modelPath);
            return asset != null ? (Texture)AssetPreview.GetAssetPreview(asset) ?? AssetPreview.GetMiniThumbnail(asset) : null;
        }

        VisualElement BuildNotice(Notice notice)
        {
            if (notice.Kind == "usage")
            {
                var summary = new Label(notice.Text);
                summary.AddToClassList("run-summary");
                return summary;
            }
            var label = TextLabel(MarkdownLite.Escape(notice.Text), "notice");
            label.AddToClassList("notice-" + notice.Kind);
            return label;
        }

        void RenderLive()
        {
            liveArea.Clear();
            var live = AgentRunner.Live;
            if (live == null) return;
            // The answer streams in the open; thinking and tool preparation sit in one collapsed line.
            var details = new List<VisualElement>();
            string current = null;
            foreach (var block in live.Values)
            {
                switch (block.Type)
                {
                    case "text":
                        AddProse(liveArea, block.Text.ToString());
                        break;
                    case "thinking":
                        current = "Thinking";
                        if (block.Text.Length > 0) details.Add(TextLabel(MarkdownLite.Escape(Tail(block.Text.ToString(), 1200)), "thinking-text"));
                        break;
                    case "tool_use":
                        current = "Preparing " + block.ToolName;
                        details.Add(new Label($"{block.ToolName}  ({block.Text.Length:N0} characters of input)") { });
                        break;
                    case "server_tool_use":
                    {
                        current = "Searching the web";
                        var query = System.Text.RegularExpressions.Regex.Match(block.Text.ToString(), "\"query\"\\s*:\\s*\"([^\"]*)").Groups[1].Value;
                        details.Add(new Label("⌕  " + (query.Length > 0 ? query : "…")));
                        break;
                    }
                }
            }
            if (current == null) return;
            var foldout = new Foldout { text = current + new string('.', 1 + dotFrame / 4 % 3), value = liveExpanded };
            foldout.AddToClassList("activity");
            foldout.AddToClassList("activity-live");
            foldout.RegisterValueChangedCallback(e => { if (e.target == foldout) liveExpanded = e.newValue; });
            foreach (var d in details) foldout.Add(d);
            liveArea.Add(foldout);
        }

        void RenderApproval()
        {
            approvalPanel.Clear();
            var request = AgentRunner.PendingApproval;
            approvalPanel.style.display = request == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (request == null) return;

            var title = new Label($"Allow {request.ToolName}?");
            title.AddToClassList("approval-title");
            approvalPanel.Add(title);
            if (!string.IsNullOrEmpty(request.Summary))
            {
                var summary = new Label(request.Summary);
                summary.AddToClassList("approval-summary");
                approvalPanel.Add(summary);
            }
            var detail = new ScrollView();
            detail.AddToClassList("approval-detail");
            detail.Add(CodeBox(request.Detail));
            approvalPanel.Add(detail);
            var buttons = new VisualElement();
            buttons.AddToClassList("approval-buttons");
            var approve = new Button(() => AgentRunner.Resolve(ApprovalDecision.Allow)) { text = request.ApproveLabel };
            approve.AddToClassList("primary");
            buttons.Add(approve);
            if (request.CanAlwaysAllow)
                buttons.Add(new Button(() =>
                {
                    if (request.Paid && !EditorUtility.DisplayDialog("Always allow " + request.ToolName,
                            $"{request.ToolName} spends money or installs code. Always allow it in this project without asking? You can change this in the AI Agent settings (Safety tab).",
                            "Always allow", "Cancel")) return;
                    AgentRunner.Resolve(ApprovalDecision.AllowAlways);
                })
                {
                    text = "Always allow in this project",
                    tooltip = $"Never ask again for {request.ToolName} in this project (AI Agent settings › Safety).",
                });
            buttons.Add(new VisualElement { style = { flexGrow = 1 } });
            buttons.Add(new Button(() => AgentRunner.Resolve(ApprovalDecision.Deny)) { text = "Deny" });
            approvalPanel.Add(buttons);
        }

        QuestionRequest formRequest;
        readonly Dictionary<int, HashSet<string>> formPicks = new Dictionary<int, HashSet<string>>();
        readonly Dictionary<int, string> formOther = new Dictionary<int, string>();

        void RenderQuestion()
        {
            questionPanel.Clear();
            var request = AgentRunner.PendingQuestion;
            questionPanel.style.display = request == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (request == null) return;
            if (formRequest != request)
            {
                formRequest = request;
                formPicks.Clear();
                formOther.Clear();
            }

            if (!request.IsForm)
            {
                var item = request.Questions[0];
                var title = new Label(item.Question);
                title.AddToClassList("question-title");
                questionPanel.Add(title);
                var buttons = new VisualElement();
                buttons.AddToClassList("question-buttons");
                bool first = true;
                foreach (var (label, description) in item.Options)
                {
                    var answer = label;
                    var button = new Button(() => AgentRunner.Answer("The user chose: " + answer)) { text = label, tooltip = description };
                    button.AddToClassList("question-option");
                    if (first) button.AddToClassList("primary");
                    first = false;
                    buttons.Add(button);
                }
                questionPanel.Add(buttons);
                questionPanel.Add(OtherRow("…or type your own answer", text => AgentRunner.Answer("The user answered in their own words: " + text), null));
                return;
            }

            for (int q = 0; q < request.Questions.Count; q++)
            {
                var index = q;
                var item = request.Questions[q];
                if (!formPicks.ContainsKey(index)) formPicks[index] = new HashSet<string>();
                if (!string.IsNullOrEmpty(item.Header))
                {
                    var header = new Label(item.Header.ToUpperInvariant());
                    header.AddToClassList("question-header");
                    questionPanel.Add(header);
                }
                var title = new Label(item.Question + (item.MultiSelect ? "  (pick any)" : ""));
                title.AddToClassList("question-title");
                questionPanel.Add(title);
                var buttons = new VisualElement();
                buttons.AddToClassList("question-buttons");
                foreach (var (label, description) in item.Options)
                {
                    var option = label;
                    var button = new Button(() =>
                    {
                        var picks = formPicks[index];
                        if (item.MultiSelect) { if (!picks.Remove(option)) picks.Add(option); }
                        else { picks.Clear(); picks.Add(option); formOther.Remove(index); }
                        RenderQuestion();
                    }) { text = label, tooltip = description };
                    button.AddToClassList("question-option");
                    if (formPicks[index].Contains(option)) button.AddToClassList("primary");
                    buttons.Add(button);
                }
                questionPanel.Add(buttons);
                questionPanel.Add(OtherRow("Other…", null, text =>
                {
                    if (string.IsNullOrWhiteSpace(text)) formOther.Remove(index);
                    else
                    {
                        formOther[index] = text.Trim();
                        if (!item.MultiSelect) formPicks[index].Clear();
                    }
                }, formOther.TryGetValue(index, out var typed) ? typed : ""));
            }

            bool complete = Enumerable.Range(0, request.Questions.Count).All(i => formPicks[i].Count > 0 || formOther.ContainsKey(i));
            var submit = new Button(() =>
            {
                var lines = new List<string>();
                for (int i = 0; i < request.Questions.Count; i++)
                {
                    var item = request.Questions[i];
                    var picked = string.Join(", ", formPicks[i]);
                    if (formOther.TryGetValue(i, out var other)) picked = (picked.Length > 0 ? picked + "; " : "") + "own answer: " + other;
                    lines.Add($"{item.Header ?? item.Question}: {(picked.Length > 0 ? picked : "(no answer)")}");
                }
                AgentRunner.Answer("The user answered:\n" + string.Join("\n", lines));
            }) { text = "Submit" };
            submit.AddToClassList("primary");
            submit.AddToClassList("question-submit");
            submit.SetEnabled(complete);
            formSubmit = submit;
            questionPanel.Add(submit);
        }

        Button formSubmit;

        // Typing an own answer must not rebuild the card: a click on a button that is being replaced would be lost.
        void UpdateFormSubmit()
        {
            if (formSubmit == null || formRequest == null) return;
            formSubmit.SetEnabled(Enumerable.Range(0, formRequest.Questions.Count).All(i => formPicks.TryGetValue(i, out var p) && p.Count > 0 || formOther.ContainsKey(i)));
        }

        /// <summary>A text field for an own answer. send: answers at once; change: keeps the text for a form.</summary>
        VisualElement OtherRow(string placeholder, Action<string> send, Action<string> change, string value = "")
        {
            var row = new VisualElement();
            row.AddToClassList("question-other");
            var field = new TextField { value = value };
            field.AddToClassList("question-field");
            field.textEdition.placeholder = placeholder;
            if (change != null)
                field.RegisterCallback<FocusOutEvent>(_ => { change(field.value); UpdateFormSubmit(); });
            field.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.Return && e.keyCode != KeyCode.KeypadEnter) return;
                e.StopImmediatePropagation();
                if (send != null) { if (!string.IsNullOrWhiteSpace(field.value)) send(field.value.Trim()); }
                else { change(field.value); UpdateFormSubmit(); }
            }, TrickleDown.TrickleDown);
            row.Add(field);
            if (send != null) row.Add(new Button(() => { if (!string.IsNullOrWhiteSpace(field.value)) send(field.value.Trim()); }) { text = "Answer" });
            return row;
        }

        void UpdateStatus()
        {
            if (statusLabel == null) return;
            var session = AgentRunner.Session;
            bool busy = AgentRunner.IsBusy;
            var placeholder = busy ? BusyPlaceholder : DefaultPlaceholder;
            if (modelButton != null)
            {
                var modelText = ModelProviders.Describe(session.Provider, session.Model) + "  ▾";
                if (modelButton.text != modelText) modelButton.text = modelText;
                modelButton.SetEnabled(!busy);
            }
            if (input.textEdition.placeholder != placeholder) input.textEdition.placeholder = placeholder;
            statusMeta.text = "";
            if (session.State == RunState.Interrupted) statusLabel.text = "Interrupted by a script reload.";
            else if (busy)
            {
                var status = (AgentRunner.Status ?? "").TrimEnd('…', '.', ' ');
                if (status.Length == 0) status = "Working";
                statusLabel.text = status + new string('.', 1 + dotFrame / 4 % 3);
                // Time and cost sit apart on the right, so the moving dots don't shift them.
                var seconds = (int)AgentRunner.RunElapsed.TotalSeconds;
                var cost = AgentRunner.RunCost;
                statusMeta.text = (seconds >= 60 ? $"{seconds / 60}:{seconds % 60:00}" : $"{seconds} s") + (cost > 0 ? $"   ≈ ${cost:0.000}" : "");
            }
            else statusLabel.text = "";
            continueButton.style.display = session.State == RunState.Interrupted ? DisplayStyle.Flex : DisplayStyle.None;
            retryButton.style.display = AgentRunner.CanRetry ? DisplayStyle.Flex : DisplayStyle.None;
            sendButton.text = busy ? "Stop" : "Send";
            sendButton.EnableInClassList("stop", busy);
        }

        // ── Gallery of generated models ─────────────────────────────────────────────────

        void RebuildGallery()
        {
            if (gallery == null) return;
            gallery.Clear();
            var items = GeneratedAssets.List();
            bool grew = galleryCount >= 0 && items.Count > galleryCount;
            galleryCount = items.Count;
            if (grew && !galleryToggle.value) galleryToggle.SetValueWithoutNotify(true); // show a newly generated model
            if (grew) EditorPrefs.SetBool(GalleryPref, true);
            bool show = galleryToggle.value && items.Count > 0;
            gallery.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            galleryToggle.text = items.Count > 0 ? $"Assets ({items.Count})" : "Assets";
            if (!show) return;
            foreach (var item in items)
            {
                var path = item.ModelPath;
                var element = new VisualElement { tooltip = (item.Prompt ?? item.Name) + "\nDrag into the Scene or Hierarchy. Double-click to place it where the Scene view looks." };
                element.AddToClassList("gallery-item");
                var preview = item.PreviewPath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(item.PreviewPath) : null;
                Texture texture = preview;
                if (texture == null)
                {
                    var asset = AssetDatabase.LoadMainAssetAtPath(path);
                    texture = asset != null ? (Texture)AssetPreview.GetAssetPreview(asset) ?? AssetPreview.GetMiniThumbnail(asset) : null;
                    if (UnityCompat.IsLoadingPreview(asset)) galleryDirty = true;
                }
                var thumb = new Image { image = texture, scaleMode = ScaleMode.ScaleAndCrop };
                thumb.AddToClassList("gallery-thumb");
                element.Add(thumb);
                var name = new Label(item.Name);
                name.AddToClassList("gallery-name");
                element.Add(name);
                if (item.IsImage)
                {
                    element.tooltip = (item.Prompt ?? item.Name) + "\nClick to show it in the Project. Drag it onto an object (materials) or into UI and the Scene (pictures).";
                    element.RegisterCallback<MouseDownEvent>(_ =>
                    {
                        var a = AssetDatabase.LoadMainAssetAtPath(path);
                        if (a != null) EditorGUIUtility.PingObject(a);
                    });
                    MakeDraggable(element, () => AssetDatabase.LoadMainAssetAtPath(path));
                    gallery.Add(element);
                    continue;
                }
                if (item.IsAudio)
                {
                    element.tooltip = (item.Prompt ?? item.Name) + "\nClick to play. Drag onto an object in the Hierarchy or Scene to add it as a sound source.";
                    element.AddToClassList("gallery-audio");
                    element.RegisterCallback<MouseDownEvent>(e =>
                    {
                        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                        if (clip == null) return;
                        if (e.clickCount == 2) AudioPreview.Stop();
                        else { AudioPreview.Play(clip); EditorGUIUtility.PingObject(clip); }
                    });
                    MakeDraggable(element, () => AssetDatabase.LoadAssetAtPath<AudioClip>(path));
                    gallery.Add(element);
                    continue;
                }
                element.RegisterCallback<MouseDownEvent>(e =>
                {
                    var asset = AssetDatabase.LoadMainAssetAtPath(path);
                    if (asset == null) return;
                    if (e.clickCount == 2)
                    {
                        var model = GeneratedAssets.LoadModel(path);
                        if (model != null) GeneratedAssets.PlaceInScene(model);
                    }
                    else EditorGUIUtility.PingObject(asset);
                });
                MakeDraggable(element, () => GeneratedAssets.LoadModel(path));
                gallery.Add(element);
            }
        }

        /// <summary>Lets the element be dragged into the Scene view, Hierarchy or Inspector like a Project asset.</summary>
        static void MakeDraggable(VisualElement element, Func<Object> getAsset)
        {
            bool pressed = false;
            Vector2 start = default;
            element.RegisterCallback<MouseDownEvent>(e =>
            {
                if (e.button != 0) return;
                pressed = true;
                start = e.mousePosition;
            });
            element.RegisterCallback<MouseUpEvent>(_ => pressed = false);
            element.RegisterCallback<MouseMoveEvent>(e =>
            {
                if (!pressed || (e.pressedButtons & 1) == 0 || (e.mousePosition - start).sqrMagnitude < 25f) return;
                pressed = false;
                var asset = getAsset();
                if (asset == null) return;
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new[] { asset };
                DragAndDrop.paths = new[] { AssetDatabase.GetAssetPath(asset) };
                DragAndDrop.StartDrag(asset.name);
                e.StopPropagation();
            });
        }

        // ── Small builders ──────────────────────────────────────────────────────────────

        static Label TextLabel(string richText, string className)
        {
            var label = new Label(richText) { enableRichText = true };
            label.AddToClassList(className);
            label.selection.isSelectable = true;
            return label;
        }

        static Label SectionLabel(string text)
        {
            var label = new Label(text);
            label.AddToClassList("section-label");
            return label;
        }

        static VisualElement CodeBox(string text)
        {
            var label = new Label(MarkdownLite.Escape(text)) { enableRichText = false };
            label.AddToClassList("code-block");
            label.selection.isSelectable = true;
            return label;
        }

        Texture2D DecodeImage(JObject imageBlock, string key)
        {
            var data = imageBlock["source"]?.Value<string>("data");
            if (string.IsNullOrEmpty(data)) return null;
            key += ":" + data.Length;
            if (imageCache.TryGetValue(key, out var cached) && cached != null) return cached;
            var texture = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!texture.LoadImage(Convert.FromBase64String(data))) { DestroyImmediate(texture); return null; }
            }
            catch (FormatException) { DestroyImmediate(texture); return null; }
            imageCache[key] = texture;
            return texture;
        }

        VisualElement ImageElement(JObject imageBlock, string key, float maxWidth)
        {
            var texture = DecodeImage(imageBlock, key);
            if (texture == null) return null;
            float width = Mathf.Min(texture.width, maxWidth);
            return new Image
            {
                image = texture,
                scaleMode = ScaleMode.ScaleToFit,
                style = { width = width, height = width * texture.height / texture.width, marginTop = 4 },
            };
        }

        static string Clip(string s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s.Substring(0, max) + "\n…";
        static string Tail(string s, int max) => s.Length <= max ? s : "…" + s.Substring(s.Length - max);

        // ── Scrolling: stick to the bottom unless the user scrolled up ───────────────────

        bool IsAtBottom()
        {
            var scroller = messages.verticalScroller;
            return scroller.highValue <= 0 || scroller.value >= scroller.highValue - 24;
        }

        void OnContentResized()
        {
            if (followBottom) ScrollToEnd();
        }

        // highValue is negative when the content is shorter than the view: clamp, or the content slides down.
        void ScrollToEnd()
        {
            var scroller = messages.verticalScroller;
            var target = Mathf.Max(scroller.lowValue, scroller.highValue);
            if (Mathf.Abs(scroller.value - target) < 0.5f) return;
            ignoreScroll = true;
            scroller.value = target;
            ignoreScroll = false;
        }

        // ── Input ───────────────────────────────────────────────────────────────────────

        void OnInputKey(KeyDownEvent e)
        {
            bool enter = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.character == '\n' || e.character == '\r';
            if (!enter || e.shiftKey) return;
            if (e.keyCode != KeyCode.None)
            {
                if (AgentRunner.IsBusy) QueueInput();
                else OnSend();
            }
            e.StopImmediatePropagation();
        }

        /// <summary>While the agent works, Enter puts the message in the queue; it goes when the run ends.</summary>
        void QueueInput()
        {
            var text = input.value;
            if (string.IsNullOrWhiteSpace(text) && attachments.Count == 0) return;
            AgentRunner.Enqueue(text, attachments.ToList());
            input.value = "";
            attachments.Clear();
            RebuildAttachments();
            RebuildQueue();
        }

        void RebuildQueue()
        {
            if (queueRow == null) return;
            queueRow.Clear();
            var items = AgentRunner.QueuedHere;
            queueRow.style.display = items.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (items.Count == 0) return;
            var head = new VisualElement();
            head.AddToClassList("queue-head");
            var title = new Label(AgentRunner.QueuePaused
                ? $"Queued ({items.Count}) — on hold after a stop or an error"
                : $"Queued ({items.Count}) — goes when the agent finishes");
            title.AddToClassList("queue-title");
            head.Add(title);
            if (AgentRunner.QueuePaused)
                head.Add(new Button(AgentRunner.ResumeQueue) { text = "Send next", tooltip = "Let the queued messages go, one after another." });
            queueRow.Add(head);
            int n = 0;
            foreach (var item in items)
            {
                var row = new VisualElement();
                row.AddToClassList("queue-item");
                var text = (item.Text ?? "").Replace("\n", " ").Trim();
                if (text.Length > 120) text = text.Substring(0, 119) + "…";
                if (item.Images.Count > 0) text += $"  (+{item.Images.Count} image{(item.Images.Count == 1 ? "" : "s")})";
                var label = new Label($"{++n}. {text}");
                label.AddToClassList("queue-text");
                row.Add(label);
                var message = item;
                row.Add(new Button(() =>
                {
                    // Back into the box to change it; whatever was typed there stays in front.
                    var taken = AgentRunner.TakeQueued(message);
                    if (taken == null) return;
                    input.value = string.IsNullOrWhiteSpace(input.value) ? taken.Text : input.value.TrimEnd() + "\n" + taken.Text;
                    attachments.AddRange(taken.Images);
                    RebuildAttachments();
                    input.Focus();
                }) { text = "Edit", tooltip = "Take it out of the queue and back into the message box." });
                row.Add(new Button(() => AgentRunner.RemoveQueued(message)) { text = "×", tooltip = "Remove from the queue." });
                queueRow.Add(row);
            }
        }

        void OnSendOrStop()
        {
            if (AgentRunner.IsBusy) AgentRunner.Stop();
            else OnSend();
        }

        void OnSend()
        {
            if (AgentRunner.IsBusy) return;
            if (AgentRunner.QueuePaused) AgentRunner.ResumeQueue(); // the user is back: the queue follows this message
            var text = input.value;
            if (string.IsNullOrWhiteSpace(text) && attachments.Count == 0) return;
            var images = attachments.ToList();
            input.value = "";
            attachments.Clear();
            RebuildAttachments();
            followBottom = true;
            AgentRunner.Send(text, images);
        }

        // ── Drag and drop into the window ───────────────────────────────────────────────

        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

        void OnDragUpdated(DragUpdatedEvent e)
        {
            if (DragAndDrop.objectReferences.Length > 0 || DragAndDrop.paths.Length > 0)
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
        }

        void OnDragPerform(DragPerformEvent e)
        {
            DragAndDrop.AcceptDrag();
            var references = new List<string>();
            var handledPaths = new HashSet<string>();
            foreach (var o in DragAndDrop.objectReferences)
            {
                if (o is GameObject go && go.scene.IsValid())
                {
                    references.Add($"`{ObjectResolver.Describe(go)}`");
                    continue;
                }
                var path = AssetDatabase.GetAssetPath(o);
                if (string.IsNullOrEmpty(path)) continue;
                handledPaths.Add(path);
                if (o is Texture2D && ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) && TryAttachFile(path)) continue;
                references.Add($"`{path}`");
            }
            foreach (var path in DragAndDrop.paths)
            {
                if (handledPaths.Contains(path) || DragAndDrop.objectReferences.Length > 0 && !Path.IsPathRooted(path)) continue;
                if (ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())) TryAttachFile(path);
                else references.Add($"`{path}`");
            }
            if (references.Count > 0)
            {
                var join = string.Join(" ", references);
                input.value = string.IsNullOrEmpty(input.value) ? join + " " : input.value.TrimEnd() + " " + join + " ";
                input.Focus();
            }
            RebuildAttachments();
            e.StopPropagation();
        }

        bool TryAttachFile(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var mediaType = ImageData.Sniff(bytes);
                if (mediaType == null) return false;
                bytes = ShrinkIfLarge(bytes, ref mediaType);
                attachments.Add(new ImageAttachment { Name = Path.GetFileName(path), MediaType = mediaType, Base64 = Convert.ToBase64String(bytes) });
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AI Agent] Could not attach {path}: {ex.Message}");
                return false;
            }
        }

        /// <summary>Images over 1568 px or 3 MB are scaled down and sent as JPEG.</summary>
        static byte[] ShrinkIfLarge(byte[] bytes, ref string mediaType)
        {
            if (mediaType == "image/gif" || mediaType == "image/webp") return bytes;
            var texture = new Texture2D(2, 2);
            try
            {
                if (!texture.LoadImage(bytes)) return bytes;
                const int maxSide = 1568;
                int longest = Mathf.Max(texture.width, texture.height);
                if (longest <= maxSide && bytes.Length < 3_000_000) return bytes;
                float scale = Mathf.Min(1f, (float)maxSide / longest);
                int w = Mathf.Max(1, Mathf.RoundToInt(texture.width * scale)), h = Mathf.Max(1, Mathf.RoundToInt(texture.height * scale));
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(texture, rt);
                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                var small = new Texture2D(w, h, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                small.Apply();
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                var jpg = small.EncodeToJPG(88);
                DestroyImmediate(small);
                mediaType = "image/jpeg";
                return jpg;
            }
            finally
            {
                DestroyImmediate(texture);
            }
        }

        void ShowModelMenu()
        {
            var session = AgentRunner.Session;
            var (current, currentModel) = ModelProviders.Resolve(session.Provider, session.Model);
            var menu = new GenericMenu();
            var providers = ModelProviders.All.Where(p => p.Models.Count > 0).ToList();
            bool nested = providers.Count > 1;
            foreach (var provider in providers)
            {
                bool ready = ModelProviders.Ready(provider);
                foreach (var model in provider.Models)
                {
                    var path = (nested ? provider.Name.Replace("/", "∕") + "/" : "") + model.Title.Replace("/", "∕");
                    if (!ready) { menu.AddDisabledItem(new GUIContent(path + "   (add its key in Preferences)")); continue; }
                    var p = provider.Id;
                    var m = model.Key;
                    menu.AddItem(new GUIContent(path), p == current.Id && m == currentModel.Key, () => AgentRunner.SetChatModel(p, m));
                }
            }
            menu.AddSeparator("");
            bool isDefault = current.Id == ModelProviders.DefaultProviderId && currentModel.Key == ModelProviders.DefaultModelKey;
            if (isDefault) menu.AddDisabledItem(new GUIContent("This is the default for new chats"));
            else menu.AddItem(new GUIContent("Use it for new chats too"), false, () =>
            {
                ModelProviders.DefaultProviderId = current.Id;
                ModelProviders.DefaultModelKey = currentModel.Key;
            });
            menu.AddItem(new GUIContent("Add or remove models…"), false, OpenSettings);
            menu.DropDown(modelButton.worldBound);
        }

        void ShowAttachMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Image file…"), false, () =>
            {
                var dir = EditorPrefs.GetString("Sonsuzdongu.AIAgent.LastImageDir", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
                var path = EditorUtility.OpenFilePanelWithFilters("Add an image", dir, new[] { "Images", "png,jpg,jpeg,webp,gif" });
                if (string.IsNullOrEmpty(path)) return;
                EditorPrefs.SetString("Sonsuzdongu.AIAgent.LastImageDir", Path.GetDirectoryName(path));
                if (!TryAttachFile(path)) ShowNotification(new GUIContent("Only PNG, JPEG, GIF or WebP images"));
                RebuildAttachments();
                input.Focus();
            });
            var selected = Selection.objects.OfType<Texture2D>().Select(AssetDatabase.GetAssetPath)
                .Where(p => ImageExtensions.Contains(Path.GetExtension(p).ToLowerInvariant())).ToList();
            if (selected.Count > 0)
                menu.AddItem(new GUIContent($"Selected in the Project ({selected.Count})"), false, () =>
                {
                    foreach (var path in selected) TryAttachFile(path);
                    RebuildAttachments();
                    input.Focus();
                });
            else menu.AddDisabledItem(new GUIContent("Selected in the Project (select images first)"));
            menu.AddSeparator("");
            menu.AddDisabledItem(new GUIContent("Tip: for a 3D model from several views, add them in the order front, left, back, right"));
            menu.ShowAsContext();
        }

        void RebuildAttachments()
        {
            if (attachmentRow == null) return;
            SessionState.SetString(KeyDraftImages, Newtonsoft.Json.JsonConvert.SerializeObject(attachments));
            attachmentRow.Clear();
            int n = 0;
            foreach (var attachment in attachments.ToList())
            {
                var chip = new VisualElement();
                chip.AddToClassList("chip");
                var key = "attach-" + attachment.Base64.Length + "-" + attachment.Name;
                if (!imageCache.TryGetValue(key, out var thumb))
                {
                    thumb = new Texture2D(2, 2);
                    if (!thumb.LoadImage(Convert.FromBase64String(attachment.Base64))) thumb = null;
                    imageCache[key] = thumb;
                }
                if (thumb != null)
                {
                    var image = new Image { image = thumb, scaleMode = ScaleMode.ScaleAndCrop };
                    image.AddToClassList("chip-thumb");
                    chip.Add(image);
                }
                chip.Add(new Label($"{++n}. {attachment.Name}"));
                chip.Add(new Button(() => { attachments.Remove(attachment); RebuildAttachments(); }) { text = "×" });
                attachmentRow.Add(chip);
            }
        }
    }
}
