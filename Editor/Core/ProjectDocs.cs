using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Sonsuzdongu.AIAgent
{
    public enum SettingKind { Toggle, Choice, Text }

    /// <summary>A project setting the editor shows as a control and the model gets as a sentence when it is not the default.</summary>
    public sealed class SettingDef
    {
        public string Key;
        public string Label;
        public SettingKind Kind;
        public string Default;
        public string Placeholder;
        /// <summary>Toggle: the sentence for on/off (null = say nothing). Choice: one per option.</summary>
        public string PromptOn, PromptOff;
        public (string value, string label, string prompt)[] Choices;
        public Func<string, string> PromptForText;
        /// <summary>Heading the settings page shows above the first setting of a group (null = the general settings).</summary>
        public string Group;
    }

    public sealed class RawSection
    {
        public string Heading;
        public string Body;
    }

    public sealed class CustomToggle
    {
        public string Text;
        public bool On;
    }

    public sealed class OpenItem
    {
        public string Text;
        public bool Done;
    }

    public sealed class InstructionsDoc
    {
        public readonly Dictionary<string, string> Settings = new Dictionary<string, string>();
        public readonly List<CustomToggle> CustomToggles = new List<CustomToggle>();
        public readonly List<string> Rules = new List<string>();
        public readonly List<RawSection> Other = new List<RawSection>();
        public string Preamble = "";
        public string Problem;

        public string Get(string key)
        {
            if (Settings.TryGetValue(key, out var value)) return value;
            return ProjectDocs.Setting(key)?.Default ?? "";
        }

        public bool IsOn(string key) => Get(key) == "on";
    }

    public sealed class MemoryDoc
    {
        public string Overview = "";
        public readonly List<string> Decisions = new List<string>();
        public readonly List<OpenItem> OpenItems = new List<OpenItem>();
        public readonly List<string> WorkLog = new List<string>();
        public readonly List<RawSection> Other = new List<RawSection>();
        public string Preamble = "";
        public string Problem;

        public bool IsEmpty => Overview.Trim().Length == 0 && Decisions.Count == 0 && OpenItems.Count == 0 && WorkLog.Count == 0 && Other.Count == 0;
    }

    /// <summary>
    /// AIAgent/Instructions.md and AIAgent/Memory.md as structured documents. The files stay plain Markdown that
    /// people can edit by hand: whatever cannot be read as a setting, rule, decision or item is kept as it is
    /// (under "other" sections) and written back unchanged, and a broken file never throws.
    /// Every change reads the file fresh, applies the change and writes it back, so edits from the settings page,
    /// the agent and a text editor do not overwrite each other.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ProjectDocs
    {
        public const string InstructionsPath = "AIAgent/Instructions.md";
        public const string MemoryPath = "AIAgent/Memory.md";

        public static event Action Changed;
        static readonly object FileLock = new object();

        public static readonly SettingDef[] Settings =
        {
            new SettingDef
            {
                Key = "git", Label = "Git commits", Kind = SettingKind.Choice, Default = "ask",
                Choices = new[]
                {
                    ("ask", "Ask before committing finished work", "Git: when finished work changed files, offer to commit it (ask_user)."),
                    ("auto", "Commit finished work without asking", "Git: when you finish work that changed files, commit it with git_commit without asking."),
                    ("never", "Never commit", "Git: never commit and don't offer to; the user commits."),
                },
            },
            new SettingDef
            {
                Key = "reuse-first", Label = "Look for existing assets and packages before building or generating", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Don't search the project, packages or the Asset Store first; build or generate directly unless the user asks to search.",
            },
            new SettingDef
            {
                Key = "visual-check", Label = "Check visual changes with a screenshot", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Don't take screenshots to check visual changes unless the user asks.",
            },
            new SettingDef
            {
                Key = "save-scenes", Label = "Save open scenes after changing them", Kind = SettingKind.Toggle, Default = "off",
                PromptOn = "Save the open scenes (manage_scene save) after you change them.",
            },
            new SettingDef
            {
                Key = "play-test", Label = "Play-test after gameplay changes", Kind = SettingKind.Toggle, Default = "off",
                PromptOn = "After gameplay or script changes, play-test briefly (play_mode, read_console) and fix what fails before you finish.",
            },
            new SettingDef
            {
                Key = "work-log", Label = "Keep the work log in the project memory", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Don't add work log lines to the project memory.",
            },
            new SettingDef
            {
                Key = "no-paid", Label = "Never use paid generation (fal.ai)", Kind = SettingKind.Toggle, Default = "off",
                PromptOn = "Never use paid tools such as generate_3d_model; suggest free alternatives instead.",
            },
            new SettingDef
            {
                Key = "language", Label = "Reply language", Kind = SettingKind.Text, Default = "", Placeholder = "the language the user writes in",
                PromptForText = v => $"Always reply in {v}.",
            },

            // Scene quality: what the scene checks look for (SceneQuality) and what happens to problems in the user's objects.
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-own", Label = "Check the agent's own placements and fix its mistakes", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Scene checks of your own changes are off in this project: tool results don't report them; fix placement problems only when the user asks.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-existing", Label = "Problems in objects the user made", Kind = SettingKind.Choice, Default = "ask",
                Choices = new[]
                {
                    ("ask", "Report them and ask before fixing", (string)null),
                    ("report", "Report them, never fix", "Scene problems in objects the user made: report them in short, never fix them unless the user names that fix."),
                    ("auto", "Fix the safe ones without asking", "Scene problems in objects the user made: fix the safe ones (check_scene fix: zfighting, floating) without asking and say in one line what you fixed; report the rest and ask before fixing them."),
                    ("off", "Don't check them", "Don't check or mention scene problems in objects the user made unless the user asks; check_scene and project_doctor still work when asked."),
                },
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-zfighting", Label = "Surfaces in the same plane that flicker (z-fighting)", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Coplanar surfaces (z-fighting) are not checked in this project.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-floating", Label = "Objects floating in the air", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Floating objects are not checked in this project; leave objects in the air where they are.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-sunken", Label = "Objects sunk deep into what they stand on", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Partly buried objects are fine in this project (rocks, plants, ruins): don't raise them.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-overlap", Label = "Objects passing through each other", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Objects passing through each other are not checked in this project.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-scale", Label = "Mirrored, skewed or extreme scale", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Scale (mirrored, skewed, extreme) is not checked in this project.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-camera", Label = "Camera clip planes and far-from-origin objects that cause flicker", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Camera clip planes and distance from the origin are not checked in this project.",
            },
            new SettingDef
            {
                Group = "Scene quality", Key = "scene-colliders", Label = "Floors and large objects without colliders", Kind = SettingKind.Toggle, Default = "on",
                PromptOff = "Missing colliders are not checked in this project.",
            },
        };

        public static SettingDef Setting(string key) => Settings.FirstOrDefault(s => s.Key == key);

        // ── Files ───────────────────────────────────────────────────────────────────────

        public static string ReadFile(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (Exception) { return null; }
        }

        static void WriteFile(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, text);
            try
            {
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            }
            catch (Exception)
            {
                File.Copy(temp, path, true);
                File.Delete(temp);
            }
        }

        public static DateTime Stamp(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
            catch (Exception) { return DateTime.MinValue; }
        }

        public static InstructionsDoc LoadInstructions() => ParseInstructions(ReadFile(InstructionsPath) ?? "");
        public static MemoryDoc LoadMemory() => ParseMemory(ReadFile(MemoryPath) ?? "");

        public static void UpdateInstructions(Action<InstructionsDoc> change)
        {
            lock (FileLock)
            {
                var doc = LoadInstructions();
                change(doc);
                WriteFile(InstructionsPath, RenderInstructions(doc));
            }
            Changed?.Invoke();
        }

        public static void UpdateMemory(Action<MemoryDoc> change)
        {
            lock (FileLock)
            {
                var doc = LoadMemory();
                change(doc);
                WriteFile(MemoryPath, RenderMemory(doc));
            }
            Changed?.Invoke();
        }

        // ── Markdown pieces ─────────────────────────────────────────────────────────────

        static readonly Regex Bullet = new Regex(@"^\s*[-*+]\s+(?:\[(?<box>[ xX])\]\s*)?(?<text>.*)$");
        static readonly Regex Tag = new Regex(@"\s*<!--\s*(?<key>[A-Za-z0-9_.\-]+)\s*(?::\s*(?<value>.*?))?\s*-->\s*$");

        static List<(string heading, List<string> lines)> Sections(string text, List<string> preamble)
        {
            var sections = new List<(string, List<string>)>();
            List<string> current = preamble;
            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (raw.StartsWith("## "))
                {
                    current = new List<string>();
                    sections.Add((raw.Substring(3).Trim(), current));
                }
                else if (raw.StartsWith("# ") && current == preamble) continue; // the title is written by us
                else current.Add(raw);
            }
            return sections;
        }

        /// <summary>Section text in one canonical shape (no trailing spaces, single blank lines), so reading and writing it again changes nothing.</summary>
        static string Body(List<string> lines)
        {
            var kept = new List<string>();
            foreach (var line in lines.Select(l => l.TrimEnd()))
            {
                if (line.Length == 0 && (kept.Count == 0 || kept[kept.Count - 1].Length == 0)) continue;
                kept.Add(line);
            }
            while (kept.Count > 0 && kept[kept.Count - 1].Length == 0) kept.RemoveAt(kept.Count - 1);
            return string.Join("\n", kept);
        }

        static string Canonical(string text) => Body((text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList());

        static void Section(StringBuilder sb, string heading, string body)
        {
            sb.AppendLine().AppendLine("## " + Clean(heading)).AppendLine();
            if (body.Length > 0) sb.AppendLine(body);
        }

        static string Clean(string s) => (s ?? "").Replace("\r", "").Replace("\n", " ").Trim();

        static string SafeTagValue(string s) => Clean(s).Replace("--", "—");

        // ── Instructions ────────────────────────────────────────────────────────────────

        const string InstructionsIntro = "The agent follows these in every chat.";

        public static InstructionsDoc ParseInstructions(string text)
        {
            var doc = new InstructionsDoc();
            try
            {
                var preamble = new List<string>();
                foreach (var (heading, lines) in Sections(text, preamble))
                {
                    var name = heading.ToLowerInvariant();
                    if (name.StartsWith("setting")) ReadSettings(doc, lines);
                    else if (name.StartsWith("rule") || name.StartsWith("instruction")) ReadRules(doc, lines);
                    else doc.Other.Add(new RawSection { Heading = heading, Body = Body(lines) });
                }
                // Text before the first section: bullets are rules (the first file format), the rest is kept.
                var keep = new List<string>();
                foreach (var line in preamble)
                {
                    var m = Bullet.Match(line);
                    if (m.Success && Clean(m.Groups["text"].Value).Length > 0) doc.Rules.Add(Clean(m.Groups["text"].Value));
                    else if (line.Trim().Length > 0 && !line.Contains(InstructionsIntro)) keep.Add(line);
                }
                doc.Preamble = Body(keep);
                MigrateCommitRule(doc);
            }
            catch (Exception e)
            {
                doc = new InstructionsDoc { Problem = "The file could not be read as settings and rules (" + e.Message + "); it is shown as text." };
                doc.Other.Add(new RawSection { Heading = "Unread text", Body = text.Trim() });
            }
            return doc;
        }

        static void ReadSettings(InstructionsDoc doc, List<string> lines)
        {
            foreach (var line in lines)
            {
                if (line.Trim().Length == 0) continue;
                var tag = Tag.Match(line);
                var withoutTag = tag.Success ? line.Substring(0, tag.Index) : line;
                var bullet = Bullet.Match(withoutTag);
                var def = tag.Success ? Setting(tag.Groups["key"].Value) : null;
                if (def != null)
                {
                    var value = tag.Groups["value"].Success ? tag.Groups["value"].Value.Trim() : "";
                    switch (def.Kind)
                    {
                        case SettingKind.Toggle:
                            if (bullet.Success && bullet.Groups["box"].Success) value = bullet.Groups["box"].Value == " " ? "off" : "on";
                            if (value != "on" && value != "off") value = def.Default;
                            break;
                        case SettingKind.Choice:
                            if (!def.Choices.Any(c => c.value == value)) value = def.Default;
                            break;
                    }
                    doc.Settings[def.Key] = value;
                }
                else if (bullet.Success && bullet.Groups["box"].Success)
                    doc.CustomToggles.Add(new CustomToggle { Text = Clean(bullet.Groups["text"].Value), On = bullet.Groups["box"].Value != " " });
                else if (bullet.Success)
                {
                    if (Clean(bullet.Groups["text"].Value).Length > 0) doc.Rules.Add(Clean(bullet.Groups["text"].Value));
                }
                else doc.Rules.Add(Clean(line));
            }
        }

        static void ReadRules(InstructionsDoc doc, List<string> lines)
        {
            foreach (var line in lines)
            {
                if (line.Trim().Length == 0) continue;
                var bullet = Bullet.Match(line);
                if (bullet.Success && bullet.Groups["box"].Success)
                    doc.CustomToggles.Add(new CustomToggle { Text = Clean(bullet.Groups["text"].Value), On = bullet.Groups["box"].Value != " " });
                else if (bullet.Success) { if (Clean(bullet.Groups["text"].Value).Length > 0) doc.Rules.Add(Clean(bullet.Groups["text"].Value)); }
                else if (line.StartsWith("  ") && doc.Rules.Count > 0) doc.Rules[doc.Rules.Count - 1] += " " + line.Trim();
                else doc.Rules.Add(Clean(line));
            }
        }

        /// <summary>The "Always commit my work" answer used to be saved as a sentence; it is the git setting now.</summary>
        static void MigrateCommitRule(InstructionsDoc doc)
        {
            if (doc.Settings.ContainsKey("git")) return;
            var rule = doc.Rules.FirstOrDefault(r =>
            {
                var l = r.ToLowerInvariant();
                return l.Contains("commit") && (l.Contains("without asking") || l.Contains("automatically") || l.StartsWith("always commit"));
            });
            if (rule == null) return;
            doc.Settings["git"] = "auto";
            doc.Rules.Remove(rule);
        }

        public static string RenderInstructions(InstructionsDoc doc)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# AI Agent instructions for this project");
            sb.AppendLine();
            sb.AppendLine(InstructionsIntro + " Edit them in the AI Agent settings (Project and Scene quality tabs), or here: one item per line; settings keep their <!-- key --> tag.");
            if (Canonical(doc.Preamble).Length > 0) sb.AppendLine().AppendLine(Canonical(doc.Preamble));
            sb.AppendLine().AppendLine("## Settings").AppendLine();
            foreach (var def in Settings)
            {
                var value = doc.Get(def.Key);
                switch (def.Kind)
                {
                    case SettingKind.Toggle:
                        sb.AppendLine($"- [{(value == "on" ? "x" : " ")}] {def.Label} <!-- {def.Key} -->");
                        break;
                    case SettingKind.Choice:
                        var choice = def.Choices.FirstOrDefault(c => c.value == value);
                        sb.AppendLine($"- {def.Label}: {choice.label ?? value} <!-- {def.Key}: {value} -->");
                        break;
                    case SettingKind.Text:
                        sb.AppendLine($"- {def.Label}: {(value.Length == 0 ? def.Placeholder : SafeTagValue(value))} <!-- {def.Key}: {SafeTagValue(value)} -->");
                        break;
                }
            }
            foreach (var toggle in doc.CustomToggles.Where(t => t.Text.Length > 0))
                sb.AppendLine($"- [{(toggle.On ? "x" : " ")}] {Clean(toggle.Text).Replace("<!--", "<!—")}"); // never read back as a setting tag
            Section(sb, "Rules", string.Join("\n", doc.Rules.Where(r => Clean(r).Length > 0).Select(r => "- " + Clean(r))));
            foreach (var section in doc.Other) Section(sb, section.Heading, Canonical(section.Body));
            return sb.ToString().Trim() + "\n";
        }

        /// <summary>The instructions as the model gets them: only settings that differ from the default, the rules and other notes.</summary>
        public static string InstructionsPrompt()
        {
            var doc = LoadInstructions();
            var lines = new List<string>();
            foreach (var def in Settings)
            {
                var value = doc.Get(def.Key);
                if (value == def.Default) continue;
                string sentence = null;
                switch (def.Kind)
                {
                    case SettingKind.Toggle: sentence = value == "on" ? def.PromptOn : def.PromptOff; break;
                    case SettingKind.Choice: sentence = def.Choices.FirstOrDefault(c => c.value == value).prompt; break;
                    case SettingKind.Text: sentence = value.Trim().Length > 0 ? def.PromptForText(value.Trim()) : null; break;
                }
                if (!string.IsNullOrEmpty(sentence)) lines.Add("- " + sentence);
            }
            foreach (var toggle in doc.CustomToggles.Where(t => t.On && t.Text.Length > 0)) lines.Add("- " + toggle.Text);
            foreach (var rule in doc.Rules) lines.Add("- " + rule);
            if (doc.Preamble.Trim().Length > 0) lines.Add(doc.Preamble.Trim());
            foreach (var section in doc.Other.Where(s => (s.Body ?? "").Trim().Length > 0)) lines.Add($"{section.Heading}:\n{section.Body.Trim()}");
            if (lines.Count == 0) return null;
            return "Standing instructions for this project (AIAgent/Instructions.md, set by the user; they override the defaults above):\n" + string.Join("\n", lines);
        }

        // ── Memory ──────────────────────────────────────────────────────────────────────

        const string MemoryIntro = "Kept by the AI Agent and shared with the project";

        public static MemoryDoc ParseMemory(string text)
        {
            var doc = new MemoryDoc();
            try
            {
                var preamble = new List<string>();
                foreach (var (heading, lines) in Sections(text, preamble))
                {
                    var name = heading.ToLowerInvariant();
                    if (name.StartsWith("overview")) doc.Overview = Canonical(doc.Overview + "\n\n" + Body(lines));
                    else if (name.StartsWith("decision") || name.StartsWith("convention")) ReadList(lines, doc.Decisions);
                    else if (name.StartsWith("open")) ReadItems(lines, doc.OpenItems);
                    else if (name.StartsWith("work log") || name == "log") ReadList(lines, doc.WorkLog);
                    else doc.Other.Add(new RawSection { Heading = heading, Body = Body(lines) });
                }
                doc.Preamble = Body(preamble.Where(l => !l.Contains(MemoryIntro)).ToList());
            }
            catch (Exception e)
            {
                doc = new MemoryDoc { Problem = "The file could not be read in sections (" + e.Message + "); it is shown as text." };
                doc.Other.Add(new RawSection { Heading = "Unread text", Body = text.Trim() });
            }
            return doc;
        }

        static void ReadList(List<string> lines, List<string> list)
        {
            foreach (var line in lines)
            {
                if (line.Trim().Length == 0) continue;
                var bullet = Bullet.Match(line);
                if (bullet.Success) { if (Clean(bullet.Groups["text"].Value).Length > 0) list.Add(Clean(bullet.Groups["text"].Value)); }
                else if (line.StartsWith("  ") && list.Count > 0) list[list.Count - 1] += " " + line.Trim();
                else list.Add(Clean(line));
            }
        }

        static void ReadItems(List<string> lines, List<OpenItem> items)
        {
            foreach (var line in lines)
            {
                if (line.Trim().Length == 0) continue;
                var bullet = Bullet.Match(line);
                if (bullet.Success)
                {
                    var itemText = Clean(bullet.Groups["text"].Value);
                    if (itemText.Length > 0)
                        items.Add(new OpenItem { Text = itemText, Done = bullet.Groups["box"].Success && bullet.Groups["box"].Value != " " });
                }
                else if (line.StartsWith("  ") && items.Count > 0) items[items.Count - 1].Text += " " + line.Trim();
                else items.Add(new OpenItem { Text = Clean(line) });
            }
        }

        public static string RenderMemory(MemoryDoc doc, int maxLog = int.MaxValue, bool forPrompt = false)
        {
            var sb = new StringBuilder();
            if (!forPrompt)
            {
                sb.AppendLine("# Project memory").AppendLine();
                sb.AppendLine(MemoryIntro + "; every new chat reads it. Edit it in the AI Agent settings › Memory, or here.");
                if (Canonical(doc.Preamble).Length > 0) sb.AppendLine().AppendLine(Canonical(doc.Preamble));
            }
            var overview = Canonical(doc.Overview);
            if (!forPrompt || overview.Length > 0) Section(sb, "Overview", overview);
            if (!forPrompt || doc.Decisions.Count > 0)
                Section(sb, "Decisions and conventions", string.Join("\n", doc.Decisions.Where(d => Clean(d).Length > 0).Select(d => "- " + Clean(d))));
            if (!forPrompt || doc.OpenItems.Count > 0)
                Section(sb, "Open items", string.Join("\n", doc.OpenItems.Where(i => Clean(i.Text).Length > 0).Select(i => $"- [{(i.Done ? "x" : " ")}] {Clean(i.Text)}")));
            foreach (var section in doc.Other) Section(sb, section.Heading, Canonical(section.Body));
            if (!forPrompt || doc.WorkLog.Count > 0)
            {
                var shown = doc.WorkLog.Where(e => Clean(e).Length > 0).ToList();
                var total = shown.Count;
                shown = shown.Skip(Math.Max(0, shown.Count - maxLog)).ToList();
                Section(sb, "Work log" + (shown.Count < total ? $" (newest {shown.Count} of {total})" : ""), string.Join("\n", shown.Select(e => "- " + Clean(e))));
            }
            return sb.ToString().Trim() + "\n";
        }

        public static string MemoryPrompt(int maxLog = 60)
        {
            var doc = LoadMemory();
            return doc.IsEmpty ? null : RenderMemory(doc, maxLog, true).Trim();
        }

        /// <summary>Lines of a section the model sent as one text ("- a\n- [x] b").</summary>
        public static List<string> SplitLines(string text)
        {
            var list = new List<string>();
            ReadList((text ?? "").Replace("\r\n", "\n").Split('\n').ToList(), list);
            return list;
        }

        public static List<OpenItem> SplitItems(string text)
        {
            var items = new List<OpenItem>();
            ReadItems((text ?? "").Replace("\r\n", "\n").Split('\n').ToList(), items);
            return items;
        }
    }
}
