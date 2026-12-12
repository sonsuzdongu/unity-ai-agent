using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>The player-facing text of the project, for localization: UI and 3D text components, UXML, strings in code.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class FindUiTextsTool : AgentTool
    {
        public override string Name => "find_ui_texts";
        public override string Description =>
            "Lists the player-facing text in the project for localization: Text, TextMeshPro and TextMesh components in the open scenes " +
            "(and prefabs), UI Toolkit labels in UXML files, and string literals that code puts on screen (.text = \"…\", SetText(\"…\")). " +
            "Marks which components are already localized (LocalizeStringEvent). Read-only. Use it with the localization skill.";
        public override JObject InputSchema => Schema(
            ("prefabs", Bool("Also look inside prefabs. Default true."), false),
            ("code", Bool("Also list string literals shown from code. Default true."), false),
            ("folder", Str("Limit prefabs, UXML and code to this folder. Default Assets."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        static readonly string[] TextTypes = { "TMPro.TMP_Text, Unity.TextMeshPro", "UnityEngine.UI.Text, UnityEngine.UI", "UnityEngine.TextMesh, UnityEngine.TextRenderingModule" };
        const string LocalizeType = "UnityEngine.Localization.Components.LocalizeStringEvent, Unity.Localization";

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var folder = (input.Value<string>("folder") ?? "Assets").TrimEnd('/');
            var types = TextTypes.Select(n => Type.GetType(n)).Where(t => t != null).ToList();
            var localizeType = Type.GetType(LocalizeType);
            var rows = new List<(string where, string kind, string text, bool localized)>();

            void Scan(GameObject root, string where)
            {
                foreach (var type in types)
                    foreach (var component in root.GetComponentsInChildren(type, true))
                    {
                        var text = type.GetProperty("text", BindingFlags.Public | BindingFlags.Instance)?.GetValue(component) as string;
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        bool localized = localizeType != null && component.GetComponent(localizeType) != null;
                        rows.Add(($"{where}: {Path(component.transform)}", type.Name, text, localized));
                    }
            }

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects()) Scan(root, string.IsNullOrEmpty(scene.name) ? "Untitled scene" : scene.name);
            }
            if (input.Value<bool?>("prefabs") ?? true)
                foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { folder }).Take(800))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (prefab != null) Scan(prefab, path);
                }

            var uxml = new List<(string where, string text)>();
            foreach (var file in Directory.GetFiles(folder, "*.uxml", SearchOption.AllDirectories))
            {
                var content = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(content, "<(?:ui:|engine:)?(?:Label|Button|Toggle|Foldout|TextField)[^>]*\\btext=\"([^\"]+)\""))
                    uxml.Add((file.Replace('\\', '/'), m.Groups[1].Value));
            }

            var code = new List<(string where, string text)>();
            if (input.Value<bool?>("code") ?? true)
                foreach (var file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
                {
                    var p = file.Replace('\\', '/');
                    if (p.Contains("/Editor/") || p.StartsWith("Assets/AIAgent/")) continue;
                    var lines = File.ReadAllLines(p);
                    for (int i = 0; i < lines.Length; i++)
                        foreach (Match m in Regex.Matches(lines[i], "(?:\\.text\\s*=\\s*|SetText\\(\\s*)(\\$?\"(?:[^\"\\\\]|\\\\.)*[A-Za-zÀ-ž](?:[^\"\\\\]|\\\\.)*\")"))
                            code.Add(($"{p}:{i + 1}", m.Groups[1].Value));
                }

            var sb = new StringBuilder();
            int done = rows.Count(r => r.localized);
            sb.AppendLine($"Text components: {rows.Count} ({done} localized, {rows.Count - done} not). UXML texts: {uxml.Count}. Strings set from code: {code.Count}.");
            if (localizeType == null) sb.AppendLine("The Localization package (com.unity.localization) is not installed.");
            foreach (var group in rows.Where(r => !r.localized).GroupBy(r => r.text).OrderByDescending(g => g.Count()).Take(80))
                sb.AppendLine($"- \"{Short(group.Key.Replace("\n", "\\n"), 70)}\" — {group.First().kind} at {group.First().where}{(group.Count() > 1 ? $" (+{group.Count() - 1} more)" : "")}");
            if (uxml.Count > 0)
            {
                sb.AppendLine("UXML:");
                foreach (var u in uxml.Take(40)) sb.AppendLine($"- \"{Short(u.text, 70)}\" — {u.where}");
            }
            if (code.Count > 0)
            {
                sb.AppendLine("From code (move these into the string table and look them up by key):");
                foreach (var c in code.Take(40)) sb.AppendLine($"- {Short(c.text, 70)} — {c.where}");
            }
            return Task.FromResult(ToolResult.Ok(sb.ToString().TrimEnd()));
        }

        static string Path(Transform t)
        {
            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }
    }
}
