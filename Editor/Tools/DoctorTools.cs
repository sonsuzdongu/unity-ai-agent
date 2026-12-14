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
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>
    /// Checks the project the way a tech lead does before a milestone: broken references, import settings that waste
    /// memory on the target platform, build settings, heavy scenes and assets nothing uses. Safe fixes on request.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class ProjectDoctorTool : AgentTool
    {
        static readonly string[] AllChecks = { "scenes", "scene_quality", "prefabs", "textures", "audio", "models", "build", "lights", "unused" };
        static readonly string[] AllFixes = { "texture_mobile", "texture_readwrite", "audio_load", "model_readwrite" };

        public override string Name => "project_doctor";
        public override string Description =>
            "Checks the project's health and reports problems by severity with examples: missing scripts and broken references in the " +
            "open scenes and in prefabs, textures/audio/models whose import settings waste memory or size on the target platform, build " +
            "settings (scenes, ids), realtime shadow-casting lights, assets no build scene uses, and the scene checks of check_scene " +
            "(scene_quality: z-fighting, floating, overlaps… as switched on in the project settings). Read-only unless 'fix' names safe " +
            "fixes to apply (the user is asked first): texture_mobile (Android/iOS overrides: ASTC, max 2048), texture_readwrite (turn " +
            "off Read/Write), audio_load (long clips stream or stay compressed), model_readwrite (turn off Read/Write). Run it before a " +
            "milestone review or a build, and after importing a big kit.";
        public override JObject InputSchema => Schema(
            ("checks", Arr(new JObject { ["type"] = "string", ["enum"] = new JArray(AllChecks) }, "Which checks; default all."), false),
            ("platform", OneOf("Target to judge import settings for. Default: the active build target.", "android", "ios", "standalone", "webgl"), false),
            ("fix", Arr(new JObject { ["type"] = "string", ["enum"] = new JArray(AllFixes) }, "Safe fixes to apply after the check."), false),
            ("folder", Str("Only look under this folder (e.g. 'Assets/Art'). Default: Assets."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;
        public override bool IsRisky(JObject input) => (input["fix"] as JArray)?.Count > 0;
        public override string ApproveLabelFor(JObject input) => IsRisky(input) ? "Apply fixes" : "Allow";
        public override string Summarize(JObject input)
        {
            var fixes = (input["fix"] as JArray)?.Select(t => t.ToString()).ToList();
            return fixes?.Count > 0 ? "fix: " + string.Join(", ", fixes) : "check" + (input["checks"] is JArray c ? ": " + string.Join(", ", c) : " all");
        }

        sealed class Finding
        {
            public string Severity; // error, warning, info
            public string Title;
            public string Fix;
            public readonly List<string> Examples = new List<string>();
            public int Count;
        }

        readonly Dictionary<string, Finding> findings = new Dictionary<string, Finding>();

        void Add(string key, string severity, string title, string example, string fix = null)
        {
            if (!findings.TryGetValue(key, out var f)) findings[key] = f = new Finding { Severity = severity, Title = title, Fix = fix };
            f.Count++;
            if (f.Examples.Count < 6 && example != null) f.Examples.Add(example);
        }

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            findings.Clear();
            var checks = (input["checks"] as JArray)?.Select(t => t.ToString()).ToList() ?? AllChecks.ToList();
            var fixes = (input["fix"] as JArray)?.Select(t => t.ToString()).Where(AllFixes.Contains).ToList() ?? new List<string>();
            var folder = (input.Value<string>("folder") ?? "Assets").Trim().TrimEnd('/');
            if (!folder.StartsWith("Assets")) return Task.FromResult(ToolResult.Error("folder must be inside Assets."));
            var platform = input.Value<string>("platform") ?? Platform(EditorUserBuildSettings.activeBuildTarget);
            bool mobile = platform == "android" || platform == "ios";

            var report = new StringBuilder();
            var applied = new List<string>();
            try
            {
                if (checks.Contains("scenes")) CheckScenes();
                if (checks.Contains("scene_quality")) CheckSceneQuality(input["checks"] != null);
                if (checks.Contains("prefabs")) CheckPrefabs(folder, context);
                if (checks.Contains("textures")) CheckTextures(folder, mobile, fixes, applied);
                if (checks.Contains("audio")) CheckAudio(folder, fixes, applied);
                if (checks.Contains("models")) CheckModels(folder, mobile, fixes, applied);
                if (checks.Contains("build")) CheckBuild();
                if (checks.Contains("lights")) CheckLights(mobile);
                if (checks.Contains("unused")) CheckUnused(folder);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            report.AppendLine($"Project doctor ({platform}{(mobile ? ", mobile rules" : "")}, {folder}):");
            foreach (var severity in new[] { "error", "warning", "info" })
            {
                var list = findings.Values.Where(f => f.Severity == severity).OrderByDescending(f => f.Count).ToList();
                if (list.Count == 0) continue;
                report.AppendLine();
                report.AppendLine(severity == "error" ? "✗ Problems" : severity == "warning" ? "⚠ Worth fixing" : "ℹ Notes");
                foreach (var f in list)
                {
                    report.AppendLine($"- {f.Title} ({f.Count}){(f.Fix != null ? $" [fix: {f.Fix}]" : "")}");
                    foreach (var e in f.Examples) report.AppendLine("    " + e);
                    if (f.Count > f.Examples.Count) report.AppendLine($"    … and {f.Count - f.Examples.Count} more");
                }
            }
            if (findings.Count == 0) report.AppendLine("Nothing found. 👍");
            if (applied.Count > 0) report.AppendLine().AppendLine("Applied: " + string.Join("; ", applied) + ".");
            else if (findings.Any(f => f.Value.Fix != null && !f.Key.StartsWith("scene:")))
                report.AppendLine().AppendLine("Fixable ones can be applied with fix: [...] (the user is asked first). Import setting changes reimport the assets; they are not undoable with Undo.");
            if (findings.Keys.Any(k => k.StartsWith("scene:")))
                report.AppendLine("Scene findings: details and fixes with check_scene (fix: [...], ignore: [...]); for objects the user made, follow the scene-existing setting.");
            report.AppendLine("Editor checks only: measure on the device for real memory and frame time (measure_performance in Play mode for a first look).");
            return Task.FromResult(ToolResult.Ok(report.ToString().TrimEnd()));
        }

        /// <summary>The scene checks as findings; skipped when the project switched checks of the user's objects off, unless asked for.</summary>
        void CheckSceneQuality(bool asked)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!asked && ProjectDocs.LoadInstructions().Get("scene-existing") == "off") return;
            var checks = SceneQuality.EnabledChecks();
            if (checks.Count == 0) return;
            foreach (var issue in SceneQuality.Run(checks))
            {
                var label = ProjectDocs.Setting("scene-" + issue.Check)?.Label ?? issue.Check;
                Add($"scene:{issue.Check}:{issue.Severity}", issue.Severity, "Scene: " + label, issue.Text, issue.Fixable ? "check_scene " + issue.Check : null);
            }
        }

        static string Platform(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.Android: return "android";
                case BuildTarget.iOS: return "ios";
                case BuildTarget.WebGL: return "webgl";
                default: return "standalone";
            }
        }

        static string PathOf(Transform t)
        {
            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }

        void CheckObject(GameObject root, string where)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                var go = t.gameObject;
                if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go) > 0)
                    Add("missing-script", "error", "Missing scripts (a component's script was deleted or renamed)", $"{where}: {PathOf(t)}");
                foreach (var component in go.GetComponents<Component>())
                {
                    if (component == null) continue;
                    var so = new SerializedObject(component);
                    var property = so.GetIterator();
                    while (property.NextVisible(true))
                    {
                        if (UnityCompat.IsMissingReference(property))
                            Add("missing-ref", "error", "Broken references (the field points to something that no longer exists)",
                                $"{where}: {PathOf(t)} › {component.GetType().Name}.{property.displayName}");
                    }
                }
            }
        }

        void CheckScenes()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects()) CheckObject(root, string.IsNullOrEmpty(scene.name) ? "Untitled scene" : scene.name);
            }
        }

        void CheckPrefabs(string folder, ToolContext context)
        {
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { folder });
            int n = 0;
            foreach (var guid in guids.Take(800))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.StartsWith("Packages/")) continue;
                if (++n % 40 == 0) EditorUtility.DisplayProgressBar("Project doctor", "Prefabs: " + path, n / (float)Math.Min(guids.Length, 800));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab != null) CheckObject(prefab, path);
            }
            if (guids.Length > 800) Add("prefabs-capped", "info", "Only the first 800 prefabs were checked", $"{guids.Length} prefabs in {folder}");
        }

        void CheckTextures(string folder, bool mobile, List<string> fixes, List<string> applied)
        {
            var fixMobile = fixes.Contains("texture_mobile");
            var fixReadable = fixes.Contains("texture_readwrite");
            int changedMobile = 0, changedReadable = 0;
            var guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
            AssetDatabase.StartAssetEditing();
            try
            {
                int n = 0;
                foreach (var guid in guids)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) continue;
                    if (++n % 50 == 0) EditorUtility.DisplayProgressBar("Project doctor", "Textures: " + path, n / (float)guids.Length);
                    importer.GetSourceTextureWidthAndHeight(out var width, out var height);
                    bool changed = false;
                    if (importer.isReadable)
                    {
                        Add("tex-readable", "warning", "Textures with Read/Write on (kept twice in memory; only needed if a script reads pixels)", path, "texture_readwrite");
                        if (fixReadable) { importer.isReadable = false; changed = true; changedReadable++; }
                    }
                    bool pot = IsPowerOfTwo(width) && IsPowerOfTwo(height);
                    if (!pot && importer.mipmapEnabled && importer.npotScale == TextureImporterNPOTScale.None && importer.textureType != TextureImporterType.Sprite)
                        Add("tex-npot", "warning", "Non-power-of-two textures with mipmaps (often left uncompressed on mobile: RGBA32)", $"{path} ({width}×{height})");
                    if (importer.textureType == TextureImporterType.Sprite && importer.mipmapEnabled)
                        Add("tex-sprite-mips", "info", "Sprites with mipmaps (usually not needed for UI)", path);
                    if (mobile)
                    {
                        var android = importer.GetPlatformTextureSettings("Android");
                        var ios = importer.GetPlatformTextureSettings("iPhone");
                        bool heavy = Math.Max(width, height) > 2048 && importer.maxTextureSize > 2048 && !(android.overridden && android.maxTextureSize <= 2048);
                        bool uncompressed = importer.textureCompression == TextureImporterCompression.Uncompressed && !android.overridden;
                        if (heavy) Add("tex-big", "warning", "Textures above 2048 px on mobile", $"{path} ({width}×{height})", "texture_mobile");
                        if (uncompressed) Add("tex-uncompressed", "warning", "Uncompressed textures on mobile", path, "texture_mobile");
                        if (fixMobile && (heavy || uncompressed || !android.overridden || !ios.overridden))
                        {
                            foreach (var settings in new[] { android, ios })
                            {
                                settings.overridden = true;
                                settings.maxTextureSize = Math.Min(importer.maxTextureSize, 2048);
                                settings.format = importer.textureType == TextureImporterType.NormalMap ? TextureImporterFormat.ASTC_4x4 : TextureImporterFormat.ASTC_6x6;
                                settings.textureCompression = TextureImporterCompression.Compressed;
                                importer.SetPlatformTextureSettings(settings);
                            }
                            changed = true;
                            changedMobile++;
                        }
                    }
                    else if (Math.Max(width, height) > 4096)
                        Add("tex-huge", "info", "Textures above 4096 px", $"{path} ({width}×{height})");
                    if (changed) importer.SaveAndReimport();
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            if (changedMobile > 0) applied.Add($"{changedMobile} textures got Android/iOS overrides (ASTC, max 2048)");
            if (changedReadable > 0) applied.Add($"Read/Write off on {changedReadable} textures");
        }

        static bool IsPowerOfTwo(int x) => x > 0 && (x & (x - 1)) == 0;

        void CheckAudio(string folder, List<string> fixes, List<string> applied)
        {
            var fix = fixes.Contains("audio_load");
            int changed = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { folder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(path) is AudioImporter importer)) continue;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip == null) continue;
                var settings = importer.defaultSampleSettings;
                if (clip.length > 15 && settings.loadType != AudioClipLoadType.Streaming)
                {
                    Add("audio-long", "warning", "Long clips (music, ambience) not streamed: they sit whole in memory", $"{path} ({clip.length:0} s, {settings.loadType})", "audio_load");
                    if (fix) { settings.loadType = AudioClipLoadType.Streaming; changed++; }
                }
                else if (clip.length > 4 && settings.loadType == AudioClipLoadType.DecompressOnLoad)
                {
                    Add("audio-decompress", "warning", "Medium clips decompressed on load (memory ×10)", $"{path} ({clip.length:0.0} s)", "audio_load");
                    if (fix) { settings.loadType = AudioClipLoadType.CompressedInMemory; changed++; }
                }
                if (settings.compressionFormat == AudioCompressionFormat.PCM && clip.length > 2)
                    Add("audio-pcm", "info", "PCM (uncompressed) clips longer than 2 s", path);
                if (fix && settings.loadType != importer.defaultSampleSettings.loadType) { importer.defaultSampleSettings = settings; importer.SaveAndReimport(); }
            }
            if (changed > 0) applied.Add($"load type changed on {changed} audio clips");
        }

        void CheckModels(string folder, bool mobile, List<string> fixes, List<string> applied)
        {
            var fix = fixes.Contains("model_readwrite");
            int changed = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { folder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) continue;
                if (importer.isReadable)
                {
                    Add("model-readable", "warning", "Models with Read/Write on (mesh kept twice; only needed for runtime mesh access or some colliders)", path, "model_readwrite");
                    if (fix) { importer.isReadable = false; importer.SaveAndReimport(); changed++; }
                }
                var tris = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Sum(m => (long)m.triangles.Length / 3);
                var limit = mobile ? 30_000 : 150_000;
                if (tris > limit)
                {
                    var hasLods = AssetDatabase.LoadAssetAtPath<GameObject>(path)?.GetComponentInChildren<LODGroup>(true) != null;
                    if (!hasLods) Add("model-heavy", "warning", $"Heavy models without LODs (over {limit:N0} triangles)", $"{path} ({tris:N0} tris)");
                }
            }
            if (changed > 0) applied.Add($"Read/Write off on {changed} models");
        }

        void CheckBuild()
        {
            var scenes = EditorBuildSettings.scenes;
            if (!scenes.Any(s => s.enabled)) Add("build-none", "error", "No scene in Build Settings", "File › Build Profiles: add the first scene");
            foreach (var s in scenes.Where(s => s.enabled && !File.Exists(s.path)))
                Add("build-missing", "error", "Build Settings lists a scene that no longer exists", s.path);
            if (PlayerSettings.companyName == "DefaultCompany") Add("build-company", "warning", "Company name is still DefaultCompany", "Project Settings › Player");
            var id = PlayerSettings.GetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup));
            if (string.IsNullOrEmpty(id) || id.Contains("DefaultCompany") || id.StartsWith("com.Company"))
                Add("build-id", "warning", "Bundle id is still the default", id ?? "(empty)");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) Add("scene-unsaved", "info", "Open scenes with unsaved changes", string.IsNullOrEmpty(scene.path) ? "Untitled (never saved)" : scene.path);
            }
        }

        void CheckLights(bool mobile)
        {
            var lights = UnityCompat.FindAll<Light>();
            var shadowed = lights.Where(l => l.lightmapBakeType != LightmapBakeType.Baked && l.shadows != LightShadows.None).ToList();
            var limit = mobile ? 1 : 4;
            if (shadowed.Count > limit)
                foreach (var l in shadowed) Add("lights-shadows", "warning", $"Realtime shadow-casting lights (more than {limit} is costly{(mobile ? " on phones" : "")})", PathOf(l.transform) + $" ({l.type})");
            var realtime = lights.Count(l => l.lightmapBakeType == LightmapBakeType.Realtime && l.type != LightType.Directional);
            if (mobile && realtime > 8) Add("lights-many", "info", "Many realtime point/spot lights for a phone", $"{realtime} lights");
        }

        void CheckUnused(string folder)
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled && File.Exists(s.path)).Select(s => s.path).ToArray();
            if (scenes.Length == 0) return;
            var used = new HashSet<string>(AssetDatabase.GetDependencies(scenes, true));
            // Resources and StreamingAssets ship whatever their content is; editor-only folders never ship.
            bool Ships(string p) => p.Contains("/Resources/") || p.Contains("/StreamingAssets/");
            bool Skip(string p) => p.Contains("/Editor/") || p.StartsWith("Assets/AIAgent/Docs") || p.EndsWith(".cs") || p.EndsWith(".asmdef") ||
                                   p.EndsWith(".md") || p.EndsWith(".txt") || p.StartsWith("Assets/Settings") || p.Contains("/Plugins/");
            var unused = new List<(string path, long size)>();
            foreach (var path in AssetDatabase.GetAllAssetPaths())
            {
                if (!path.StartsWith(folder + "/") || AssetDatabase.IsValidFolder(path) || used.Contains(path) || Ships(path) || Skip(path)) continue;
                long size = 0;
                try { size = new FileInfo(path).Length; } catch (IOException) { }
                unused.Add((path, size));
            }
            if (unused.Count == 0) return;
            var total = unused.Sum(u => u.size);
            foreach (var (path, size) in unused.OrderByDescending(u => u.size))
                Add("unused", "info", $"Assets no build scene uses ({total / 1048576.0:0.#} MB on disk; they are not in the build unless loaded by name) — check before deleting", $"{path} ({size / 1024.0:0} KB)");
        }
    }
}
