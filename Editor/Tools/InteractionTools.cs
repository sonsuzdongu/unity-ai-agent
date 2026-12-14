using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Tools
{
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class AskUserTool : AgentTool
    {
        static JObject OptionSchema => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["label"] = new JObject { ["type"] = "string", ["description"] = "Button text, 1–5 words." },
                ["description"] = new JObject { ["type"] = "string", ["description"] = "Optional tooltip: what it means or what happens." },
            },
            ["required"] = new JArray("label"),
        };

        public override string Name => "ask_user";
        public override string Description =>
            "Asks the user in the chat window with buttons and waits for the answer (they can always type their own). Two shapes: " +
            "question + options for one quick choice (a click answers), or questions (up to 4) for a short form, e.g. a kickoff " +
            "interview: each has a 1–2 word header, the question, 2–4 options (recommended first) and multi_select when several fit. " +
            "Use it whenever a decision is the user's: install a package, commit, spend money, pick between approaches, keep or " +
            "discard a result. Add an 'always' option when a standing answer makes sense (e.g. 'Always commit my work').";
        public override JObject InputSchema => Schema(
            ("question", Str("One short question (single-question shape)."), false),
            ("options", Arr(OptionSchema, "2 to 4 choices, recommended first (single-question shape)."), false),
            ("questions", Arr(new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["header"] = new JObject { ["type"] = "string", ["description"] = "1–2 words, e.g. 'Platform'." },
                    ["question"] = new JObject { ["type"] = "string" },
                    ["options"] = Arr(OptionSchema, "2 to 4 choices, recommended first."),
                    ["multi_select"] = new JObject { ["type"] = "boolean", ["description"] = "Several options may be picked." },
                },
                ["required"] = new JArray("question", "options"),
            }, "Up to 4 questions shown together as a form (form shape)."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override string Summarize(JObject input) =>
            input["questions"] is JArray list
                ? string.Join(" · ", list.OfType<JObject>().Select(q => q.Value<string>("header") ?? Short(q.Value<string>("question"), 30)))
                : Short(input.Value<string>("question"), 80);

        static List<(string, string)> Options(JToken token) =>
            (token as JArray)?.OfType<JObject>()
                .Select(o => (o.Value<string>("label")?.Trim(), o.Value<string>("description")))
                .Where(o => !string.IsNullOrEmpty(o.Item1))
                .Take(4)
                .ToList() ?? new List<(string, string)>();

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var items = new List<QuestionItem>();
            if (input["questions"] is JArray list && list.Count > 0)
            {
                foreach (var q in list.OfType<JObject>().Take(4))
                    items.Add(new QuestionItem
                    {
                        Header = q.Value<string>("header"),
                        Question = q.Value<string>("question"),
                        MultiSelect = q.Value<bool?>("multi_select") ?? false,
                        Options = Options(q["options"]),
                    });
            }
            else if (!string.IsNullOrWhiteSpace(input.Value<string>("question")))
            {
                items.Add(new QuestionItem { Question = input.Value<string>("question"), Options = Options(input["options"]) });
            }
            if (items.Count == 0 || items.Any(i => string.IsNullOrWhiteSpace(i.Question) || i.Options.Count == 0))
                return ToolResult.Error("Give question + options, or questions (each with question and options).");

            var answer = await AgentRunner.AskUser(items, context.Cancellation);
            if (answer == null) return ToolResult.Error("No answer: the user stopped the agent.");
            return ToolResult.Ok(answer);
        }
    }

    public sealed class RememberInstructionTool : AgentTool
    {
        public override string Name => "remember_instruction";
        public override string Description =>
            "Saves a standing instruction for this project in AIAgent/Instructions.md (shared with the project). It is added to your " +
            "instructions in every chat from then on. Use it when the user picks an 'always' option or says 'from now on …'. " +
            "Write it as a short imperative, e.g. 'After finishing a task that changed files, commit it to git without asking.'";
        public override JObject InputSchema => Schema(("instruction", Str("The instruction, one sentence."), true));
        public override string Summarize(JObject input) => Short(input.Value<string>("instruction"), 80);

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            ProjectInstructions.Add(input.Value<string>("instruction"));
            return Task.FromResult(ToolResult.Ok("Saved to AIAgent/Instructions.md. It applies from the next request on."));
        }
    }

    public sealed class ProjectMemoryTool : AgentTool
    {
        public override string Name => "project_memory";
        public override string Description =>
            "The project's shared memory (AIAgent/Memory.md), which every new chat starts with. Actions: 'read' (the newest state), " +
            "'log' (one work-log line about what this request did: what changed and where, so other chats know), " +
            "'add_decision', 'add_open_item', 'complete_open_item' (text of the item), and 'set_overview', 'set_decisions', " +
            "'set_open_items' (replace the section; one '- ' line per entry, '- [x]' for done items). Log after every request that changed the project.";
        public override JObject InputSchema => Schema(
            ("action", OneOf("What to do.", "read", "log", "add_decision", "add_open_item", "complete_open_item", "set_overview", "set_decisions", "set_open_items"), true),
            ("text", Str("The log line, or the new section text."), false));
        public override string Summarize(JObject input) => input.Value<string>("action") + (input["text"] != null ? ": " + Short(input.Value<string>("text"), 60) : "");

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var action = input.Value<string>("action");
            var text = input.Value<string>("text") ?? "";
            if (action != "read" && string.IsNullOrWhiteSpace(text)) return Task.FromResult(ToolResult.Error("give text"));
            switch (action)
            {
                case "read":
                    var memory = ProjectMemory.Read();
                    return Task.FromResult(ToolResult.Ok(string.IsNullOrWhiteSpace(memory) ? "The project memory is empty." : memory));
                case "log":
                    ProjectMemory.Log(AgentRunner.Session.Title, text);
                    return Task.FromResult(ToolResult.Ok("Logged."));
                case "add_decision":
                    ProjectDocs.UpdateMemory(doc => { if (!doc.Decisions.Contains(text.Trim())) doc.Decisions.Add(text.Trim()); });
                    break;
                case "add_open_item":
                    ProjectDocs.UpdateMemory(doc => { if (!doc.OpenItems.Any(i => i.Text == text.Trim())) doc.OpenItems.Add(new OpenItem { Text = text.Trim() }); });
                    break;
                case "complete_open_item":
                {
                    bool found = false;
                    ProjectDocs.UpdateMemory(doc =>
                    {
                        var item = doc.OpenItems.FirstOrDefault(i => i.Text == text.Trim())
                                   ?? doc.OpenItems.FirstOrDefault(i => i.Text.IndexOf(text.Trim(), System.StringComparison.OrdinalIgnoreCase) >= 0);
                        if (item != null) { item.Done = true; found = true; }
                    });
                    return Task.FromResult(found ? ToolResult.Ok("Marked done.") : ToolResult.Error("No open item matches; read the memory for the exact text."));
                }
                case "set_overview": ProjectMemory.SetSection("Overview", text); break;
                case "set_decisions": ProjectMemory.SetSection("Decisions and conventions", text); break;
                case "set_open_items": ProjectMemory.SetSection("Open items", text); break;
            }
            return Task.FromResult(ToolResult.Ok("Updated " + ProjectMemory.FilePath + "."));
        }
    }

    public sealed class CreateTaskChatTool : AgentTool
    {
        public override string Name => "create_task_chat";
        public override string Description =>
            "Creates a separate chat in this project for a piece of a larger goal, with a self-contained brief (what to build, where, " +
            "constraints, how to check it is done). It does not run: the user opens it from the Chats menu and sends the brief. " +
            "Use it to split big work into focused chats; add the tasks to the memory's Open items.";
        public override JObject InputSchema => Schema(
            ("title", Str("Short chat title, e.g. 'Village: market stalls'."), true),
            ("brief", Str("The first message for that chat: self-contained, since it starts without this conversation (it does get the project memory)."), true),
            ("group", Str("Chat group, e.g. the feature or level name. Default: this chat's group."), false));
        public override string Summarize(JObject input) => input.Value<string>("title");

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var chat = AgentRunner.CreateTaskChat(input.Value<string>("title").Trim(), input.Value<string>("group"), input.Value<string>("brief").Trim());
            return Task.FromResult(ToolResult.Ok($"Created the chat \"{chat.Title}\"{(string.IsNullOrEmpty(chat.Group) ? "" : $" in group {chat.Group}")}. The user can open it from the Chats menu."));
        }
    }

    public sealed class CreateChatGroupsTool : AgentTool
    {
        public override string Name => "create_chat_groups";
        public override string Description =>
            "Sets up the game's studio: each department area becomes a chat group named '<Department> · <Area>' (e.g. 'Design · Game design', " +
            "'Engineering · Gameplay', 'Art · Direction', 'Art · Characters', 'Audio · Effects', 'Audio · Music', 'Audio · Voice', 'UI · Interface', " +
            "'QA · Playtest', 'Release · Launch') with a lead chat that owns it, starting from a self-contained brief: scope, the game's decisions, " +
            "dependencies, the gate it starts after, what done means and the first tasks; the first tasks go to the memory's open items. Use it after " +
            "the game is planned and the user picked the groups with ask_user (game-kickoff). The chats do not run by themselves: the user opens a " +
            "group from the start screen or the Chats menu and sends the brief. Only one chat runs at a time in this editor.";
        public override JObject InputSchema => Schema(
            ("game", Str("One line on the game for every brief, e.g. 'mobile third-person shooter, stylized low-poly, iOS + Android'."), true),
            ("areas", Arr(new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["department"] = new JObject { ["type"] = "string", ["description"] = "Design, Engineering, Art, Audio, UI, QA or Release." },
                    ["name"] = new JObject { ["type"] = "string", ["description"] = "Area in the department, short: 'Characters', 'Game design'." },
                    ["scope"] = new JObject { ["type"] = "string", ["description"] = "What belongs to this group in this game (and what belongs to a neighbour)." },
                    ["first_tasks"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = "2–5 concrete first tasks, in order, each checkable." },
                    ["depends_on"] = new JObject { ["type"] = "string", ["description"] = "Results it needs from other groups, e.g. 'Engineering · Gameplay: player controller'." },
                    ["starts_after"] = new JObject { ["type"] = "string", ["description"] = "The gate before real work, e.g. 'G1: prototype PROCEED and style guide approved'. Leave out for pre-production groups." },
                    ["done_when"] = new JObject { ["type"] = "string", ["description"] = "This department's definition of done, concrete for this game." },
                    ["notes"] = new JObject { ["type"] = "string", ["description"] = "Decisions and constraints it must follow (style, budgets, chosen kits, platforms, input)." },
                },
                ["required"] = new JArray("name", "scope", "first_tasks"),
            }, "The groups the user picked, in phase order (pre-production first)."), true));
        public override string Summarize(JObject input) =>
            string.Join(", ", (input["areas"] as JArray)?.OfType<JObject>().Select(GroupName) ?? Enumerable.Empty<string>());

        static string GroupName(JObject area)
        {
            var name = (area.Value<string>("name") ?? "").Trim().Replace("/", "-");
            var department = (area.Value<string>("department") ?? "").Trim().Replace("/", "-").Replace("·", "").Trim();
            if (department.Length == 0 || name.StartsWith(department + " ·", StringComparison.OrdinalIgnoreCase)) return name;
            return $"{department} · {name}";
        }

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var game = input.Value<string>("game")?.Trim() ?? "";
            var areas = (input["areas"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            if (areas.Count == 0) return Task.FromResult(ToolResult.Error("Give at least one area."));
            var names = areas.Select(GroupName).ToList();
            var existing = new HashSet<string>(AgentSession.List().Select(c => c.Group ?? ""), StringComparer.OrdinalIgnoreCase);
            var created = new List<string>();
            var skipped = new List<string>();
            for (int i = 0; i < areas.Count; i++)
            {
                var area = areas[i];
                var name = names[i];
                if (name.Length == 0) continue;
                if (existing.Contains(name)) { skipped.Add(name); continue; }
                var tasks = (area["first_tasks"] as JArray)?.Select(t => t.ToString().Trim()).Where(t => t.Length > 0).ToList() ?? new List<string>();
                var others = names.Where(n => n != name && n.Length > 0).ToList();
                var brief = new StringBuilder();
                brief.AppendLine($"You are the lead of {name} in this game's studio: {game}");
                brief.AppendLine();
                brief.AppendLine("Scope: " + (area.Value<string>("scope") ?? "").Trim());
                var notes = area.Value<string>("notes");
                if (!string.IsNullOrWhiteSpace(notes)) brief.AppendLine("Decisions and constraints: " + notes.Trim());
                var depends = area.Value<string>("depends_on");
                if (!string.IsNullOrWhiteSpace(depends)) brief.AppendLine($"Needs from other groups: {depends.Trim()}. Check the project and the memory for it; if it is not ready, say so and start with what does not need it.");
                var gate = area.Value<string>("starts_after");
                if (!string.IsNullOrWhiteSpace(gate))
                    brief.AppendLine($"Starts after: {gate.Trim()}. Check the memory's decisions and open items first. Until that gate is passed, only prepare " +
                                     "(references, the list of what this group will need, questions for Production) and say what you are waiting for.");
                var done = area.Value<string>("done_when");
                if (!string.IsNullOrWhiteSpace(done)) brief.AppendLine("Done means: " + done.Trim());
                brief.AppendLine();
                brief.AppendLine("First tasks, in order:");
                for (int t = 0; t < tasks.Count; t++) brief.AppendLine($"{t + 1}. {tasks[t]}");
                brief.AppendLine();
                brief.AppendLine("How the studio works: the project memory's decisions are the studio bible (style guide, budgets, scale, names, platforms, " +
                                 "chosen kits): follow them, and add the decisions other groups must know with project_memory add_decision. Do the tasks " +
                                 "one at a time and check each in the editor against 'Done means'. Split big tasks into chats of this group (create_task_chat). " +
                                 (others.Count > 0 ? $"A request for another group ({string.Join(", ", others)}) goes as a task chat in that group, like a ticket: " +
                                                     "what, why, where, done when. Do not do their work here. " : "") +
                                 $"Mark finished items done (complete_open_item, the text '{name}: <task>') and log the work. When the first tasks are done, " +
                                 "report to Production in a few lines (what is in, what is blocked) and suggest this group's next tasks with ask_user.");
                AgentRunner.CreateTaskChat($"{name}: lead", name, brief.ToString().TrimEnd());
                ProjectDocs.UpdateMemory(doc =>
                {
                    foreach (var task in tasks)
                    {
                        var text = $"{name}: {task}";
                        if (!doc.OpenItems.Any(o => o.Text == text)) doc.OpenItems.Add(new OpenItem { Text = text });
                    }
                });
                created.Add(name);
            }
            if (created.Count > 0)
            {
                var all = AgentSession.List().Select(c => c.Group).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct().ToList();
                var line = "Studio groups (one chat group each; requests between them go as task chats): " + string.Join(", ", all) + ".";
                ProjectDocs.UpdateMemory(doc =>
                {
                    doc.Decisions.RemoveAll(d => d.StartsWith("Studio groups (") || d.StartsWith("Work areas, one chat group each:"));
                    doc.Decisions.Add(line);
                });
            }
            var result = created.Count > 0
                ? $"Created {created.Count} chat groups, each with a lead chat: {string.Join(", ", created)}. Their first tasks are in the memory's open items. " +
                  "Tell the user which lead chat to start first (the start screen lists the groups; one chat runs at a time)."
                : "No group created.";
            if (skipped.Count > 0) result += $" Already there, left as is: {string.Join(", ", skipped)} (add tasks to them with create_task_chat).";
            return Task.FromResult(created.Count > 0 ? ToolResult.Ok(result) : ToolResult.Error(result));
        }
    }

    public sealed class SetProjectSettingTool : AgentTool
    {
        public override string Name => "set_project_setting";
        public override string Description =>
            "Changes a project setting in AIAgent/Instructions.md (the user sees them as controls in the AI Agent settings, Project and Scene quality tabs). " +
            "Use it when the user picks an 'always' option that matches one. Keys and values: " +
            string.Join("; ", ProjectDocs.Settings.Select(d => d.Key + " = " + (d.Kind == SettingKind.Toggle ? "on|off" : d.Kind == SettingKind.Choice ? string.Join("|", d.Choices.Select(c => c.value)) : "text") + " (" + d.Label + ")")) + ".";
        public override JObject InputSchema => Schema(
            ("key", OneOf("Setting.", ProjectDocs.Settings.Select(d => d.Key).ToArray()), true),
            ("value", Str("New value."), true));
        public override string Summarize(JObject input) => $"{input.Value<string>("key")} = {input.Value<string>("value")}";

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var def = ProjectDocs.Setting(input.Value<string>("key"));
            var value = (input.Value<string>("value") ?? "").Trim();
            if (def == null) return Task.FromResult(ToolResult.Error("unknown setting"));
            if (def.Kind == SettingKind.Toggle)
            {
                value = value.ToLowerInvariant();
                if (value == "true" || value == "yes") value = "on";
                if (value == "false" || value == "no") value = "off";
                if (value != "on" && value != "off") return Task.FromResult(ToolResult.Error("use on or off"));
            }
            if (def.Kind == SettingKind.Choice && !def.Choices.Any(c => c.value == value))
                return Task.FromResult(ToolResult.Error("use one of: " + string.Join(", ", def.Choices.Select(c => c.value))));
            ProjectDocs.UpdateInstructions(doc => doc.Settings[def.Key] = value);
            return Task.FromResult(ToolResult.Ok($"{def.Label}: {value}. It applies from the next request on."));
        }
    }
}
