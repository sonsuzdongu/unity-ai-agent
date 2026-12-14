using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sonsuzdongu.AIAgent.UI
{
    /// <summary>
    /// The agent's settings window (Preferences › AI Agent, opened with the chat window's Settings button) as tabs: the
    /// machine-wide ones drawn by AgentPreferences, and this project's own: settings and rules (AIAgent/Instructions.md),
    /// scene quality (also in Instructions.md), memory (AIAgent/Memory.md) and tool permissions (UserSettings).
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class AgentProjectSettings
    {
        public const string SettingsPath = "Preferences/AI Agent";
        const string TabKey = "Sonsuzdongu.AIAgent.SettingsTab";
        static string StyleSheetPath => AgentPackage.AssetPath + "/Editor/UI/AgentWindow.uss";
        static string requestedTab;
        static Page current;

        /// <summary>Opens the agent's settings on a tab: "Chat models", "Assets and sound", "MCP servers", "Project" (or "Instructions"), "Scene quality", "Memory", "Safety" (or "Permissions").</summary>
        public static void Open(string tab)
        {
            requestedTab = tab;
            SettingsService.OpenUserPreferences(SettingsPath);
            current?.Select(tab);
        }

        internal static void Activate(VisualElement root, Action chatModels, Action assets, Action mcp, Action safety)
        {
            current = new Page(root, chatModels, assets, mcp, safety, requestedTab ?? SessionState.GetString(TabKey, "Chat models"));
            requestedTab = null;
        }

        internal static void Deactivate()
        {
            current?.Close();
            current = null;
        }

        sealed class Page
        {
            readonly VisualElement root;
            readonly TabView tabs;
            readonly Dictionary<string, Tab> byName = new Dictionary<string, Tab>();
            readonly ScrollView instructionsBody, sceneBody, memoryBody;
            readonly IVisualElementScheduledItem watcher;
            readonly Dictionary<string, Vector2> scrolls = new Dictionary<string, Vector2>();
            DateTime instructionsStamp, memoryStamp;
            Vector2 permissionsScroll;

            public Page(VisualElement root, Action chatModels, Action assets, Action mcp, Action safety, string tab)
            {
                this.root = root;
                root.AddToClassList(EditorGUIUtility.isProSkin ? "dark" : "light");
                root.AddToClassList("ps-root");
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (sheet != null) root.styleSheets.Add(sheet);

                var title = new Label("AI Agent");
                title.AddToClassList("ps-title");
                root.Add(title);

                tabs = new TabView();
                tabs.AddToClassList("ps-tabs");
                instructionsBody = new ScrollView();
                sceneBody = new ScrollView();
                memoryBody = new ScrollView();
                AddImguiTab("Chat models", chatModels);
                AddImguiTab("Assets and sound", assets);
                AddImguiTab("MCP servers", mcp);
                AddTab("Project", instructionsBody);
                AddTab("Scene quality", sceneBody);
                AddTab("Memory", memoryBody);
                AddImguiTab("Safety", () =>
                {
                    safety();
                    GUILayout.Space(12);
                    EditorGUILayout.LabelField("Tool permissions in this project", EditorStyles.boldLabel);
                    DrawPermissions();
                }, scroll: false);
                root.Add(tabs);
                tabs.activeTabChanged += (from, to) =>
                {
                    var name = byName.FirstOrDefault(p => p.Value == to).Key;
                    if (name != null) SessionState.SetString(TabKey, name);
                };

                BuildInstructions();
                BuildScene();
                BuildMemory();
                Select(tab);
                watcher = root.schedule.Execute(CheckFiles).Every(1000);
            }

            void AddTab(string name, VisualElement body)
            {
                var tab = new Tab(name);
                tab.Add(body);
                tabs.Add(tab);
                byName[name] = tab;
            }

            /// <summary>A tab drawn with IMGUI (the machine-wide settings), scrolled as a whole unless it scrolls itself.</summary>
            void AddImguiTab(string name, Action draw, bool scroll = true)
            {
                var container = new IMGUIContainer(() =>
                {
                    EditorGUIUtility.labelWidth = 170;
                    GUILayout.Space(8);
                    if (!scroll) { draw(); return; }
                    scrolls.TryGetValue(name, out var position);
                    scrolls[name] = EditorGUILayout.BeginScrollView(position);
                    draw();
                    GUILayout.Space(10);
                    EditorGUILayout.EndScrollView();
                });
                container.AddToClassList("ps-imgui");
                AddTab(name, container);
            }

            public void Select(string tab)
            {
                if (tab == "Instructions") tab = "Project";
                if (tab == "Permissions") tab = "Safety";
                if (tab != null && byName.TryGetValue(tab, out var found)) tabs.activeTab = found;
            }

            public void Close() => watcher?.Pause();

            /// <summary>Picks up changes made by the agent or a text editor, but never while the user is typing here.</summary>
            void CheckFiles()
            {
                var focused = root.focusController?.focusedElement as VisualElement;
                if (focused != null && (focused is TextField || focused.GetFirstAncestorOfType<TextField>() != null)) return;
                if (ProjectDocs.Stamp(ProjectDocs.InstructionsPath) != instructionsStamp)
                {
                    BuildInstructions();
                    BuildScene();
                }
                if (ProjectDocs.Stamp(ProjectDocs.MemoryPath) != memoryStamp) BuildMemory();
            }

            // ── Instructions ────────────────────────────────────────────────────────────

            void ApplyInstructions(Action<InstructionsDoc> change, bool rebuild)
            {
                ProjectDocs.UpdateInstructions(change);
                if (rebuild) BuildInstructions();
                else instructionsStamp = ProjectDocs.Stamp(ProjectDocs.InstructionsPath);
            }

            void BuildInstructions()
            {
                var body = instructionsBody;
                body.Clear();
                var doc = ProjectDocs.LoadInstructions();
                instructionsStamp = ProjectDocs.Stamp(ProjectDocs.InstructionsPath);
                if (doc.Problem != null) body.Add(new HelpBox(doc.Problem, HelpBoxMessageType.Warning));

                body.Add(Hint("Saved with this project in AIAgent/Instructions.md, next to Assets; chats are in AIAgent/Chats. Commit them to share " +
                              "the rules and conversations with whoever opens the project."));
                var folders = Row(body);
                folders.Add(new Button(() =>
                {
                    Directory.CreateDirectory(AgentSession.ChatsFolder);
                    EditorUtility.RevealInFinder(Path.GetFullPath(AgentSession.ChatsFolder));
                }) { text = "Show chats folder" });

                Header(body, "Settings", "How the agent works in this project. A setting is told to the agent only when it differs from the default.");
                foreach (var def in ProjectDocs.Settings.Where(d => d.Group == null)) AddSetting(body, def, doc);
                foreach (var custom in doc.CustomToggles)
                {
                    var text = custom.Text;
                    var row = Row(body);
                    var toggle = new Toggle(text) { value = custom.On, tooltip = "A checkbox written in the file by hand." };
                    toggle.AddToClassList("ps-grow");
                    toggle.RegisterValueChangedCallback(e => ApplyInstructions(d =>
                    {
                        var item = d.CustomToggles.FirstOrDefault(c => c.Text == text);
                        if (item != null) item.On = e.newValue;
                    }, false));
                    row.Add(toggle);
                    row.Add(SmallButton("×", "Remove", () => ApplyInstructions(d => d.CustomToggles.RemoveAll(c => c.Text == text), true)));
                }

                Header(body, "Rules", "Free-form rules the agent follows in every chat, e.g. \"Scripts go in Assets/Game/Scripts\".");
                AddStringList<InstructionsDoc>(body, doc.Rules, d => d.Rules, ApplyInstructions, "Add a rule…");

                foreach (var section in doc.Other) AddRawSection(body, section, (heading, change, rebuild) => ApplyInstructions(d =>
                {
                    var s = d.Other.FirstOrDefault(o => o.Heading == heading);
                    if (s != null) change(s, d.Other);
                }, rebuild));
                if (doc.Preamble.Length > 0) body.Add(Hint("Text at the top of the file is kept as it is: " + doc.Preamble));

                Footer(body, ProjectDocs.InstructionsPath, BuildInstructions);
            }

            /// <summary>One setting as a control that writes the file when it changes.</summary>
            void AddSetting(VisualElement body, SettingDef def, InstructionsDoc doc)
            {
                var key = def.Key;
                switch (def.Kind)
                {
                    case SettingKind.Toggle:
                    {
                        var toggle = new Toggle(def.Label) { value = doc.Get(key) == "on" };
                        toggle.AddToClassList("ps-setting");
                        toggle.RegisterValueChangedCallback(e => ApplyInstructions(d => d.Settings[key] = e.newValue ? "on" : "off", false));
                        body.Add(toggle);
                        break;
                    }
                    case SettingKind.Choice:
                    {
                        var labels = def.Choices.Select(c => c.label).ToList();
                        var index = Math.Max(0, Array.FindIndex(def.Choices, c => c.value == doc.Get(key)));
                        var dropdown = new DropdownField(def.Label, labels, index);
                        dropdown.AddToClassList("ps-setting");
                        dropdown.RegisterValueChangedCallback(e =>
                        {
                            var choice = def.Choices.FirstOrDefault(c => c.label == e.newValue);
                            if (choice.value != null) ApplyInstructions(d => d.Settings[key] = choice.value, false);
                        });
                        body.Add(dropdown);
                        break;
                    }
                    case SettingKind.Text:
                    {
                        var field = new TextField(def.Label) { value = doc.Get(key), isDelayed = true };
                        field.textEdition.placeholder = def.Placeholder;
                        field.AddToClassList("ps-setting");
                        field.RegisterValueChangedCallback(e => ApplyInstructions(d => d.Settings[key] = e.newValue.Trim(), false));
                        body.Add(field);
                        break;
                    }
                }
            }

            // ── Scene quality ───────────────────────────────────────────────────────────

            void BuildScene()
            {
                var body = sceneBody;
                body.Clear();
                var doc = ProjectDocs.LoadInstructions();
                body.Add(Hint("What the agent checks in the open scenes, for this project (saved in AIAgent/Instructions.md). Its own placements are " +
                              "checked after every change and it fixes its mistakes; objects you made are checked when it starts building in a scene, " +
                              "in project_doctor and with check_scene, and are changed only as chosen here."));
                var settings = ProjectDocs.Settings.Where(d => d.Group == "Scene quality").ToList();
                Header(body, "The agent and your objects", null);
                foreach (var def in settings.Where(d => d.Key == "scene-own" || d.Key == "scene-existing")) AddSetting(body, def, doc);
                Header(body, "What is checked", null);
                foreach (var def in settings.Where(d => d.Key != "scene-own" && d.Key != "scene-existing")) AddSetting(body, def, doc);

                Header(body, "Left as intended", "Findings you told the agent to leave (\"Leave it\") are skipped from then on.");
                var count = Tools.SceneCheckIgnores.Count;
                var row = Row(body);
                row.Add(new Label(count == 0 ? "None." : $"{count} finding{(count == 1 ? "" : "s")}") { tooltip = Tools.SceneCheckIgnores.Path });
                if (count > 0)
                    row.Add(new Button(() =>
                    {
                        Tools.SceneCheckIgnores.Clear();
                        BuildScene();
                    }) { text = "Clear", tooltip = "Check these objects again" });
            }

            // ── Memory ──────────────────────────────────────────────────────────────────

            void ApplyMemory(Action<MemoryDoc> change, bool rebuild)
            {
                ProjectDocs.UpdateMemory(change);
                if (rebuild) BuildMemory();
                else memoryStamp = ProjectDocs.Stamp(ProjectDocs.MemoryPath);
            }

            void BuildMemory()
            {
                var body = memoryBody;
                body.Clear();
                var doc = ProjectDocs.LoadMemory();
                memoryStamp = ProjectDocs.Stamp(ProjectDocs.MemoryPath);
                if (doc.Problem != null) body.Add(new HelpBox(doc.Problem, HelpBoxMessageType.Warning));
                body.Add(Hint("Shared by every chat of this project: each new chat starts with it. The agent keeps it up to date; you can edit it here."));

                Header(body, "Overview", "What the game is: genre, platforms, devices, style, pillars, scope.");
                var overview = new TextField { multiline = true, value = doc.Overview, isDelayed = true };
                overview.AddToClassList("ps-overview");
                overview.textEdition.placeholder = "Not planned yet. Start a chat and pick a kind of game, or write it here.";
                overview.RegisterValueChangedCallback(e => ApplyMemory(d => d.Overview = e.newValue.Trim(), false));
                body.Add(overview);

                Header(body, "Decisions and conventions", "Choices all chats should follow.");
                AddStringList<MemoryDoc>(body, doc.Decisions, d => d.Decisions, ApplyMemory, "Add a decision…");

                Header(body, "Open items", "Work still to do. Unchecked items are offered as next steps in new chats.");
                foreach (var item in doc.OpenItems)
                {
                    var text = item.Text;
                    var row = Row(body);
                    var done = new Toggle { value = item.Done, tooltip = "Done" };
                    done.RegisterValueChangedCallback(e => ApplyMemory(d =>
                    {
                        var found = d.OpenItems.FirstOrDefault(i => i.Text == text);
                        if (found != null) found.Done = e.newValue;
                    }, false));
                    row.Add(done);
                    var field = new TextField { value = text, isDelayed = true };
                    field.AddToClassList("ps-grow");
                    field.RegisterValueChangedCallback(e => ApplyMemory(d =>
                    {
                        var found = d.OpenItems.FirstOrDefault(i => i.Text == text);
                        var value = e.newValue.Trim();
                        if (found == null) { if (value.Length > 0) d.OpenItems.Add(new OpenItem { Text = value }); }
                        else if (value.Length == 0) d.OpenItems.Remove(found);
                        else found.Text = value;
                    }, e.newValue.Trim().Length == 0));
                    row.Add(field);
                    row.Add(SmallButton("×", "Remove", () => ApplyMemory(d => d.OpenItems.RemoveAll(i => i.Text == text), true)));
                }
                var addItem = new TextField { isDelayed = true };
                addItem.textEdition.placeholder = "Add an open item…";
                addItem.RegisterValueChangedCallback(e =>
                {
                    var value = e.newValue.Trim();
                    if (value.Length > 0) ApplyMemory(d => d.OpenItems.Add(new OpenItem { Text = value }), true);
                });
                body.Add(addItem);
                if (doc.OpenItems.Any(i => i.Done))
                    body.Add(new Button(() => ApplyMemory(d => d.OpenItems.RemoveAll(i => i.Done), true)) { text = "Remove done items" });

                foreach (var section in doc.Other) AddRawSection(body, section, (heading, change, rebuild) => ApplyMemory(d =>
                {
                    var s = d.Other.FirstOrDefault(o => o.Heading == heading);
                    if (s != null) change(s, d.Other);
                }, rebuild));

                Header(body, "Work log", doc.WorkLog.Count == 0 ? "Nothing logged yet." : $"{doc.WorkLog.Count} entries, newest first. The agent adds one after each request that changed the project.");
                foreach (var entry in Enumerable.Reverse(doc.WorkLog).Take(150))
                {
                    var text = entry;
                    var row = Row(body);
                    var label = new Label(text);
                    label.AddToClassList("ps-log");
                    label.selection.isSelectable = true;
                    row.Add(label);
                    row.Add(SmallButton("×", "Remove this entry", () => ApplyMemory(d => d.WorkLog.Remove(text), true)));
                }
                if (doc.WorkLog.Count > 150) body.Add(Hint($"… {doc.WorkLog.Count - 150} older entries are in the file."));
                if (doc.WorkLog.Count > 0)
                    body.Add(new Button(() =>
                    {
                        if (EditorUtility.DisplayDialog("Clear the work log", "Remove all work log entries from the project memory?", "Clear", "Cancel"))
                            ApplyMemory(d => d.WorkLog.Clear(), true);
                    }) { text = "Clear the log…" });

                Footer(body, ProjectDocs.MemoryPath, BuildMemory);
            }

            // ── Shared builders ─────────────────────────────────────────────────────────

            /// <summary>An editable list of lines. Changes are applied by value to the file's current content.</summary>
            static void AddStringList<T>(VisualElement body, List<string> items, Func<T, List<string>> select, Action<Action<T>, bool> apply, string placeholder)
            {
                foreach (var item in items)
                {
                    var text = item;
                    var row = Row(body);
                    var field = new TextField { value = text, isDelayed = true };
                    field.AddToClassList("ps-grow");
                    field.RegisterValueChangedCallback(e =>
                    {
                        var value = e.newValue.Trim();
                        apply(d =>
                        {
                            var list = select(d);
                            int index = list.IndexOf(text);
                            if (value.Length == 0) { if (index >= 0) list.RemoveAt(index); }
                            else if (index >= 0) list[index] = value;
                            else list.Add(value);
                        }, value.Length == 0);
                    });
                    row.Add(field);
                    row.Add(SmallButton("↑", "Move up", () => apply(d => Move(select(d), text, -1), true)));
                    row.Add(SmallButton("↓", "Move down", () => apply(d => Move(select(d), text, 1), true)));
                    row.Add(SmallButton("×", "Remove", () => apply(d => select(d).Remove(text), true)));
                }
                var add = new TextField { isDelayed = true };
                add.textEdition.placeholder = placeholder;
                add.RegisterValueChangedCallback(e =>
                {
                    var value = e.newValue.Trim();
                    if (value.Length > 0) apply(d => select(d).Add(value), true);
                });
                body.Add(add);
            }

            static void Move(List<string> list, string text, int by)
            {
                int index = list.IndexOf(text);
                int target = index + by;
                if (index < 0 || target < 0 || target >= list.Count) return;
                list.RemoveAt(index);
                list.Insert(target, text);
            }

            /// <summary>A section the page does not know (written by hand): shown and saved as plain text.</summary>
            static void AddRawSection(VisualElement body, RawSection section, Action<string, Action<RawSection, List<RawSection>>, bool> apply)
            {
                var heading = section.Heading;
                Header(body, heading, "A section written by hand; kept as it is.");
                var field = new TextField { multiline = true, value = section.Body ?? "", isDelayed = true };
                field.AddToClassList("ps-overview");
                field.RegisterValueChangedCallback(e => apply(heading, (s, all) => s.Body = e.newValue, false));
                body.Add(field);
                body.Add(new Button(() =>
                {
                    if (EditorUtility.DisplayDialog("Remove section", $"Remove the section \"{heading}\" from the file?", "Remove", "Cancel"))
                        apply(heading, (s, all) => all.Remove(s), true);
                }) { text = "Remove this section…" });
            }

            static void Header(VisualElement body, string title, string hint)
            {
                var label = new Label(title);
                label.AddToClassList("ps-header");
                body.Add(label);
                if (!string.IsNullOrEmpty(hint)) body.Add(Hint(hint));
            }

            static Label Hint(string text)
            {
                var label = new Label(text);
                label.AddToClassList("ps-hint");
                return label;
            }

            static VisualElement Row(VisualElement body)
            {
                var row = new VisualElement();
                row.AddToClassList("ps-row");
                body.Add(row);
                return row;
            }

            static Button SmallButton(string text, string tooltip, Action click)
            {
                var button = new Button(click) { text = text, tooltip = tooltip };
                button.AddToClassList("ps-small");
                return button;
            }

            static void Footer(VisualElement body, string path, Action reload)
            {
                var row = Row(body);
                row.AddToClassList("ps-footer");
                row.Add(new Button(() =>
                {
                    if (!File.Exists(path)) Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (!File.Exists(path)) File.WriteAllText(path, "");
                    EditorUtility.OpenWithDefaultApp(Path.GetFullPath(path));
                }) { text = "Open the file", tooltip = "Edit the Markdown by hand; this page picks the changes up." });
                row.Add(new Button(reload) { text = "Reload" });
                row.Add(new Label(path) { tooltip = "Kept with the project; commit it to share." });
            }

            // ── Permissions ─────────────────────────────────────────────────────────────

            void DrawPermissions()
            {
                EditorGUILayout.HelpBox(
                    "Ask: the chat shows Allow / Deny before the tool runs. Always allow: it runs without asking. " +
                    "Default follows the tool: risky, paid and installing tools ask, the others run. " +
                    "These settings are yours and stay on this computer (UserSettings/AIAgentPermissions.json), so a shared project " +
                    "never gives someone else's agent permission to run code without asking.",
                    MessageType.None);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Ask for everything risky", GUILayout.Width(170)))
                        foreach (var tool in ToolRegistry.All.Where(t => t.Risk == ToolRisk.Dangerous)) ToolPermissions.Set(tool.Name, ToolPermission.Ask);
                    if (GUILayout.Button("Reset to defaults", GUILayout.Width(130))) ToolPermissions.ResetAll();
                }
                GUILayout.Space(6);
                var empty = new JObject();
                var labels = new[] { "Default", "Ask", "Always allow" };
                permissionsScroll = EditorGUILayout.BeginScrollView(permissionsScroll);
                foreach (var group in ToolRegistry.All.GroupBy(t => t.AlwaysAsk(empty) ? 0 : t.Risk == ToolRisk.Dangerous ? 1 : t.Risk == ToolRisk.Modifies ? 2 : 3).OrderBy(g => g.Key))
                {
                    var title = group.Key == 0 ? "Spend money or install code" : group.Key == 1 ? "Risky: delete, run code, write scripts" : group.Key == 2 ? "Change the project (undoable)" : "Read only";
                    EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);
                    foreach (var tool in group.OrderBy(t => t.Name))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.LabelField(new GUIContent(tool.Name, tool.Description), GUILayout.Width(200));
                            var currentValue = ToolPermissions.Get(tool.Name);
                            labels[0] = ToolPermissions.AsksByDefault(tool, empty) ? "Default (asks)" : "Default (runs)";
                            var chosen = (ToolPermission)EditorGUILayout.Popup((int)currentValue, labels, GUILayout.Width(140));
                            if (chosen != currentValue)
                            {
                                if (chosen == ToolPermission.AlwaysAllow && group.Key == 0 &&
                                    !EditorUtility.DisplayDialog("Always allow " + tool.Name, tool.Name + " spends money or installs code. Run it without asking in this project?", "Always allow", "Cancel"))
                                    continue;
                                ToolPermissions.Set(tool.Name, chosen);
                            }
                            if (chosen == ToolPermission.AlwaysAllow && group.Key <= 1) GUILayout.Label("runs without asking", EditorStyles.miniLabel);
                        }
                    }
                    GUILayout.Space(6);
                }
                EditorGUILayout.EndScrollView();
            }
        }
    }
}
