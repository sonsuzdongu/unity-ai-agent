using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    public sealed class ExecuteCSharpTool : AgentTool
    {
        public override string Name => "execute_csharp";
        public override string Description =>
            (AgentSettings.Sandbox
                ? "SANDBOX ON: the code is checked before it runs and may not use System.IO files, the network, processes, reflection, " +
                  "native calls, EditorPrefs or menu items. For files inside the project use AgentFiles (ReadAllText, WriteAllText, " +
                  "WriteAllBytes, GetFiles, Delete; writes only under Assets/, then AssetDatabase.Refresh()). "
                : "") +
            "Compiles and runs C# in the editor, with access to UnityEngine and UnityEditor and the project's own scripts. " +
            "code is the body of a static method that may 'return' a value (shown to you, lists item by item); Debug.Log output is captured. " +
            "Use it for anything the other tools don't cover: bulk edits, procedural placement, project settings, editor APIs. " +
            "Record changes with Undo (Undo.RegisterCreatedObjectUndo, Undo.RecordObject, Undo.AddComponent, Undo.DestroyObjectImmediate) " +
            "so the user can undo them, and call EditorSceneManager.MarkSceneDirty for scene changes. " +
            "Default usings: System, System.Linq, System.Collections.Generic, System.IO, System.Text, UnityEngine, UnityEditor, " +
            "UnityEngine.SceneManagement, UnityEditor.SceneManagement; Object means UnityEngine.Object.";
        public override JObject InputSchema => Schema(
            ("code", Str("Method body. Example: var cubes = " + UnityCompat.FindExample + "; return cubes.Length;"), true),
            ("usings", Arr(Str("Namespace, e.g. 'UnityEngine.Rendering.Universal'."), "Extra using directives."), false),
            ("extra_code", Str("Extra classes or helper types placed next to the method's class."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string Summarize(JObject input) => Short(input.Value<string>("code"), 80);

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var usings = new List<string>
            {
                "System", "System.Collections", "System.Collections.Generic", "System.IO", "System.Linq", "System.Text",
                "UnityEngine", "UnityEditor", "UnityEngine.SceneManagement", "UnityEditor.SceneManagement",
                "Sonsuzdongu.AIAgent.Sandbox",
            };
            if (input["usings"] is JArray extra) usings.AddRange(extra.Values<string>().Where(u => !string.IsNullOrWhiteSpace(u)));

            var className = "Snippet_" + Guid.NewGuid().ToString("N");
            var source = new StringBuilder();
            foreach (var u in usings.Distinct()) source.Append("using ").Append(u.Trim().TrimEnd(';')).AppendLine(";");
            source.AppendLine("using Object = UnityEngine.Object;");
            source.AppendLine("namespace AIAgentSnippets {");
            var extraCode = input.Value<string>("extra_code");
            if (!string.IsNullOrWhiteSpace(extraCode))
            {
                source.AppendLine("#line 1 \"extra_code\"");
                source.AppendLine(extraCode);
                source.AppendLine("#line default");
            }
            source.AppendLine($"public static class {className} {{");
            source.AppendLine("public static object Run() {");
            source.AppendLine("#line 1 \"code\"");
            source.AppendLine(input.Value<string>("code"));
            source.AppendLine("#line default");
            source.AppendLine("return null; } } }");

            var (assembly, errors) = await SnippetCompiler.Compile(new List<(string, string)> { ("snippet.cs", source.ToString()) }, className, null);
            if (assembly == null) return ToolResult.Error("Compile failed:\n" + errors);
            if (AgentSettings.Sandbox)
            {
                var problems = Sandbox.SandboxPolicy.CheckAssembly(assembly);
                if (problems.Count > 0)
                    return ToolResult.Error("Not run: the sandbox does not allow " + string.Join(", ", problems) +
                                            ". Use the agent's tools, or AgentFiles for files inside the project.");
            }

            var method = assembly.GetType("AIAgentSnippets." + className)?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
            if (method == null) return ToolResult.Error("internal error: snippet method not found");

            var logs = new StringBuilder();
            void OnLog(string message, string stack, LogType type)
            {
                if (logs.Length > 20000) return;
                logs.Append('[').Append(type).Append("] ").AppendLine(message);
            }

            Application.logMessageReceived += OnLog;
            object value;
            try
            {
                value = method.Invoke(null, null);
            }
            catch (TargetInvocationException e)
            {
                var inner = e.InnerException ?? e;
                return ToolResult.Error($"{inner.GetType().Name}: {inner.Message}\n{FirstLines(inner.StackTrace, 12)}" +
                                        (logs.Length > 0 ? "\nLog:\n" + logs : ""));
            }
            finally
            {
                Application.logMessageReceived -= OnLog;
            }

            var text = new StringBuilder();
            text.AppendLine("Returned: " + ResultFormatter.Format(value));
            if (logs.Length > 0) text.Append("Log:\n").Append(logs);
            return ToolResult.Ok(text.ToString());
        }

        static string FirstLines(string s, int count) =>
            s == null ? "" : string.Join("\n", s.Split('\n').Where(l => !l.Contains("System.Reflection")).Take(count));
    }

    static class ResultFormatter
    {
        public static string Format(object value, int depth = 0)
        {
            switch (value)
            {
                case null: return "null";
                case string s: return s;
                case GameObject go: return go.scene.IsValid() ? ObjectResolver.Describe(go) : $"{go.name} (prefab asset {AssetDatabase.GetAssetPath(go)})";
                case Component c: return $"{c.GetType().Name} on {(c.gameObject.scene.IsValid() ? ObjectResolver.Describe(c.gameObject) : c.gameObject.name)}";
                case Object o:
                {
                    var path = AssetDatabase.GetAssetPath(o);
                    return $"{o.name} ({o.GetType().Name}{(string.IsNullOrEmpty(path) ? "" : ", " + path)})";
                }
                case Vector3 v: return ValueParser.Format(v);
                case IDictionary dict when depth < 2:
                {
                    var sb = new StringBuilder();
                    int n = 0;
                    foreach (DictionaryEntry e in dict)
                    {
                        if (n++ >= 100) { sb.AppendLine("…"); break; }
                        sb.AppendLine($"{Format(e.Key, depth + 1)}: {Format(e.Value, depth + 1)}");
                    }
                    return $"{dict.Count} entries\n{sb}";
                }
                case IEnumerable list when depth < 2:
                {
                    var items = new List<string>();
                    int total = 0;
                    foreach (var item in list)
                    {
                        if (total++ < 200) items.Add(Format(item, depth + 1));
                    }
                    var more = total > 200 ? $"\n… {total - 200} more" : "";
                    return $"{total} items\n" + string.Join("\n", items) + more;
                }
                default: return value.ToString();
            }
        }
    }

    /// <summary>Compiles C# snippets with the Roslyn compiler that ships with the editor, so the snippet can use modern C#.</summary>
    public static class SnippetCompiler
    {
        static string FindInEditor(params string[] relativeOptions)
        {
            var contents = EditorApplication.applicationContentsPath;
            foreach (var relative in relativeOptions)
            {
                foreach (var root in new[] { contents, Path.Combine(contents, "Resources", "Scripting") })
                {
                    var candidate = Path.Combine(root, relative);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        /// <summary>Roslyn inside the editor's .NET SDK (Unity 6.7): the newest DotNetSdk/sdk/<version>/Roslyn/bincore/csc.dll.</summary>
        static string SdkCompiler()
        {
            foreach (var root in new[] { EditorApplication.applicationContentsPath, Path.Combine(EditorApplication.applicationContentsPath, "Resources", "Scripting") })
            {
                var sdk = Path.Combine(root, "DotNetSdk", "sdk");
                if (!Directory.Exists(sdk)) continue;
                var csc = Directory.GetDirectories(sdk)
                    .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : new Version(0, 0))
                    .Select(d => Path.Combine(d, "Roslyn", "bincore", "csc.dll"))
                    .FirstOrDefault(File.Exists);
                if (csc != null) return csc;
            }
            return null;
        }

        /// <summary>Compiles C# files into an in-memory assembly that references everything the editor has loaded.</summary>
        public static async Task<(Assembly assembly, string errors)> Compile(IList<(string path, string text)> sources, string name, IEnumerable<string> defines)
        {
            // Unity 6.3 ships NetCoreRuntime + DotNetSdkRoslyn; Unity 6.7 a full DotNetSdk with Roslyn inside it.
            var dotnet = FindInEditor(Path.Combine("NetCoreRuntime", "dotnet"), Path.Combine("NetCoreRuntime", "dotnet.exe"),
                                      Path.Combine("DotNetSdk", "dotnet"), Path.Combine("DotNetSdk", "dotnet.exe"));
            var csc = FindInEditor(Path.Combine("DotNetSdkRoslyn", "csc.dll")) ?? SdkCompiler();
            if (dotnet == null || csc == null) return (null, "the editor's C# compiler (NetCoreRuntime/DotNetSdkRoslyn or DotNetSdk) was not found");

            var dir = Path.GetFullPath(Path.Combine("Library", "AIAgent", "Snippets"));
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir))
                if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1))
                    try { File.Delete(old); } catch { /* in use */ }
            var outputPath = Path.Combine(dir, name + ".dll");
            var responsePath = Path.Combine(dir, name + ".rsp");
            var sourcePaths = new List<string>();
            for (int s = 0; s < sources.Count; s++)
            {
                var sourcePath = Path.Combine(dir, $"{name}_{s}_{Path.GetFileName(sources[s].path)}");
                File.WriteAllText(sourcePath, sources[s].text);
                sourcePaths.Add(sourcePath);
            }

            var rsp = new StringBuilder();
            rsp.AppendLine("-target:library");
            rsp.AppendLine("-nologo");
            rsp.AppendLine("-noconfig");
            rsp.AppendLine("-nostdlib+");
            rsp.AppendLine("-langversion:9.0");
            rsp.AppendLine("-preferreduilang:en-US"); // the model reads these; keep them English whatever the OS language
            rsp.AppendLine("-nowarn:0162,0168,0219,0414,0436,0618,0649,1701,1702");
            if (defines != null && defines.Any()) rsp.AppendLine("-define:" + string.Join(";", defines));
            rsp.AppendLine($"-out:\"{outputPath}\"");
            foreach (var reference in References()) rsp.AppendLine($"-r:\"{reference}\"");
            foreach (var sourcePath in sourcePaths) rsp.AppendLine($"\"{sourcePath}\"");
            File.WriteAllText(responsePath, rsp.ToString());

            var start = new ProcessStartInfo
            {
                FileName = dotnet,
                Arguments = $"\"{csc}\" \"@{responsePath}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.EnvironmentVariables["DOTNET_CLI_UI_LANGUAGE"] = "en";
            var (exitCode, output) = await Task.Run(() =>
            {
                using (var process = Process.Start(start))
                {
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(120000))
                    {
                        try { process.Kill(); } catch { /* gone */ }
                        return (-1, "the compiler did not finish in 2 minutes");
                    }
                    return (process.ExitCode, stdout.Result + stderr.Result);
                }
            });

            try
            {
                if (exitCode != 0 || !File.Exists(outputPath))
                {
                    var errors = output.Split('\n')
                        .Where(l => l.Contains("error"))
                        .Select(l => System.Text.RegularExpressions.Regex.Replace(l.Replace(dir + Path.DirectorySeparatorChar, ""), System.Text.RegularExpressions.Regex.Escape(name) + @"_\d+_", "").Trim())
                        .Take(20);
                    return (null, string.Join("\n", errors).Trim() is var e && e.Length > 0 ? e : output.Trim());
                }
                return (UnityCompat.LoadBytes(File.ReadAllBytes(outputPath)), null);
            }
            finally
            {
                foreach (var f in sourcePaths.Concat(new[] { outputPath, responsePath }))
                    try { File.Delete(f); } catch { /* best effort */ }
            }
        }

        static List<string> References()
        {
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var assembly in UnityCompat.LoadedAssemblies())
            {
                if (assembly.IsDynamic) continue;
                string location;
                try { location = UnityCompat.PathOf(assembly); }
                catch (NotSupportedException) { continue; }
                if (string.IsNullOrEmpty(location) || !File.Exists(location)) continue;
                var name = assembly.GetName().Name;
                if (!byName.ContainsKey(name)) byName[name] = location;
            }
            // Type-forwarding facades (netstandard, System.Runtime, …) next to mscorlib.
            var facades = Path.Combine(Path.GetDirectoryName(UnityCompat.PathOf(typeof(object).Assembly)) ?? "", "Facades");
            if (Directory.Exists(facades))
                foreach (var file in Directory.GetFiles(facades, "*.dll"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!byName.ContainsKey(name)) byName[name] = file;
                }
            return byName.Values.ToList();
        }
    }
}
