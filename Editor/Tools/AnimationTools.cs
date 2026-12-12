using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Fal;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Meshy's animation presets (fal.ai multi-animation): the list, picking by words, importing clips as Humanoid.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class MeshyAnimations
    {
        public sealed class Preset
        {
            public int Id;
            public string Name, Category, SubCategory, Rig;
            public bool Loops
            {
                get
                {
                    bool Has(string w) => Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
                    // One-off moves inside looping categories: jumps, stops, turns and transitions.
                    if (SubCategory == "Transitioning" || SubCategory == "TurningAround" || Has("jump") || Has("stop") || Has("_to_") || Has("transition") || Has("slide") || Has("charge")) return false;
                    return SubCategory == "Idle" || Category == "WalkAndRun" || Category == "Dancing" || SubCategory == "Sleeping" || Has("idle") || Has("walk") || Has("run");
                }
            }
        }

        public const string Endpoint = "fal-ai/meshy/rigging/multi-animation";
        public const double RigPrice = 0.20, ClipPrice = 0.12;
        static List<Preset> presets;

        public static List<Preset> All
        {
            get
            {
                if (presets != null) return presets;
                presets = new List<Preset>();
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MeshyAnimations).Assembly);
                var path = package != null ? Path.Combine(package.resolvedPath, "Editor", "Data", "meshy_animations.tsv") : null;
                if (path == null || !File.Exists(path)) return presets;
                foreach (var line in File.ReadAllLines(path))
                {
                    if (line.StartsWith("#")) continue;
                    var p = line.Split('\t');
                    if (p.Length >= 5 && int.TryParse(p[0], out var id))
                        presets.Add(new Preset { Id = id, Name = p[1], Category = p[2], SubCategory = p[3], Rig = p[4] });
                }
                return presets;
            }
        }

        /// <summary>Humanoid presets fal accepts (ids 0–696).</summary>
        public static IEnumerable<Preset> Usable => All.Where(p => p.Rig == "biped" && p.Id <= 696);

        public static List<Preset> Search(string words, int max)
        {
            var terms = (words ?? "").ToLowerInvariant().Split(new[] { ' ', ',', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) return Usable.Take(max).ToList();
            return Usable
                .Select(p => (p, score: terms.Sum(t => (p.Name.ToLowerInvariant().Contains(t) ? 3 : 0) + (p.SubCategory.ToLowerInvariant().Contains(t) ? 2 : 0) + (p.Category.ToLowerInvariant().Contains(t) ? 1 : 0))))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score).ThenBy(x => x.p.Name.Length).ThenBy(x => x.p.Id)
                .Take(max).Select(x => x.p).ToList();
        }

        /// <summary>Plain words people use for the basic moves, mapped to a sensible preset.</summary>
        static readonly Dictionary<string, int> Common = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["idle"] = 0, ["walk"] = 30, ["walking"] = 30, ["run"] = 14, ["running"] = 14, ["sprint"] = 16, ["jump"] = 86,
            ["crouch walk"] = 524, ["sneak"] = 524, ["dance"] = 22, ["wave"] = 28, ["hello"] = 28, ["sit"] = 32, ["sitting"] = 32,
            ["death"] = 8, ["die"] = 8, ["dead"] = 8, ["hit"] = 178, ["hurt"] = 178, ["attack"] = 4, ["punch"] = 198, ["kick"] = 103,
            ["talk"] = 56, ["cheer"] = 59, ["open door"] = 285, ["pick up"] = 276, ["sleep"] = 267, ["bow"] = 41, ["reload"] = 170,
        };

        /// <summary>Each item is an id, an exact preset name, or words ('sword attack'): the best match.</summary>
        public static List<Preset> Resolve(IEnumerable<string> items, out string error)
        {
            error = null;
            var list = new List<Preset>();
            foreach (var raw in items)
            {
                var item = raw.Trim();
                Preset found = int.TryParse(item, out var id) ? Usable.FirstOrDefault(p => p.Id == id)
                    : Usable.FirstOrDefault(p => string.Equals(p.Name, item.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase))
                      ?? (Common.TryGetValue(item, out var common) ? Usable.FirstOrDefault(p => p.Id == common) : null)
                      ?? Search(item, 1).FirstOrDefault();
                if (found == null) { error = $"No animation matches '{item}'. Use list_animations to search."; return null; }
                if (list.All(p => p.Id != found.Id)) list.Add(found);
            }
            if (list.Count > 10) { error = "At most 10 animations per request."; return null; }
            return list;
        }

        public static double Price(int clips) => RigPrice + ClipPrice * clips;

        /// <summary>Imports one clip file as Humanoid, retargeted through the rigged model's avatar, named and looped.</summary>
        public static AnimationClip ImportClip(string path, Avatar avatar, Preset preset, bool inPlace)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) return null;
            importer.animationType = ModelImporterAnimationType.Human;
            if (avatar != null && avatar.isHuman)
            {
                importer.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                importer.sourceAvatar = avatar;
            }
            else importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importAnimation = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
            importer.SaveAndReimport();
            var clips = importer.defaultClipAnimations;
            if (clips.Length == 0) return null;
            var loop = preset.Loops;
            foreach (var clip in clips)
            {
                clip.name = preset.Name;
                clip.loopTime = loop;
                clip.loopPose = loop;
                // Locomotion for a CharacterController plays in place: the controller moves the character.
                clip.lockRootRotation = loop;
                clip.keepOriginalOrientation = true;
                clip.lockRootHeightY = loop;
                clip.keepOriginalPositionY = true;
                clip.lockRootPositionXZ = inPlace && loop;
            }
            importer.clipAnimations = clips.Take(1).ToArray();
            importer.SaveAndReimport();
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
        }

        /// <summary>A small controller: the first clip loops by default, every other clip has a trigger and returns after it ends.</summary>
        public static string MakeController(string folder, string name, List<AnimationClip> clips)
        {
            var path = $"{folder}/{name} Animations.controller";
            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            var machine = controller.layers[0].stateMachine;
            AnimatorState home = null;
            foreach (var clip in clips)
            {
                var state = machine.AddState(clip.name);
                state.motion = clip;
                if (home == null) { home = state; machine.defaultState = state; continue; }
                controller.AddParameter(clip.name, AnimatorControllerParameterType.Trigger);
                var into = machine.AddAnyStateTransition(state);
                into.AddCondition(AnimatorConditionMode.If, 0, clip.name);
                into.duration = 0.15f;
                into.canTransitionToSelf = false;
                if (!clip.isLooping)
                {
                    var back = state.AddTransition(home);
                    back.hasExitTime = true;
                    back.exitTime = 0.9f;
                    back.duration = 0.2f;
                }
            }
            AssetDatabase.SaveAssets();
            return path;
        }

        /// <summary>Calls multi-animation for a humanoid GLB; returns the output (rigged character + one clip per preset).</summary>
        public static async Task<JObject> Run(string glbPath, float height, bool fingers, List<Preset> chosen, ToolContext context)
        {
            var key = AgentSettings.GetApiKey(AgentSettings.FalProvider);
            context.Report("Uploading the model to fal.ai");
            var url = await FalClient.Upload(AgentSettings.FalRestUrl, key, File.ReadAllBytes(glbPath), "model/gltf-binary", Path.GetFileName(glbPath).Replace(' ', '_'), context.Cancellation);
            var body = new JObject
            {
                ["model_url"] = url,
                ["height_meters"] = Math.Round(height, 2),
                ["skeleton_template"] = "mixamo",
                ["include_fingers"] = fingers,
                ["animation_action_ids"] = new JArray(chosen.Select(p => p.Id)),
            };
            context.Report($"Rigging and animating ({chosen.Count} clips) with Meshy on fal.ai");
            var (output, _) = await FalClient.Run(AgentSettings.FalBaseUrl, key, Endpoint, body, context.Progress, context.Cancellation);
            return output;
        }

        /// <summary>Downloads and imports the clips of a multi-animation output into folder/Animations.</summary>
        public static async Task<List<AnimationClip>> ImportClips(JObject output, List<Preset> chosen, string folder, Avatar avatar, bool inPlace, ToolContext context, List<string> problems)
        {
            var clips = new List<AnimationClip>();
            var animationFolder = $"{folder}/Animations";
            AssetHelpers.EnsureFolder(animationFolder);
            var items = (output["animations"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            foreach (var preset in chosen)
            {
                var item = items.FirstOrDefault(a => a.Value<int?>("action_id") == preset.Id);
                var url = (item?["animation_fbx"] as JObject)?.Value<string>("url");
                if (url == null) { problems.Add($"{preset.Name}: no clip came back"); continue; }
                context.Report("Downloading " + preset.Name);
                var path = $"{animationFolder}/{preset.Name}.fbx";
                File.WriteAllBytes(path, await FalClient.Download(url, context.Cancellation));
                var clip = ImportClip(path, avatar, preset, inPlace);
                if (clip != null) clips.Add(clip);
                else problems.Add($"{preset.Name}: Unity found no animation in the file");
            }
            return clips;
        }
    }

    /// <summary>Tripo Studio's motion presets put on a rigged model, imported as Humanoid clips like Meshy's.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class TripoMotions
    {
        public static string LastError;

        /// <summary>Motion presets for the words (exact id or title first); null with LastError when one is not found.</summary>
        public static async Task<List<Providers.Tripo.TripoStudio.Motion>> Resolve(IEnumerable<string> words, System.Threading.CancellationToken ct)
        {
            var presets = await Providers.Tripo.TripoStudio.MotionPresets("biped", ct);
            var chosen = new List<Providers.Tripo.TripoStudio.Motion>();
            foreach (var word in words.Where(w => !string.IsNullOrWhiteSpace(w)).Take(10))
            {
                var match = Providers.Tripo.TripoStudio.Match(presets, word, 1).FirstOrDefault();
                if (match == null)
                {
                    LastError = $"No Tripo Studio motion preset matches '{word}'. Look with list_animations (it lists Tripo's presets while rigging is on Tripo Studio).";
                    return null;
                }
                if (!chosen.Any(c => c.Id == match.Id)) chosen.Add(match);
            }
            return chosen;
        }

        /// <summary>
        /// Retargets each motion onto the rigged model, then exports the model once with all of them baked in (Tripo's standalone
        /// clips are skeleton-only GLBs, which Unity cannot make Humanoid) and imports the takes as Humanoid clips.
        /// </summary>
        public static async Task<List<AnimationClip>> ImportClips(string riggedId, List<Providers.Tripo.TripoStudio.Motion> motions, string folder, Avatar avatar, bool inPlace, ToolContext context, List<string> problems)
        {
            var clips = new List<AnimationClip>();
            var done = new List<(Providers.Tripo.TripoStudio.Motion motion, string taskId)>();
            foreach (var motion in motions)
            {
                try
                {
                    var task = await Providers.Tripo.TripoStudio.Retarget(riggedId, motion, context.Report, context.Cancellation);
                    var id = task.Value<string>("task_id");
                    if (id == null) problems.Add($"{motion.Title}: no retarget task id");
                    else done.Add((motion, id));
                }
                catch (Providers.Tripo.TripoException e) { problems.Add($"{motion.Title}: {e.Message}"); }
            }
            if (done.Count == 0) return clips;

            var animationFolder = $"{folder}/Animations";
            AssetHelpers.EnsureFolder(animationFolder);
            string path;
            try
            {
                var (bytes, _) = await Providers.Tripo.TripoStudio.Export(riggedId, "fbx", context.Report, context.Cancellation, done.Select(d => d.taskId));
                var names = string.Join(" ", done.Select(d => Clean(d.motion.Title))).Trim();
                path = $"{animationFolder}/{(names.Length > 0 && names.Length < 60 ? names : "Motions")}.fbx";
                File.WriteAllBytes(path, bytes);
            }
            catch (Providers.Tripo.TripoException e) { problems.Add("export with the motions: " + e.Message); return clips; }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) { problems.Add($"Unity could not read {path}"); return clips; }
            importer.animationType = ModelImporterAnimationType.Human;
            if (avatar != null && avatar.isHuman)
            {
                importer.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                importer.sourceAvatar = avatar;
            }
            else importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importAnimation = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
            importer.SaveAndReimport();
            var takes = importer.defaultClipAnimations;
            if (takes.Length == 0) { problems.Add($"Unity found no animation in {path}"); return clips; }
            if (takes.Length != done.Count) problems.Add($"{done.Count} motions but {takes.Length} takes in the file; named in order");
            for (int i = 0; i < takes.Length; i++)
            {
                var motion = i < done.Count ? done[i].motion : null;
                var loop = motion?.Loops ?? false;
                takes[i].name = motion != null ? Clean(motion.Title) : takes[i].name;
                takes[i].loopTime = loop;
                takes[i].loopPose = loop;
                takes[i].lockRootRotation = loop;
                takes[i].keepOriginalOrientation = true;
                takes[i].lockRootHeightY = loop;
                takes[i].keepOriginalPositionY = true;
                takes[i].lockRootPositionXZ = inPlace && loop;
            }
            importer.clipAnimations = takes;
            importer.SaveAndReimport();
            clips.AddRange(AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")));
            return clips;
        }

        static string Clean(string title)
        {
            var clean = new string((title ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            return clean.Length > 0 ? char.ToUpperInvariant(clean[0]) + clean.Substring(1) : "Motion";
        }
    }

    public sealed class ListAnimationsTool : AgentTool
    {
        public override string Name => "list_animations";
        public override string Description =>
            "Searches the animation presets of the service the user chose for rigging: Tripo Studio's motion presets, or Meshy's library of " +
            "677 humanoid animations on fal.ai (idle, walk, run, jump, fight, sword, bow, gun reload, dodge, hit reactions, deaths, sitting, " +
            "sleeping, talking gestures, waving, picking up, opening doors, dances, workouts…), by words. " +
            "Use the names with rig_character(animations: …) or add_character_animations.";
        public override JObject InputSchema => Schema(("search", Str("Words, e.g. 'sword attack', 'idle', 'sit', 'open door', 'death'."), true));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (ServiceRoutes.Uses(ServiceRoutes.Job.Rigging, ServiceRoutes.TripoStudio))
            {
                try
                {
                    var presets = await Providers.Tripo.TripoStudio.MotionPresets("biped", context.Cancellation);
                    var hits = Providers.Tripo.TripoStudio.Match(presets, input.Value<string>("search"), 25);
                    if (hits.Count == 0) return ToolResult.Ok($"No Tripo Studio preset matches. Its {presets.Count} biped presets include: " + string.Join(", ", presets.Take(30).Select(p => p.Title)));
                    var list = new StringBuilder($"{hits.Count} Tripo Studio motion presets (motion id · title · type · loops):\n");
                    foreach (var p in hits) list.AppendLine($"- {p.Id} · {p.Title} · {p.ActionType}{(p.Loops ? " · loops" : "")}");
                    return ToolResult.Ok(list.ToString().TrimEnd());
                }
                catch (Providers.Tripo.TripoException e) { return ToolResult.Error(e.Message); }
            }
            return await Task.FromResult(MeshyList(input));
        }

        static ToolResult MeshyList(JObject input)
        {
            if (MeshyAnimations.All.Count == 0) return ToolResult.Error("The animation list (Editor/Data/meshy_animations.tsv) is missing from the package.");
            var found = MeshyAnimations.Search(input.Value<string>("search"), 25);
            if (found.Count == 0) return ToolResult.Ok("Nothing matches; try other words (categories: DailyActions, WalkAndRun, Fighting, BodyMovements, Dancing).");
            var sb = new StringBuilder($"{found.Count} Meshy matches on fal.ai (id · name · category/subcategory · loops):\n");
            foreach (var p in found) sb.AppendLine($"- {p.Id} · {p.Name} · {p.Category}/{p.SubCategory}{(p.Loops ? " · loops" : "")}");
            return ToolResult.Ok(sb.ToString().TrimEnd());
        }
    }

    public sealed class AddCharacterAnimationsTool : AgentTool
    {
        public override string Name => "add_character_animations";
        public override string Description =>
            "Adds animation clips to a rigged character (from rig_character), as Humanoid clips that also play on any other humanoid " +
            "character: e.g. idle, walk, run, jump, wave, sit, sword attack, death. On Tripo Studio (when chosen for rigging; ≈ 10 plan " +
            "credits a clip; the character must have been rigged there) or Meshy's library on fal.ai ($0.20 + $0.12 per clip); the user is always asked. Clips land in the character's folder under Animations; looping ones (idle, " +
            "walk, run, dance) loop and play in place. Optionally makes an Animator Controller (first clip = default, a trigger per " +
            "other clip) and puts it on a character. For a player controller that already has animations (e.g. Starter Assets), swap " +
            "clips in its controller instead. Pick names with list_animations.";
        public override JObject InputSchema => Schema(
            ("model", Str("The rigged character (.fbx from rig_character) or its source .glb."), true),
            ("animations", Arr(new JObject { ["type"] = "string" }, "Up to 10: preset names or ids from list_animations, or plain words ('idle', 'wave', 'sword attack')."), true),
            ("in_place", Bool("Looping moves stay in place (for CharacterController movement). Default true."), false),
            ("make_controller", Bool("Also make an Animator Controller with these clips. Default false."), false),
            ("apply_to", Str("Object (path or #id) whose Animator gets that controller (needs make_controller)."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;

        static int Count(JObject input) => Math.Min(10, (input["animations"] as JArray)?.Count ?? 0);
        static bool OnTripo => ServiceRoutes.Uses(ServiceRoutes.Job.Rigging, ServiceRoutes.TripoStudio);
        static string CostText(JObject input) => OnTripo ? $"≈ {10 * Count(input)} Tripo Studio credits" : $"≈ ${MeshyAnimations.Price(Count(input)):0.00}";
        public override string ApproveLabelFor(JObject input) => (OnTripo ? "Animate on Tripo Studio" : "Animate") + $" ({CostText(input)})";
        public override string Summarize(JObject input) =>
            string.Join(", ", (input["animations"] as JArray)?.Select(t => t.ToString()).Take(10) ?? Enumerable.Empty<string>()) + $" · {CostText(input)}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var route = ServiceRoutes.Resolve(ServiceRoutes.Job.Rigging);
            if (route == null) return ToolResult.Error(ServiceRoutes.Missing(ServiceRoutes.Job.Rigging));
            var model = input.Value<string>("model")?.Trim() ?? "";
            if (AssetDatabase.LoadMainAssetAtPath(model) == null) return ToolResult.Error($"No asset at {model}.");
            var folder = Path.GetDirectoryName(model)?.Replace('\\', '/');
            if (route.Id == ServiceRoutes.TripoStudio) return await RunOnTripo(input, context, model, folder);
            // The rig's source GLB is in the rigged folder's info.json.
            string glb = model.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ? model : null;
            Avatar avatar = null;
            if (glb == null)
            {
                avatar = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Avatar>().FirstOrDefault();
                var info = $"{folder}/info.json";
                if (File.Exists(info)) glb = JObject.Parse(File.ReadAllText(info)).Value<string>("source");
                if (glb == null || !File.Exists(glb)) return ToolResult.Error("Could not find the character's source .glb (info.json 'source'); give the .glb.");
            }
            var chosen = MeshyAnimations.Resolve((input["animations"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>(), out var error);
            if (chosen == null) return ToolResult.Error(error);
            if (chosen.Count == 0) return ToolResult.Error("Name at least one animation.");

            var height = HumanoidModels.Height(AssetDatabase.LoadAssetAtPath<GameObject>(model)) ?? 1.75f;
            JObject output;
            try { output = await MeshyAnimations.Run(glb, height, false, chosen, context); }
            catch (FalException e) { return ToolResult.Error(e.Message); }

            var problems = new List<string>();
            var clips = await MeshyAnimations.ImportClips(output, chosen, folder, avatar, input.Value<bool?>("in_place") ?? true, context, problems);
            var price = MeshyAnimations.Price(chosen.Count);
            var sb = new StringBuilder();
            sb.AppendLine($"Imported {clips.Count} Humanoid clips into {folder}/Animations: " + string.Join(", ", clips.Select(c => c.name + (c.isLooping ? " (loops)" : ""))));
            if (problems.Count > 0) sb.AppendLine("Problems: " + string.Join("; ", problems));
            if (input.Value<bool?>("make_controller") == true && clips.Count > 0)
            {
                var name = Path.GetFileNameWithoutExtension(model);
                var controllerPath = MeshyAnimations.MakeController(folder, name, clips);
                sb.AppendLine($"Animator Controller: {controllerPath} (default {clips[0].name}; triggers: {string.Join(", ", clips.Skip(1).Select(c => c.name))}).");
                var target = input.Value<string>("apply_to");
                if (!string.IsNullOrEmpty(target))
                {
                    var go = ObjectResolver.Find(target, out var findError);
                    var animator = go != null ? go.GetComponent<Animator>() ?? Undo.AddComponent<Animator>(go) : null;
                    if (animator == null) sb.AppendLine("Not applied: " + findError);
                    else
                    {
                        Undo.RecordObject(animator, "Set animator controller");
                        animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controllerPath);
                        if (avatar != null && animator.avatar == null) animator.avatar = avatar;
                        SceneDirty.Mark(go);
                        sb.AppendLine($"Put on {ObjectResolver.Describe(go)}; fire a move from a script with animator.SetTrigger(\"<name>\").");
                    }
                }
            }
            sb.AppendLine($"Cost ≈ ${price:0.00} on fal.ai.");
            var result = clips.Count > 0 ? ToolResult.Ok(sb.ToString().TrimEnd()) : ToolResult.Error(sb.ToString().TrimEnd());
            result.CostUsd = price;
            return result;
        }

        /// <summary>Tripo Studio: the motions are put on the character's rigged Tripo model (from its info.json).</summary>
        async Task<ToolResult> RunOnTripo(JObject input, ToolContext context, string model, string folder)
        {
            var rigged = Providers.Tripo.TripoStudio.ModelIdOf(model);
            var info = $"{folder}/info.json";
            bool riggedThere = File.Exists(info) && JObject.Parse(File.ReadAllText(info)).Value<string>("rigged_on") == "Tripo Studio";
            if (rigged == null || !riggedThere)
                return ToolResult.Error("This character was not rigged on Tripo Studio, so Tripo has no skeleton to animate. Rig it there first " +
                                        "(rig_character with rigging on Tripo Studio), or choose fal.ai for rigging in Preferences to use Meshy's clips.");
            var avatar = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Avatar>().FirstOrDefault();
            try
            {
                var motions = await TripoMotions.Resolve((input["animations"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>(), context.Cancellation);
                if (motions == null) return ToolResult.Error(TripoMotions.LastError);
                if (motions.Count == 0) return ToolResult.Error("Name at least one animation.");
                var problems = new List<string>();
                var clips = await TripoMotions.ImportClips(rigged, motions, folder, avatar, input.Value<bool?>("in_place") ?? true, context, problems);
                var sb = new StringBuilder();
                sb.AppendLine($"Imported {clips.Count} Humanoid clips from Tripo Studio into {folder}/Animations: " + string.Join(", ", clips.Select(c => c.name + (c.isLooping ? " (loops)" : ""))));
                if (problems.Count > 0) sb.AppendLine("Problems: " + string.Join("; ", problems));
                if (input.Value<bool?>("make_controller") == true && clips.Count > 0)
                {
                    var controllerPath = MeshyAnimations.MakeController(folder, Path.GetFileNameWithoutExtension(model), clips);
                    sb.AppendLine($"Animator Controller: {controllerPath} (default {clips[0].name}; triggers: {string.Join(", ", clips.Skip(1).Select(c => c.name))}).");
                    var target = input.Value<string>("apply_to");
                    if (!string.IsNullOrEmpty(target))
                    {
                        var go = ObjectResolver.Find(target, out var findError);
                        var animator = go != null ? go.GetComponent<Animator>() ?? Undo.AddComponent<Animator>(go) : null;
                        if (animator == null) sb.AppendLine("Not applied: " + findError);
                        else
                        {
                            Undo.RecordObject(animator, "Set animator controller");
                            animator.runtimeAnimatorController = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controllerPath);
                            if (avatar != null && animator.avatar == null) animator.avatar = avatar;
                            SceneDirty.Mark(go);
                            sb.AppendLine($"Put on {ObjectResolver.Describe(go)}; fire a move from a script with animator.SetTrigger(\"<name>\").");
                        }
                    }
                }
                var credits = 10 * motions.Count;
                sb.AppendLine($"≈ {credits} Tripo Studio credits from the user's plan (reference rates).");
                var result = clips.Count > 0 ? ToolResult.Ok(sb.ToString().TrimEnd()) : ToolResult.Error(sb.ToString().TrimEnd());
                result.TripoCredits = credits;
                return result;
            }
            catch (Providers.Tripo.TripoException e) { return ToolResult.Error(e.Message); }
        }
    }
}
