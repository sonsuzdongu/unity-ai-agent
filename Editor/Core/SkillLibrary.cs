using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;

namespace Sonsuzdongu.AIAgent
{
    public sealed class Skill
    {
        public string Name;
        public string Description;
        public string Path;
        public bool FromProject;
    }

    /// <summary>
    /// Skills are markdown playbooks with a name/description header. Built-in ones ship in the package's
    /// Skills folder; a project can add or override them in AIAgent/Skills. The model sees the list and loads
    /// a skill's text with load_skill when a request matches it.
    /// </summary>
    public static class SkillLibrary
    {
        public const string ProjectFolder = "AIAgent/Skills";

        static string PackageFolder()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SkillLibrary).Assembly);
            var root = info != null ? info.resolvedPath : System.IO.Path.GetFullPath(AgentPackage.AssetPath);
            return System.IO.Path.Combine(root, "Skills");
        }

        public static List<Skill> All()
        {
            var byName = new Dictionary<string, Skill>(StringComparer.OrdinalIgnoreCase);
            void Scan(string folder, bool fromProject)
            {
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.GetFiles(folder, "*.md").OrderBy(f => f))
                {
                    var (name, description) = Header(file);
                    if (string.IsNullOrEmpty(name)) name = System.IO.Path.GetFileNameWithoutExtension(file);
                    byName[name] = new Skill { Name = name, Description = description ?? "", Path = file, FromProject = fromProject };
                }
            }
            Scan(PackageFolder(), false);
            Scan(ProjectFolder, true);
            return byName.Values.OrderBy(s => s.Name).ToList();
        }

        static (string name, string description) Header(string file)
        {
            string name = null, description = null;
            try
            {
                var lines = File.ReadLines(file).Take(12).ToList();
                if (lines.Count == 0 || lines[0].Trim() != "---") return (null, null);
                foreach (var line in lines.Skip(1))
                {
                    if (line.Trim() == "---") break;
                    var colon = line.IndexOf(':');
                    if (colon < 0) continue;
                    var key = line.Substring(0, colon).Trim();
                    var value = line.Substring(colon + 1).Trim().Trim('"');
                    if (key == "name") name = value;
                    else if (key == "description") description = value;
                }
            }
            catch (IOException) { /* unreadable: skipped */ }
            return (name, description);
        }

        public static Skill Find(string name) => All().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The skill text without its header.</summary>
        public static string Body(Skill skill)
        {
            var text = File.ReadAllText(skill.Path).Replace("\r\n", "\n");
            if (text.StartsWith("---"))
            {
                int end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
                if (end > 0) text = text.Substring(end + 4);
            }
            return text.Trim();
        }

        /// <summary>The system prompt part that lists the skills.</summary>
        public static string PromptList()
        {
            var skills = All();
            if (skills.Count == 0) return null;
            var sb = new StringBuilder("Skills: playbooks for common game-development jobs. When a request matches one, load it with load_skill before you start and follow it (adapting to what the user asked):\n");
            foreach (var s in skills) sb.Append("- ").Append(s.Name).Append(": ").AppendLine(s.Description);
            return sb.ToString().TrimEnd();
        }
    }

    namespace Tools
    {
        public sealed class LoadSkillTool : AgentTool
        {
            public override string Name => "load_skill";
            public override string Description => "Loads a skill (a playbook listed in your instructions) by name and returns its text to follow.";
            public override JObject InputSchema => Schema(("name", Str("Skill name, e.g. 'game-kickoff'."), true));
            public override ToolRisk Risk => ToolRisk.ReadOnly;
            public override string Summarize(JObject input) => input.Value<string>("name");

            public override Task<ToolResult> Run(JObject input, ToolContext context)
            {
                var skill = SkillLibrary.Find(input.Value<string>("name"));
                if (skill == null)
                    return Task.FromResult(ToolResult.Error("No such skill. Available: " + string.Join(", ", SkillLibrary.All().Select(s => s.Name))));
                return Task.FromResult(ToolResult.Ok($"Skill {skill.Name}{(skill.FromProject ? " (project)" : "")}:\n\n{SkillLibrary.Body(skill)}"));
            }
        }
    }
}
