using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    public sealed class FindAssetsTool : AgentTool
    {
        public override string Name => "find_assets";
        public override string Description =>
            "Searches the project's assets with Unity's search filter: words match names, 't:Type' filters by type, 'l:Label' by label. " +
            "Examples: 't:Prefab tree', 't:Material', 'Player t:Script', 't:Texture2D grass', 't:AudioClip'.";
        public override JObject InputSchema => Schema(
            ("query", Str("Search filter."), true),
            ("folder", Str("Only search under this folder, e.g. 'Assets/Art'."), false),
            ("limit", Int("Maximum results. Default 50."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var folder = input.Value<string>("folder");
            int limit = input.Value<int?>("limit") ?? 50;
            var guids = string.IsNullOrEmpty(folder)
                ? AssetDatabase.FindAssets(input.Value<string>("query"))
                : AssetDatabase.FindAssets(input.Value<string>("query"), new[] { folder.TrimEnd('/') });
            var sb = new StringBuilder();
            foreach (var guid in guids.Take(limit))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                sb.AppendLine($"{path} ({type?.Name ?? "?"})");
            }
            if (guids.Length > limit) sb.AppendLine($"… {guids.Length - limit} more");
            return Task.FromResult(ToolResult.Ok(guids.Length == 0 ? "No assets match." : sb.ToString()));
        }
    }

    public sealed class CreateMaterialTool : AgentTool
    {
        public override string Name => "create_material";
        public override string Description =>
            "Creates a material asset for the project's render pipeline (default shader unless one is named) and optionally assigns it to objects' renderers.";
        public override JObject InputSchema => Schema(
            ("name", Str("Material name."), true),
            ("folder", Str("Folder to save it in. Default 'Assets/AIAgent/Materials'."), false),
            ("shader", Str("Shader name, e.g. 'Universal Render Pipeline/Lit'. Default: the pipeline's default."), false),
            ("color", Str("Base color: '#RRGGBB', a name, or 'r,g,b,a' (0-1). Alpha below 1 makes it transparent."), false),
            ("metallic", Num("0-1."), false),
            ("smoothness", Num("0-1."), false),
            ("emission", Str("Emission color (HDR allowed as 'r,g,b' above 1)."), false),
            ("texture", Str("Base map texture asset path."), false),
            ("assign_to", Arr(Str("Object path or #id."), "Objects whose renderers get this material."), false));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            Shader shader = AssetHelpers.DefaultShader();
            var shaderName = input.Value<string>("shader");
            if (!string.IsNullOrEmpty(shaderName))
            {
                shader = Shader.Find(shaderName);
                if (shader == null) return Task.FromResult(ToolResult.Error($"no shader named '{shaderName}'"));
            }
            if (shader == null) return Task.FromResult(ToolResult.Error("no default shader found; name one"));

            var material = new Material(shader) { name = input.Value<string>("name") };
            var props = new JObject();
            foreach (var key in new[] { "color", "metallic", "smoothness", "emission", "texture" })
                if (input[key] != null) props[key] = input[key];
            var lines = props.Count > 0 ? MaterialProperties.Apply(material, props, out _) : new List<string>();
            if (input["color"] != null && ValueParser.TryColor(input["color"], out var c, out _) && c.a < 1f)
                AssetHelpers.MakeTransparent(material);

            var requestedFolder = (input.Value<string>("folder") ?? "Assets/AIAgent/Materials").TrimEnd('/');
            if (!Sandbox.SandboxPolicy.CheckWritablePath(requestedFolder + "/material.mat", out _, out var folderError))
                return Task.FromResult(ToolResult.Error(folderError));
            var folder = AssetHelpers.EnsureFolder(requestedFolder);
            var path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{Sanitize(material.name)}.mat");
            AssetDatabase.CreateAsset(material, path);

            var assigned = new List<string>();
            var errors = new List<string>();
            foreach (var go in ObjectResolver.FindMany(input["assign_to"], errors))
            {
                var renderer = go.GetComponent<Renderer>();
                if (renderer == null) { errors.Add(go.name + " has no renderer"); continue; }
                Undo.RecordObject(renderer, "AI Agent: assign material");
                renderer.sharedMaterial = material;
                SceneDirty.Mark(go);
                assigned.Add(ObjectResolver.Describe(go));
            }

            var text = $"Created {path} ({shader.name}).";
            if (lines.Count > 0) text += "\n" + string.Join("\n", lines);
            if (assigned.Count > 0) text += "\nAssigned to: " + string.Join(", ", assigned);
            if (errors.Count > 0) text += "\nProblems: " + string.Join("; ", errors);
            return Task.FromResult(ToolResult.Ok(text));
        }

        static string Sanitize(string name) =>
            string.Concat((name ?? "Material").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
    }

    public sealed class ReadFileTool : AgentTool
    {
        public override string Name => "read_file";
        public override string Description =>
            "Reads a text file of the project (scripts, shaders, JSON, settings) with line numbers. Paths are relative to the project folder, e.g. 'Assets/Scripts/Player.cs'.";
        public override JObject InputSchema => Schema(
            ("path", Str("File path relative to the project folder."), true),
            ("start_line", Int("First line, 1-based. Default 1."), false),
            ("max_lines", Int("How many lines. Default 400."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var path = input.Value<string>("path");
            if (!AssetHelpers.IsInsideProject(path, out var full, out var error)) return Task.FromResult(ToolResult.Error(error));
            if (!File.Exists(full)) return Task.FromResult(ToolResult.Error($"no file '{path}'"));
            var info = new FileInfo(full);
            if (info.Length > 2_000_000) return Task.FromResult(ToolResult.Error("the file is over 2 MB"));
            var lines = File.ReadAllLines(full);
            int start = Math.Max(1, input.Value<int?>("start_line") ?? 1);
            int count = Math.Max(1, input.Value<int?>("max_lines") ?? 400);
            var sb = new StringBuilder($"{path} ({lines.Length} lines)\n");
            for (int i = start - 1; i < Math.Min(lines.Length, start - 1 + count); i++)
                sb.Append(i + 1).Append('\t').AppendLine(lines[i]);
            if (start - 1 + count < lines.Length) sb.AppendLine($"… {lines.Length - (start - 1 + count)} more lines");
            return Task.FromResult(ToolResult.Ok(sb.ToString()));
        }
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class FileWriting
    {
        static readonly string[] CompiledExtensions = { ".cs", ".asmdef", ".asmref", ".rsp" };

        public static bool CheckPath(string path, out string full, out string error) =>
            Sandbox.SandboxPolicy.CheckWritablePath(path, out full, out error, allowCode: true);

        /// <summary>With the sandbox on, a script is compiled and checked before it is written.</summary>
        public static async Task<string> CheckScript(string path, string content, ToolContext context)
        {
            if (!AgentSettings.Sandbox || Path.GetExtension(path).ToLowerInvariant() != ".cs") return null;
            var defines = EditorUserBuildSettings.activeScriptCompilationDefines;
            var directive = Sandbox.SandboxPolicy.CheckDirectives(content, defines);
            if (directive != null) return "Sandbox: " + directive + ".";
            var sources = new List<(string, string)> { (path, content) };
            foreach (var other in context.PathsToImport.Where(p => p != path && p.EndsWith(".cs") && File.Exists(p)))
                sources.Add((other, File.ReadAllText(other)));
            context.Report("Checking the script");
            var (assembly, errors) = await SnippetCompiler.Compile(sources, "ScriptCheck_" + Guid.NewGuid().ToString("N"), defines);
            if (assembly == null)
                return "Not written: in sandbox mode a script must compile on its own (with the project's existing code and the scripts " +
                       "written earlier in this request) before it is saved. Write the scripts it needs first. Compiler:\n" + errors;
            var problems = Sandbox.SandboxPolicy.CheckAssembly(assembly);
            return problems.Count == 0 ? null
                : "Not written: the sandbox does not allow this script to use " + string.Join(", ", problems) +
                  ". Scripts may not touch files, the network, processes, reflection or native code directly.";
        }

        public static string Backup(string path, string full)
        {
            if (!File.Exists(full)) return null;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backup = Path.Combine("Library", "AIAgent", "Backups", stamp, path);
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            File.Copy(full, backup, true);
            return backup;
        }

        public static ToolResult Finish(string path, ToolContext context, string text)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (CompiledExtensions.Contains(extension))
            {
                if (EditorApplication.isPlaying)
                    return ToolResult.Ok(text + " Unity is in Play mode: the script compiles after Play mode ends.");
                if (!context.Defer(DeferKind.Compile))
                    return ToolResult.Ok(text + " It will compile after the pending play-mode change; check read_console next turn.");
                context.PathsToImport.Add(path);
                return new ToolResult { Text = text, Deferred = true };
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return ToolResult.Ok(text + " Imported.");
        }
    }

    public sealed class WriteFileTool : AgentTool
    {
        public override string Name => "write_file";
        public override string Description =>
            "Creates or overwrites a text file under Assets/ (C# scripts, shaders, JSON, …). For scripts the result arrives after Unity " +
            "has compiled and reports compile errors, which you should fix. The previous version is kept in Library/AIAgent/Backups. " +
            "A MonoBehaviour class must be in a file with the same name as the class.";
        public override JObject InputSchema => Schema(
            ("path", Str("Path like 'Assets/Scripts/Rotator.cs'."), true),
            ("content", Str("The whole file content."), true));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string Summarize(JObject input) => input.Value<string>("path");

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var path = input.Value<string>("path").Replace('\\', '/');
            if (!FileWriting.CheckPath(path, out var full, out var error)) return ToolResult.Error(error);
            var content = input.Value<string>("content") ?? "";
            var rejected = await FileWriting.CheckScript(path, content, context);
            if (rejected != null) return ToolResult.Error(rejected);
            bool existed = File.Exists(full);
            var backup = FileWriting.Backup(path, full);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content, new UTF8Encoding(false));
            var text = $"{(existed ? "Overwrote" : "Created")} {path} ({content.Split('\n').Length} lines)." + (backup != null ? $" Backup: {backup}." : "");
            return FileWriting.Finish(path, context, text);
        }
    }

    public sealed class EditFileTool : AgentTool
    {
        public override string Name => "edit_file";
        public override string Description =>
            "Replaces text in an existing file under Assets/: old_text must appear exactly once (include surrounding lines to make it unique) " +
            "unless replace_all is true. Scripts are compiled and errors reported, as with write_file.";
        public override JObject InputSchema => Schema(
            ("path", Str("File path like 'Assets/Scripts/Player.cs'."), true),
            ("old_text", Str("Exact text to replace."), true),
            ("new_text", Str("Replacement text."), true),
            ("replace_all", Bool("Replace every occurrence. Default false."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string Summarize(JObject input) => input.Value<string>("path");

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var path = input.Value<string>("path").Replace('\\', '/');
            if (!FileWriting.CheckPath(path, out var full, out var error)) return ToolResult.Error(error);
            if (!File.Exists(full)) return ToolResult.Error($"no file '{path}'; use write_file to create it");
            var text = File.ReadAllText(full);
            var oldText = input.Value<string>("old_text");
            var newText = input.Value<string>("new_text") ?? "";
            if (string.IsNullOrEmpty(oldText)) return ToolResult.Error("old_text is empty");

            // Files may use CRLF while the model writes LF.
            if (!text.Contains(oldText) && text.Contains("\r\n"))
            {
                oldText = oldText.Replace("\r\n", "\n").Replace("\n", "\r\n");
                newText = newText.Replace("\r\n", "\n").Replace("\n", "\r\n");
            }
            int count = CountOccurrences(text, oldText);
            if (count == 0) return ToolResult.Error("old_text was not found; read_file shows the current text");
            bool all = input.Value<bool?>("replace_all") ?? false;
            if (count > 1 && !all) return ToolResult.Error($"old_text appears {count} times; add surrounding lines or pass replace_all");

            var updated = all ? text.Replace(oldText, newText) : ReplaceFirst(text, oldText, newText);
            var rejected = await FileWriting.CheckScript(path, updated, context);
            if (rejected != null) return ToolResult.Error(rejected);
            var backup = FileWriting.Backup(path, full);
            File.WriteAllText(full, updated, new UTF8Encoding(false));
            return (FileWriting.Finish(path, context, $"Edited {path} ({(all ? count : 1)} replacement{(all && count > 1 ? "s" : "")}). Backup: {backup}."));
        }

        static int CountOccurrences(string text, string part)
        {
            int count = 0, index = 0;
            while ((index = text.IndexOf(part, index, StringComparison.Ordinal)) >= 0) { count++; index += part.Length; }
            return count;
        }

        static string ReplaceFirst(string text, string oldText, string newText)
        {
            int index = text.IndexOf(oldText, StringComparison.Ordinal);
            return text.Substring(0, index) + newText + text.Substring(index + oldText.Length);
        }
    }
}
