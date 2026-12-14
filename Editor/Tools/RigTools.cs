using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Fal;
using Sonsuzdongu.AIAgent.Sandbox;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    static class HumanoidModels
    {
        /// <summary>Imports a model as a Unity Humanoid with its own avatar; returns the avatar or an error.</summary>
        public static Avatar MakeHumanoid(string path, out string error)
        {
            error = null;
            if (!(AssetImporter.GetAtPath(path) is ModelImporter importer))
            {
                error = $"{path} is not an FBX/OBJ model Unity imports itself (a .glb has no Humanoid avatar in Unity; rig_character makes an FBX).";
                return null;
            }
            if (importer.animationType != ModelImporterAnimationType.Human || importer.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel)
            {
                importer.animationType = ModelImporterAnimationType.Human;
                importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                importer.SaveAndReimport();
            }
            var avatar = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isValid || !avatar.isHuman)
            {
                error = $"Unity could not map {path} to a Humanoid avatar (see the Console). The skeleton needs hips, spine, head, arms and legs; " +
                        "open the model's Rig tab › Configure to map bones by hand.";
                return null;
            }
            return avatar;
        }

        /// <summary>Height of a model asset's renderers in its bind pose.</summary>
        public static float? Height(GameObject asset)
        {
            if (asset == null) return null;
            var temp = (GameObject)Object.Instantiate(asset);
            temp.hideFlags = HideFlags.HideAndDontSave;
            try { return GeneratedAssets.RendererBounds(temp)?.size.y; }
            finally { Object.DestroyImmediate(temp); }
        }

        /// <summary>Scales the import so the model is about the given height; returns the new height.</summary>
        public static float? FitImportHeight(string path, float height)
        {
            var current = Height(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            if (current == null || current < 0.01f || !(AssetImporter.GetAtPath(path) is ModelImporter importer)) return current;
            if (Mathf.Abs(current.Value / height - 1f) < 0.03f) return current;
            importer.globalScale *= height / current.Value;
            importer.SaveAndReimport();
            return Height(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        }
    }

    public sealed class RigCharacterTool : AgentTool
    {
        const string Endpoint = "fal-ai/meshy/rigging";
        const double Price = 0.20;

        public override string Name => "rig_character";
        public override string Description =>
            "Gives a generated humanoid model a skeleton with Tripo Studio (≈ 20 plan credits, + ≈ 10 per motion preset) or fal.ai Meshy " +
            "Rigging ($0.20, + $0.12 per animation), as the user chose for rigging in Preferences (the user is always asked), and imports it as a " +
            "Unity Humanoid FBX with its avatar, so any humanoid animation plays on it. The model must be one standing person (T-pose, or " +
            "A-pose, limbs apart, facing forward), e.g. from generate_3d_model made from a full-body front view with the face toward the " +
            "camera (models made from side or three-quarter pictures rig badly). Then use swap_character_model to put it on the player " +
            "or an NPC. Uses the Mixamo skeleton, which Unity maps by itself.";
        public override JObject InputSchema => Schema(
            ("model", Str("The model to rig: a .glb asset path (e.g. from generate_3d_model), or a scene object made from one (Tripo Studio also takes .fbx/.obj)."), true),
            ("height", Num("Character height in meters. Default: the model's own height, or the character it will replace."), false),
            ("fingers", Bool("Rig the fingers too (only for close-ups; some models then fail). Default false."), false),
            ("animations", Arr(new JObject { ["type"] = "string" }, "Optional, up to 10 animation presets to make in the same request (+$0.12 each): names or ids from list_animations, or words like 'idle', 'walk', 'wave'. Looping ones play in place."), false),
            ("name", Str("Asset name. Default: the model's name + ' Rigged'."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;
        static int Clips(JObject input) => Math.Min(10, (input["animations"] as JArray)?.Count ?? 0);
        static double Cost(JObject input) => Clips(input) > 0 ? MeshyAnimations.Price(Clips(input)) : Price;
        static bool OnTripo => ServiceRoutes.Uses(ServiceRoutes.Job.Rigging, ServiceRoutes.TripoStudio);
        static int Credits(JObject input) => 20 + 10 * Clips(input);
        static string CostText(JObject input) => OnTripo ? $"≈ {Credits(input)} Tripo Studio credits" : $"≈ ${Cost(input):0.00}";
        public override string ApproveLabelFor(JObject input) => (OnTripo ? "On Tripo Studio: " : "") +
            (Clips(input) > 0 ? $"Rig + {Clips(input)} animations ({CostText(input)})" : $"Rig ({CostText(input)})");
        public override string Summarize(JObject input) => $"{Path.GetFileNameWithoutExtension(input.Value<string>("model") ?? "")}" +
            (Clips(input) > 0 ? " + " + string.Join(", ", (input["animations"] as JArray).Select(t => t.ToString()).Take(10)) : "") + $" · {CostText(input)}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var route = ServiceRoutes.Resolve(ServiceRoutes.Job.Rigging);
            if (route == null) return ToolResult.Error(ServiceRoutes.Missing(ServiceRoutes.Job.Rigging));
            var key = AgentSettings.GetApiKey(AgentSettings.FalProvider);

            var source = ResolveModel(input.Value<string>("model"), out var error);
            if (source == null) return ToolResult.Error(error);
            if (!SandboxPolicy.CheckReadablePath(source, out var fullPath, out error)) return ToolResult.Error(error);
            if (route.Id == ServiceRoutes.TripoStudio) return await RunOnTripo(input, context, source, fullPath);
            if (Path.GetExtension(source).ToLowerInvariant() != ".glb")
                return ToolResult.Error($"{source} is not a .glb. Meshy Rigging reads GLB files only (generate_3d_model makes them).");

            var sourceAsset = AssetDatabase.LoadAssetAtPath<GameObject>(source);
            float height = input.Value<float?>("height") ?? HumanoidModels.Height(sourceAsset) ?? 1.75f;
            if (height < 0.3f || height > 3f) height = 1.75f;
            var name = input.Value<string>("name") ?? Path.GetFileNameWithoutExtension(source) + " Rigged";
            List<MeshyAnimations.Preset> presets = null;
            if (Clips(input) > 0)
            {
                presets = MeshyAnimations.Resolve((input["animations"] as JArray).Select(t => t.ToString()), out var presetError);
                if (presets == null) return ToolResult.Error(presetError);
            }

            JObject output;
            try
            {
                if (presets != null && presets.Count > 0)
                    output = await MeshyAnimations.Run(fullPath, height, input.Value<bool?>("fingers") ?? false, presets, context);
                else
                {
                context.Report("Uploading the model to fal.ai");
                var url = await FalClient.Upload(AgentSettings.FalRestUrl, key, File.ReadAllBytes(fullPath), "model/gltf-binary",
                    Path.GetFileName(source).Replace(' ', '_'), context.Cancellation);
                var body = new JObject
                {
                    ["model_url"] = url,
                    ["height_meters"] = Math.Round(height, 2),
                    ["skeleton_template"] = "mixamo",
                    ["include_fingers"] = input.Value<bool?>("fingers") ?? false,
                };
                context.Report("Rigging with Meshy on fal.ai");
                (output, _) = await FalClient.Run(AgentSettings.FalBaseUrl, key, Endpoint, body, context.Progress, context.Cancellation);
                }
            }
            catch (FalException e) { return ToolResult.Error(e.Message + (e.Message.Contains("422") ? " The model may not read as one humanoid: try again with fingers off, or generate it again from a front view (face toward the camera) in a clear T-pose." : "")); }

            var fbxUrl = (output["rigged_character_fbx"] as JObject)?.Value<string>("url");
            if (fbxUrl == null) return ToolResult.Error("fal.ai returned no rigged FBX: " + Short(output.ToString(Newtonsoft.Json.Formatting.None), 300));

            var folder = GeneratedAssets.NewFolder(name);
            var fileName = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            if (fileName.Length == 0) fileName = "Character";
            var path = $"{folder}/{fileName}.fbx";
            try
            {
                context.Report("Downloading the rigged model");
                File.WriteAllBytes(path, await FalClient.Download(fbxUrl, context.Cancellation));
            }
            catch (FalException e) { return ToolResult.Error(e.Message); }
            File.WriteAllText($"{folder}/info.json", new JObject
            {
                ["name"] = name,
                ["kind"] = "rigged character",
                ["source"] = source,
                ["endpoint"] = Endpoint,
                ["skeleton"] = "mixamo",
                ["cost_usd"] = Price,
                ["created"] = DateTime.Now.ToString("s"),
            }.ToString());

            context.Report("Importing it as a Humanoid");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var text = new StringBuilder();
            text.AppendLine($"Rigged with fal.ai {Endpoint} (Mixamo skeleton).");
            text.AppendLine($"Model asset: {path}");
            var avatar = HumanoidModels.MakeHumanoid(path, out error);
            if (avatar == null) text.AppendLine(error);
            else text.AppendLine($"Humanoid avatar: {avatar.name} (valid).");
            text.AppendLine(Textures(path, source));
            var fitted = HumanoidModels.FitImportHeight(path, height);
            if (fitted != null) text.AppendLine($"Height {fitted.Value:0.00} m.");
            if (presets != null && presets.Count > 0)
            {
                var problems = new List<string>();
                var clips = await MeshyAnimations.ImportClips(output, presets, folder, avatar, true, context, problems);
                text.AppendLine($"Animations ({clips.Count}) in {folder}/Animations: " + string.Join(", ", clips.Select(c => c.name + (c.isLooping ? " (loops)" : ""))) +
                                (problems.Count > 0 ? ". Problems: " + string.Join("; ", problems) : "") +
                                ". They are Humanoid clips: use them in any humanoid Animator Controller (add_character_animations can make one).");
            }
            text.AppendLine($"Cost ≈ ${Cost(input):0.00} on fal.ai.");
            text.Append(avatar != null
                ? $"Next: swap_character_model(character: <the player or NPC>, model: \"{path}\") to wear it, then check it in Play mode."
                : "Fix the avatar before using it on a humanoid Animator.");
            var result = avatar != null ? ToolResult.Ok(text.ToString()) : ToolResult.Error(text.ToString());
            result.CostUsd = Cost(input);
            return result;
        }

        /// <summary>
        /// Rigging on Tripo Studio: the model goes there (or is already there), gets a Mixamo-named skeleton, motion presets are put
        /// on it one by one, and the rigged FBX and the clips come back as Humanoid.
        /// </summary>
        async Task<ToolResult> RunOnTripo(JObject input, ToolContext context, string source, string fullPath)
        {
            var ct = context.Cancellation;
            var sourceAsset = AssetDatabase.LoadAssetAtPath<GameObject>(source);
            float height = input.Value<float?>("height") ?? HumanoidModels.Height(sourceAsset) ?? 1.75f;
            if (height < 0.3f || height > 3f) height = 1.75f;
            var name = input.Value<string>("name") ?? Path.GetFileNameWithoutExtension(source) + " Rigged";
            try
            {
                List<Providers.Tripo.TripoStudio.Motion> motions = null;
                if (Clips(input) > 0)
                {
                    motions = await TripoMotions.Resolve((input["animations"] as JArray).Select(t => t.ToString()), ct);
                    if (motions == null) return ToolResult.Error(TripoMotions.LastError);
                }
                var modelId = await Providers.Tripo.TripoStudio.ModelFor(source, fullPath, context.Report, ct);
                var rigged = await Providers.Tripo.TripoStudio.Rig(modelId, "biped", context.Report, ct);
                var (bytes, _) = await Providers.Tripo.TripoStudio.Export(rigged, "fbx", context.Report, ct);

                var folder = GeneratedAssets.NewFolder(name);
                var fileName = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
                if (fileName.Length == 0) fileName = "Character";
                var path = $"{folder}/{fileName}.fbx";
                File.WriteAllBytes(path, bytes);
                File.WriteAllText($"{folder}/info.json", new JObject
                {
                    ["name"] = name,
                    ["kind"] = "rigged character",
                    ["source"] = source,
                    ["rigged_on"] = "Tripo Studio",
                    ["tripo_model_id"] = rigged,
                    ["skeleton"] = "mixamo",
                    ["created"] = DateTime.Now.ToString("s"),
                }.ToString());

                context.Report("Importing it as a Humanoid");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var text = new StringBuilder();
                text.AppendLine($"Rigged on Tripo Studio (model {rigged}, Mixamo skeleton).");
                text.AppendLine($"Model asset: {path}");
                var avatar = HumanoidModels.MakeHumanoid(path, out var error);
                if (avatar == null) text.AppendLine(error);
                else text.AppendLine($"Humanoid avatar: {avatar.name} (valid).");
                text.AppendLine(Textures(path, source));
                var fitted = HumanoidModels.FitImportHeight(path, height);
                if (fitted != null) text.AppendLine($"Height {fitted.Value:0.00} m.");
                int credits = 20;
                if (motions != null && motions.Count > 0)
                {
                    var problems = new List<string>();
                    var clips = await TripoMotions.ImportClips(rigged, motions, folder, avatar, true, context, problems);
                    credits += 10 * motions.Count;
                    text.AppendLine($"Animations ({clips.Count}) in {folder}/Animations: " + string.Join(", ", clips.Select(c => c.name + (c.isLooping ? " (loops)" : ""))) +
                                    (problems.Count > 0 ? ". Problems: " + string.Join("; ", problems) : "") +
                                    ". They are Humanoid clips: use them in any humanoid Animator Controller (add_character_animations can make one).");
                }
                text.AppendLine($"≈ {credits} Tripo Studio credits from the user's plan (reference rates).");
                text.Append(avatar != null
                    ? $"Next: swap_character_model(character: <the player or NPC>, model: \"{path}\") to wear it, then check it in Play mode."
                    : "Fix the avatar before using it on a humanoid Animator.");
                var result = avatar != null ? ToolResult.Ok(text.ToString()) : ToolResult.Error(text.ToString());
                result.TripoCredits = credits;
                return result;
            }
            catch (Providers.Tripo.TripoException e) { return ToolResult.Error(e.Message); }
        }

        static string ResolveModel(string model, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(model)) { error = "Give the model to rig."; return null; }
            model = model.Trim();
            if (model.StartsWith("Assets/") && AssetDatabase.LoadMainAssetAtPath(model) != null) return model;
            var go = ObjectResolver.Find(model, out error);
            if (go == null) return null;
            var asset = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
            var path = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            if (string.IsNullOrEmpty(path)) { error = $"{ObjectResolver.Describe(go)} is not made from a model asset; give the .glb path."; return null; }
            return path;
        }

        /// <summary>
        /// FBX files carry their textures inside: extract them so the materials keep them. If the FBX came without
        /// textures, its materials are mapped to the source GLB's (same mesh, same UVs).
        /// </summary>
        static string Textures(string path, string source)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            if (importer == null) return "";
            var folder = Path.GetDirectoryName(path)?.Replace('\\', '/') + "/Textures";
            Directory.CreateDirectory(folder);
            if (importer.ExtractTextures(folder))
            {
                AssetDatabase.Refresh();
                importer.SaveAndReimport();
            }
            else if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            var materials = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().ToList();
            if (materials.Count > 0 && materials.All(m => m.mainTexture != null)) return "Textures: from the rigged file.";

            var sourceMaterials = AssetDatabase.LoadAllAssetsAtPath(source).OfType<Material>().ToList();
            if (sourceMaterials.Count == 0) return "Textures: none found; the model may look plain.";
            foreach (var material in materials)
            {
                var match = sourceMaterials.FirstOrDefault(m => m.name == material.name) ?? sourceMaterials[0];
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(material), match);
            }
            importer.SaveAndReimport();
            return $"Textures: the rigged file had none, so it uses the materials of {Path.GetFileName(source)}.";
        }
    }

    public sealed class SwapCharacterModelTool : AgentTool
    {
        public override string Name => "swap_character_model";
        public override string Description =>
            "Puts a Humanoid model (e.g. from rig_character) on an existing character that has a humanoid Animator (player, NPC), " +
            "keeping its controller, scripts, animations and camera: the new mesh and skeleton go under the Animator, the old ones are " +
            "switched off (not deleted), the Animator gets the new avatar, and the model is scaled to the old height. Undoable.";
        public override JObject InputSchema => Schema(
            ("character", Str("The character object (path or #id), e.g. the player root with the Animator."), true),
            ("model", Str("Humanoid model asset (.fbx) to wear."), true),
            ("height", Num("Height in meters. Default: the current character's height."), false));
        public override ToolRisk Risk => ToolRisk.Modifies;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var go = ObjectResolver.Find(input.Value<string>("character"), out var error);
            if (go == null) return Task.FromResult(ToolResult.Error(error));
            var animator = go.GetComponent<Animator>() ?? go.GetComponentInChildren<Animator>(true);
            if (animator == null) return Task.FromResult(ToolResult.Error($"{ObjectResolver.Describe(go)} has no Animator. Add one (add_component Animator) with a controller first."));
            if (animator.avatar != null && !animator.avatar.isHuman)
                return Task.FromResult(ToolResult.Error("The character's Animator uses a Generic avatar; its animations would not fit another skeleton. Only Humanoid characters can switch models this way."));

            var path = input.Value<string>("model")?.Trim();
            var asset = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) return Task.FromResult(ToolResult.Error($"No model at {path}."));
            var avatar = HumanoidModels.MakeHumanoid(path, out error);
            if (avatar == null) return Task.FromResult(ToolResult.Error(error));

            var root = animator.transform;
            var oldParts = OldParts(animator);
            var oldBounds = Bounds(oldParts);
            float height = input.Value<float?>("height") ?? oldBounds?.size.y ?? 1.75f;
            var fitted = HumanoidModels.FitImportHeight(path, height);
            asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);

            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset, go.scene);
            Undo.RegisterCreatedObjectUndo(instance, "Swap character model");
            instance.transform.SetPositionAndRotation(root.position, root.rotation);
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

            // The avatar's bone paths start at the model's root, so its children go straight under the Animator.
            var names = new HashSet<string>(instance.transform.Cast<Transform>().Select(t => t.name));
            foreach (var part in oldParts)
            {
                Undo.RecordObject(part.gameObject, "Swap character model");
                part.gameObject.SetActive(false);
                if (names.Contains(part.name) || !part.name.EndsWith(" (old model)")) part.name += " (old model)";
            }
            foreach (var child in instance.transform.Cast<Transform>().ToList())
                Undo.SetTransformParent(child, root, true, "Swap character model");
            Undo.DestroyObjectImmediate(instance);

            Undo.RecordObject(animator, "Swap character model");
            animator.avatar = avatar;
            animator.Rebind();
            EditorUtility.SetDirty(animator);
            if (go.scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(go.scene);
            Undo.CollapseUndoOperations(group);

            int mapped = 0;
            for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
                if (animator.GetBoneTransform(bone) != null) mapped++;

            var text = new StringBuilder();
            text.AppendLine($"{ObjectResolver.Describe(animator.gameObject)} now wears {Path.GetFileNameWithoutExtension(path)} (avatar {avatar.name}, {mapped} humanoid bones bound).");
            text.AppendLine(oldParts.Count > 0
                ? "Switched off, not deleted: " + string.Join(", ", oldParts.Select(p => p.name)) + "."
                : "There was no old mesh or skeleton to switch off.");
            if (fitted != null) text.AppendLine($"Height {fitted.Value:0.00} m (was {(oldBounds?.size.y ?? 0):0.00} m).");
            var left = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            var right = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            if (left != null && right != null && Vector3.Dot(Vector3.Cross(right.position - left.position, Vector3.up), root.forward) < 0)
                text.AppendLine("Its rest pose faces backwards; Humanoid animation usually turns it right in Play mode. Check it there.");
            text.Append("Check it in Play mode (play_mode + capture_view): walk, run and jump should play on the new body. The user can undo it with the Undo button.");
            return Task.FromResult(mapped > 0 ? ToolResult.Ok(text.ToString()) : ToolResult.Error("No humanoid bones were bound after the swap. " + text));
        }

        /// <summary>Children of the Animator holding the old mesh or skeleton (cameras, targets and colliders stay).</summary>
        static List<Transform> OldParts(Animator animator)
        {
            var root = animator.transform;
            var hips = animator.avatar != null && animator.avatar.isValid && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            var parts = new List<Transform>();
            foreach (Transform child in root)
            {
                if (!child.gameObject.activeSelf) continue;
                bool hasMesh = child.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0;
                bool hasSkeleton = hips != null && (hips == child || hips.IsChildOf(child));
                if (hasMesh || hasSkeleton) parts.Add(child);
            }
            return parts;
        }

        static Bounds? Bounds(List<Transform> parts)
        {
            Bounds? bounds = null;
            foreach (var renderer in parts.SelectMany(p => p.GetComponentsInChildren<Renderer>(true)))
            {
                if (bounds == null) bounds = renderer.bounds;
                else { var b = bounds.Value; b.Encapsulate(renderer.bounds); bounds = b; }
            }
            return bounds;
        }
    }
}
