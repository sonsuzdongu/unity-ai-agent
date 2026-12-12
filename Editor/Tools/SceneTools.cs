using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Sonsuzdongu.AIAgent.Tools
{
    public sealed class GetProjectInfoTool : AgentTool
    {
        public override string Name => "get_project_info";
        public override string Description =>
            "Overview of the open Unity project: editor version, render pipeline, build target, open scenes, " +
            "selection, play mode state, installed packages and the top-level Assets folders.";
        public override JObject InputSchema => Schema();
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Unity {Application.unityVersion}, project '{Application.productName}' at {Directory.GetCurrentDirectory()}");
            var pipeline = GraphicsSettings.currentRenderPipeline;
            sb.AppendLine("Render pipeline: " + (pipeline == null ? "Built-in" : $"{pipeline.GetType().Name} ({pipeline.name})"));
            sb.AppendLine($"Build target: {EditorUserBuildSettings.activeBuildTarget}, color space: {PlayerSettings.colorSpace}");
            sb.AppendLine($"Play mode: {(EditorApplication.isPlaying ? (EditorApplication.isPaused ? "playing (paused)" : "playing") : "off")}");

            sb.AppendLine("Open scenes:");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                var path = string.IsNullOrEmpty(s.path) ? "(never saved)" : s.path;
                sb.AppendLine($"  {s.name}: {path}{(s.isDirty ? " [unsaved changes]" : "")}{(s == SceneManager.GetActiveScene() ? " [active]" : "")}");
            }
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) sb.AppendLine($"Prefab being edited: {stage.assetPath}");

            var selection = Selection.gameObjects;
            sb.AppendLine("Selection: " + (selection.Length == 0 ? "nothing" : string.Join(", ", selection.Take(10).Select(ObjectResolver.Describe))));

            try
            {
                var manifest = JObject.Parse(File.ReadAllText("Packages/manifest.json"));
                var packages = (manifest["dependencies"] as JObject)?.Properties()
                    .Where(p => !p.Name.StartsWith("com.unity.modules."))
                    .Select(p => $"{p.Name}@{p.Value}");
                if (packages != null) sb.AppendLine("Packages: " + string.Join(", ", packages));
            }
            catch (Exception) { /* no manifest */ }

            var folders = AssetDatabase.GetSubFolders("Assets");
            sb.AppendLine("Assets folders: " + (folders.Length == 0 ? "none" : string.Join(", ", folders)));
            return Task.FromResult(ToolResult.Ok(sb.ToString()));
        }
    }

    public sealed class GetSceneHierarchyTool : AgentTool
    {
        public override string Name => "get_scene_hierarchy";
        public override string Description =>
            "Lists the GameObjects of the open scenes (or of the prefab being edited) as a tree with ids and component names. " +
            "Pass root to list only part of it. Objects are referred to by path ('Parent/Child') or id ('#1234') in other tools.";
        public override JObject InputSchema => Schema(
            ("root", Str("Optional object (path or #id) whose children to list."), false),
            ("max_depth", Int("How deep to go. Default 6."), false),
            ("include_components", Bool("Show component names. Default true."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        const int MaxLines = 500;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            int maxDepth = input.Value<int?>("max_depth") ?? 6;
            bool components = input.Value<bool?>("include_components") ?? true;
            var sb = new StringBuilder();
            int lines = 0, skipped = 0;

            void Walk(Transform t, int depth)
            {
                if (lines >= MaxLines) { skipped++; return; }
                var go = t.gameObject;
                sb.Append(' ', depth * 2).Append("- ").Append(go.name).Append(" #").Append(ObjectResolver.IdOf(go));
                if (components)
                {
                    var names = go.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name).ToList();
                    if (go.GetComponents<Component>().Any(c => c == null)) names.Add("(missing script)");
                    if (names.Count > 0) sb.Append(" [").Append(string.Join(", ", names)).Append(']');
                }
                if (!go.activeSelf) sb.Append(" (inactive)");
                if (PrefabUtility.IsAnyPrefabInstanceRoot(go)) sb.Append(" (prefab: ").Append(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go)).Append(')');
                sb.AppendLine();
                lines++;
                if (depth >= maxDepth)
                {
                    if (t.childCount > 0) { sb.Append(' ', depth * 2 + 2).AppendLine($"… {t.childCount} children (raise max_depth or pass root)"); lines++; }
                    return;
                }
                foreach (Transform child in t) Walk(child, depth + 1);
            }

            var rootName = input.Value<string>("root");
            if (!string.IsNullOrEmpty(rootName))
            {
                var root = ObjectResolver.Find(rootName, out var error);
                if (root == null) return Task.FromResult(ToolResult.Error(error));
                Walk(root.transform, 0);
            }
            else
            {
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null && stage.prefabContentsRoot != null)
                {
                    sb.AppendLine($"Prefab being edited: {stage.assetPath}");
                    Walk(stage.prefabContentsRoot.transform, 0);
                }
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded) continue;
                    sb.AppendLine($"Scene '{scene.name}' ({(string.IsNullOrEmpty(scene.path) ? "never saved" : scene.path)}){(scene.isDirty ? " [unsaved changes]" : "")}:");
                    foreach (var go in scene.GetRootGameObjects()) Walk(go.transform, 0);
                }
            }
            if (skipped > 0) sb.AppendLine($"… {skipped} more objects not listed; pass root to see a part.");
            return Task.FromResult(ToolResult.Ok(sb.ToString()));
        }
    }

    public sealed class InspectObjectTool : AgentTool
    {
        public override string Name => "inspect_object";
        public override string Description =>
            "Shows one GameObject in detail: transform (local and world), active state, tag, layer, prefab link, renderer bounds, " +
            "and every component with its serialized fields (the names set_properties accepts).";
        public override JObject InputSchema => Schema(
            ("target", Str("Object path or #id."), true),
            ("component", Str("Only show this component type."), false),
            ("max_fields", Int("Fields per component. Default 40."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var go = ObjectResolver.Find(input.Value<string>("target"), out var error);
            if (go == null) return Task.FromResult(ToolResult.Error(error));
            int maxFields = input.Value<int?>("max_fields") ?? 40;
            var only = input.Value<string>("component");

            var sb = new StringBuilder();
            var t = go.transform;
            sb.AppendLine($"{ObjectResolver.Describe(go)} — scene '{go.scene.name}'");
            sb.AppendLine($"active: {go.activeSelf} (in hierarchy: {go.activeInHierarchy}), tag: {go.tag}, layer: {LayerMask.LayerToName(go.layer)}, static: {go.isStatic}");
            sb.AppendLine($"local position {ValueParser.Format(t.localPosition)}, rotation {ValueParser.Format(t.localEulerAngles)}, scale {ValueParser.Format(t.localScale)}");
            sb.AppendLine($"world position {ValueParser.Format(t.position)}, rotation {ValueParser.Format(t.eulerAngles)}, lossy scale {ValueParser.Format(t.lossyScale)}");
            var renderers = go.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                var bounds = renderers[0].bounds;
                foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                sb.AppendLine($"render bounds (with children): center {ValueParser.Format(bounds.center)}, size {ValueParser.Format(bounds.size)}");
            }
            if (PrefabUtility.IsPartOfPrefabInstance(go))
                sb.AppendLine("prefab instance of " + PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go));
            if (t.childCount > 0)
                sb.AppendLine($"children ({t.childCount}): " + string.Join(", ", t.Cast<Transform>().Take(20).Select(c => c.name)) + (t.childCount > 20 ? ", …" : ""));

            var components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                var c = components[i];
                if (c == null) { sb.AppendLine($"[{i}] (missing script)"); continue; }
                if (!string.IsNullOrEmpty(only) && !TypeResolver.IsOrDerivesFrom(c.GetType(), only)) continue;
                sb.AppendLine($"[{i}] {c.GetType().FullName}" + (c is Behaviour b && !b.enabled ? " (disabled)" : ""));
                if (c is Transform) continue;
                var so = new SerializedObject(c);
                var it = so.GetIterator();
                int shown = 0;
                bool enter = true;
                while (it.NextVisible(enter))
                {
                    enter = false;
                    if (it.name == "m_Script" || it.name == "m_ObjectHideFlags") continue;
                    if (shown++ >= maxFields) { sb.AppendLine("    …"); break; }
                    sb.AppendLine($"    {it.propertyPath} ({it.displayName}) = {PropertyWriter.Format(it)}");
                }
            }
            return Task.FromResult(ToolResult.Ok(sb.ToString()));
        }
    }

    public sealed class SelectObjectsTool : AgentTool
    {
        public override string Name => "select_objects";
        public override string Description => "Selects objects in the Hierarchy (and optionally frames them in the Scene view) so the user sees what you mean.";
        public override JObject InputSchema => Schema(
            ("targets", Arr(Str("Object path or #id."), "Objects to select."), true),
            ("frame", Bool("Frame them in the Scene view. Default true."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var errors = new List<string>();
            var objects = ObjectResolver.FindMany(input["targets"], errors);
            Selection.objects = objects.Cast<UnityEngine.Object>().ToArray();
            if (objects.Count > 0)
            {
                EditorGUIUtility.PingObject(objects[0]);
                if ((input.Value<bool?>("frame") ?? true) && SceneView.lastActiveSceneView != null)
                    SceneView.lastActiveSceneView.FrameSelected();
            }
            var text = $"Selected {objects.Count}: " + string.Join(", ", objects.Select(ObjectResolver.Describe));
            if (errors.Count > 0) text += "\nNot found: " + string.Join("; ", errors);
            return Task.FromResult(new ToolResult { Text = text, IsError = objects.Count == 0 && errors.Count > 0 });
        }
    }

    public sealed class ManageSceneTool : AgentTool
    {
        public override string Name => "manage_scene";
        public override string Description =>
            "Scene files: 'save' saves the open scenes, 'save_as' saves the active scene to path, 'open' opens the scene at path, " +
            "'new' makes a new scene (saved to path if given), 'list' lists the project's scenes. Leave saving to the user unless they ask.";
        public override JObject InputSchema => Schema(
            ("action", OneOf("What to do.", "save", "save_as", "open", "new", "list"), true),
            ("path", Str("Scene asset path like 'Assets/Scenes/Level1.unity'."), false),
            ("additive", Bool("open: add the scene instead of replacing the open ones."), false),
            ("discard_unsaved", Bool("open/new: throw away unsaved changes in the open scenes."), false));
        public override bool IsRisky(JObject input) => input.Value<bool?>("discard_unsaved") == true;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var action = input.Value<string>("action");
            var path = input.Value<string>("path");
            bool discard = input.Value<bool?>("discard_unsaved") ?? false;

            string DirtyScenes()
            {
                var dirty = new List<string>();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    if (SceneManager.GetSceneAt(i).isDirty) dirty.Add(SceneManager.GetSceneAt(i).name);
                return dirty.Count == 0 ? null : string.Join(", ", dirty);
            }

            switch (action)
            {
                case "save":
                {
                    var saved = new List<string>();
                    var problems = new List<string>();
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                    {
                        var s = SceneManager.GetSceneAt(i);
                        if (!s.isLoaded) continue;
                        if (string.IsNullOrEmpty(s.path)) { problems.Add($"'{s.name}' was never saved: use save_as with a path"); continue; }
                        if (EditorSceneManager.SaveScene(s)) saved.Add(s.path);
                        else problems.Add("could not save " + s.path);
                    }
                    var text = "Saved: " + (saved.Count == 0 ? "nothing" : string.Join(", ", saved));
                    if (problems.Count > 0) text += "\n" + string.Join("\n", problems);
                    return Task.FromResult(new ToolResult { Text = text, IsError = saved.Count == 0 && problems.Count > 0 });
                }
                case "save_as":
                {
                    if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/") || !path.EndsWith(".unity"))
                        return Task.FromResult(ToolResult.Error("path must look like 'Assets/Scenes/Name.unity'"));
                    if (!Sandbox.SandboxPolicy.CheckWritablePath(path, out _, out var pathError)) return Task.FromResult(ToolResult.Error(pathError));
                    AssetHelpers.EnsureFolder(Path.GetDirectoryName(path));
                    var ok = EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), path);
                    return Task.FromResult(ok ? ToolResult.Ok("Saved the active scene as " + path) : ToolResult.Error("could not save " + path));
                }
                case "open":
                {
                    if (string.IsNullOrEmpty(path) || AssetDatabase.LoadAssetAtPath<SceneAsset>(path) == null)
                        return Task.FromResult(ToolResult.Error($"no scene at '{path}'; use action 'list'"));
                    bool additive = input.Value<bool?>("additive") ?? false;
                    var dirty = DirtyScenes();
                    if (!additive && dirty != null && !discard)
                        return Task.FromResult(ToolResult.Error($"unsaved changes in {dirty}. Ask the user whether to save first (action 'save') or pass discard_unsaved."));
                    if (EditorApplication.isPlaying) return Task.FromResult(ToolResult.Error("exit play mode first"));
                    var scene = EditorSceneManager.OpenScene(path, additive ? OpenSceneMode.Additive : OpenSceneMode.Single);
                    return Task.FromResult(ToolResult.Ok($"Opened {scene.path}" + (additive ? " (additive)" : "")));
                }
                case "new":
                {
                    var dirty = DirtyScenes();
                    if (dirty != null && !discard)
                        return Task.FromResult(ToolResult.Error($"unsaved changes in {dirty}. Ask the user whether to save first (action 'save') or pass discard_unsaved."));
                    if (EditorApplication.isPlaying) return Task.FromResult(ToolResult.Error("exit play mode first"));
                    if (!string.IsNullOrEmpty(path) && (!path.EndsWith(".unity") || !Sandbox.SandboxPolicy.CheckWritablePath(path, out _, out _)))
                        return Task.FromResult(ToolResult.Error("path must look like 'Assets/Scenes/Name.unity' inside the project"));
                    var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                    if (!string.IsNullOrEmpty(path))
                    {
                        AssetHelpers.EnsureFolder(Path.GetDirectoryName(path));
                        EditorSceneManager.SaveScene(scene, path);
                    }
                    return Task.FromResult(ToolResult.Ok("New scene" + (string.IsNullOrEmpty(path) ? " (not saved yet)" : " saved as " + path) + " with a camera and a light."));
                }
                case "list":
                {
                    var sb = new StringBuilder("Scenes in Build Profiles/Settings:\n");
                    foreach (var s in EditorBuildSettings.scenes) sb.AppendLine($"  {s.path}{(s.enabled ? "" : " (disabled)")}");
                    sb.AppendLine("Scene assets:");
                    foreach (var guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }).Take(60))
                        sb.AppendLine("  " + AssetDatabase.GUIDToAssetPath(guid));
                    return Task.FromResult(ToolResult.Ok(sb.ToString()));
                }
            }
            return Task.FromResult(ToolResult.Error("unknown action " + action));
        }
    }

    public sealed class PlayModeTool : AgentTool
    {
        public override string Name => "play_mode";
        public override string Description =>
            "Enters, exits, pauses or resumes Play mode, or reports its state. Entering and exiting finish before the result comes back. " +
            "Changes made while playing are lost when Play mode ends. Use read_console and capture_view(view: 'game') to see what happens.";
        public override JObject InputSchema => Schema(
            ("action", OneOf("What to do.", "enter", "exit", "pause", "resume", "status"), true));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            switch (input.Value<string>("action"))
            {
                case "status":
                    return Task.FromResult(ToolResult.Ok(EditorApplication.isPlaying
                        ? (EditorApplication.isPaused ? "Playing, paused." : "Playing.")
                        : "Not playing."));
                case "enter":
                    if (EditorApplication.isPlaying) return Task.FromResult(ToolResult.Ok("Already playing."));
                    if (!context.Defer(DeferKind.EnterPlayMode))
                        return Task.FromResult(ToolResult.Error("Scripts are compiling for another call this turn; enter play mode in your next turn."));
                    return Task.FromResult(new ToolResult { Text = "Entering play mode.", Deferred = true });
                case "exit":
                    if (!EditorApplication.isPlaying) return Task.FromResult(ToolResult.Ok("Not playing."));
                    if (!context.Defer(DeferKind.ExitPlayMode))
                        return Task.FromResult(ToolResult.Error("Another wait is pending this turn; exit play mode in your next turn."));
                    return Task.FromResult(new ToolResult { Text = "Exiting play mode.", Deferred = true });
                case "pause":
                    EditorApplication.isPaused = true;
                    return Task.FromResult(ToolResult.Ok("Paused."));
                case "resume":
                    EditorApplication.isPaused = false;
                    return Task.FromResult(ToolResult.Ok("Resumed."));
            }
            return Task.FromResult(ToolResult.Error("unknown action"));
        }
    }
}
