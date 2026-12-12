using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    static class SceneDirty
    {
        public static void Mark(GameObject go)
        {
            if (go != null && go.scene.IsValid() && !EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(go.scene);
        }
    }

    public sealed class CreateObjectTool : AgentTool
    {
        public override string Name => "create_object";
        public override string Description =>
            "Creates a GameObject: an empty one, a primitive (cube, sphere, capsule, cylinder, plane, quad) or an instance of a prefab/model asset. " +
            "Position, rotation (Euler degrees) and scale are relative to the parent when one is given. Y is up, 1 unit = 1 meter. " +
            "color gives a primitive a simple colored material.";
        public override JObject InputSchema => Schema(
            ("name", Str("Name of the new object."), false),
            ("primitive", OneOf("Shape to create. Default 'empty'.", "empty", "cube", "sphere", "capsule", "cylinder", "plane", "quad"), false),
            ("prefab", Str("Asset path of a prefab or model to instantiate instead, e.g. 'Assets/Prefabs/Tree.prefab'."), false),
            ("parent", Str("Parent object path or #id."), false),
            ("position", Vec3("Position [x, y, z]."), false),
            ("rotation", Vec3("Rotation as Euler angles [x, y, z] in degrees."), false),
            ("scale", Vec3("Scale [x, y, z]."), false),
            ("color", Str("Color as '#RRGGBB', a name like 'red', or 'r,g,b' (0-1)."), false),
            ("ground", Bool("Lift or lower it so its lowest point rests at the given y (or at the ground where the Scene view looks, for a prefab without position)."), false),
            ("height", Num("Scale it uniformly to this height in meters."), false),
            ("components", Arr(Str("Component type name, e.g. 'Rigidbody', 'BoxCollider', 'Light' or a script class."), "Components to add."), false));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            GameObject parent = null;
            var parentName = input.Value<string>("parent");
            if (!string.IsNullOrEmpty(parentName))
            {
                parent = ObjectResolver.Find(parentName, out var parentError);
                if (parent == null) return Task.FromResult(ToolResult.Error(parentError));
            }

            var componentTypes = new List<Type>();
            if (input["components"] is JArray componentNames)
                foreach (var typeName in componentNames.Values<string>())
                {
                    var type = TypeResolver.FindComponentType(typeName, out var typeError);
                    if (type == null) return Task.FromResult(ToolResult.Error(typeError));
                    componentTypes.Add(type);
                }

            Color? color = null;
            if (input["color"] != null)
            {
                if (!ValueParser.TryColor(input["color"], out var c, out var colorError)) return Task.FromResult(ToolResult.Error(colorError));
                color = c;
            }

            GameObject go;
            var prefabPath = input.Value<string>("prefab");
            if (!string.IsNullOrEmpty(prefabPath))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (asset == null) return Task.FromResult(ToolResult.Error($"no prefab or model at '{prefabPath}' (find_assets can search)"));
                go = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            }
            else
            {
                switch (input.Value<string>("primitive") ?? "empty")
                {
                    case "cube": go = GameObject.CreatePrimitive(PrimitiveType.Cube); break;
                    case "sphere": go = GameObject.CreatePrimitive(PrimitiveType.Sphere); break;
                    case "capsule": go = GameObject.CreatePrimitive(PrimitiveType.Capsule); break;
                    case "cylinder": go = GameObject.CreatePrimitive(PrimitiveType.Cylinder); break;
                    case "plane": go = GameObject.CreatePrimitive(PrimitiveType.Plane); break;
                    case "quad": go = GameObject.CreatePrimitive(PrimitiveType.Quad); break;
                    default: go = new GameObject(); break;
                }
            }

            var name = input.Value<string>("name");
            if (!string.IsNullOrEmpty(name)) go.name = name;
            else if (string.IsNullOrEmpty(prefabPath) && go.name == "New Game Object") go.name = "GameObject";

            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (parent == null && stage != null && stage.prefabContentsRoot != null) parent = stage.prefabContentsRoot;
            if (parent != null) go.transform.SetParent(parent.transform, false);

            if (input["position"] != null && ValueParser.TryVector3(input["position"], out var position, out _)) go.transform.localPosition = position;
            if (input["rotation"] != null && ValueParser.TryVector3(input["rotation"], out var rotation, out _)) go.transform.localEulerAngles = rotation;
            if (input["scale"] != null && ValueParser.TryVector3(input["scale"], out var scale, out _)) go.transform.localScale = scale;
            if (input["position"] == null && parent == null && !string.IsNullOrEmpty(prefabPath)) go.transform.position = GeneratedAssets.DefaultSpot();
            if (input["height"] != null) GeneratedAssets.FitHeight(go, input.Value<float>("height"));
            if (input.Value<bool?>("ground") == true) GeneratedAssets.RestOn(go, go.transform.position.y);

            if (color.HasValue)
            {
                var renderer = go.GetComponent<Renderer>();
                if (renderer != null) renderer.sharedMaterial = AssetHelpers.ColorMaterial(color.Value);
            }

            var added = new List<string>();
            var problems = new List<string>();
            foreach (var type in componentTypes)
            {
                // In the editor GetComponent returns a "fake null" for missing components: compare with ==, not ??.
                var component = go.GetComponent(type);
                if (component == null) component = go.AddComponent(type);
                if (component != null) added.Add(type.Name);
                else problems.Add($"Unity refused to add {type.Name}");
            }

            Undo.RegisterCreatedObjectUndo(go, "AI Agent: create " + go.name);
            SceneDirty.Mark(go);

            var text = $"Created {ObjectResolver.Describe(go)} at world position {ValueParser.Format(go.transform.position)}";
            if (added.Count > 0) text += " with " + string.Join(", ", added);
            var coloredRenderer = go.GetComponent<Renderer>();
            if (color.HasValue)
                text += coloredRenderer != null ? $", material {AssetDatabase.GetAssetPath(coloredRenderer.sharedMaterial)}" : " (no renderer, so the color was not used)";
            if (problems.Count > 0) text += ". " + string.Join("; ", problems);
            return Task.FromResult(ToolResult.Ok(text + "."));
        }
    }

    public sealed class ModifyObjectTool : AgentTool
    {
        public override string Name => "modify_object";
        public override string Description =>
            "Changes a GameObject: rename, re-parent, move/rotate/scale (local, relative to the parent), set world position, " +
            "activate or deactivate, tag, layer, static flag. Only the given fields change.";
        public override JObject InputSchema => Schema(
            ("target", Str("Object path or #id."), true),
            ("name", Str("New name."), false),
            ("parent", Str("New parent path or #id; '/' moves it to the scene root. Keeps the world position."), false),
            ("position", Vec3("Local position."), false),
            ("rotation", Vec3("Local Euler rotation in degrees."), false),
            ("scale", Vec3("Local scale."), false),
            ("world_position", Vec3("World position."), false),
            ("world_rotation", Vec3("World Euler rotation in degrees."), false),
            ("active", Bool("Active state."), false),
            ("tag", Str("Tag (must exist in the Tag Manager)."), false),
            ("layer", Str("Layer name."), false),
            ("is_static", Bool("Mark as static (all static flags) or not."), false));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var go = ObjectResolver.Find(input.Value<string>("target"), out var error);
            if (go == null) return Task.FromResult(ToolResult.Error(error));
            var changes = new List<string>();
            var problems = new List<string>();

            Undo.RecordObject(go, "AI Agent: modify " + go.name);
            Undo.RecordObject(go.transform, "AI Agent: modify " + go.name);

            var parentName = input.Value<string>("parent");
            if (parentName != null)
            {
                if (parentName == "/" || parentName == "")
                {
                    Undo.SetTransformParent(go.transform, null, "AI Agent: re-parent");
                    changes.Add("moved to the scene root");
                }
                else
                {
                    var parent = ObjectResolver.Find(parentName, out var parentError);
                    if (parent == null) problems.Add(parentError);
                    else if (parent.transform.IsChildOf(go.transform)) problems.Add("cannot parent an object under its own child");
                    else
                    {
                        Undo.SetTransformParent(go.transform, parent.transform, "AI Agent: re-parent");
                        changes.Add("parent " + ObjectResolver.PathOf(parent));
                    }
                }
            }

            var newName = input.Value<string>("name");
            if (!string.IsNullOrEmpty(newName)) { go.name = newName; changes.Add("name " + newName); }

            void Vector(string field, Action<Vector3> apply)
            {
                if (input[field] == null) return;
                if (ValueParser.TryVector3(input[field], out var v, out var vError)) { apply(v); changes.Add($"{field} {ValueParser.Format(v)}"); }
                else problems.Add($"{field}: {vError}");
            }
            Vector("position", v => go.transform.localPosition = v);
            Vector("rotation", v => go.transform.localEulerAngles = v);
            Vector("scale", v => go.transform.localScale = v);
            Vector("world_position", v => go.transform.position = v);
            Vector("world_rotation", v => go.transform.eulerAngles = v);

            if (input["active"] != null) { go.SetActive(input.Value<bool>("active")); changes.Add("active " + go.activeSelf); }
            var tag = input.Value<string>("tag");
            if (!string.IsNullOrEmpty(tag))
            {
                try { go.tag = tag; changes.Add("tag " + tag); }
                catch (UnityException) { problems.Add($"tag '{tag}' is not defined in the Tag Manager"); }
            }
            var layer = input.Value<string>("layer");
            if (!string.IsNullOrEmpty(layer))
            {
                int index = int.TryParse(layer, out var n) ? n : LayerMask.NameToLayer(layer);
                if (index < 0 || index > 31) problems.Add($"layer '{layer}' does not exist");
                else { go.layer = index; changes.Add("layer " + LayerMask.LayerToName(index)); }
            }
            if (input["is_static"] != null) { go.isStatic = input.Value<bool>("is_static"); changes.Add("static " + go.isStatic); }

            SceneDirty.Mark(go);
            var text = $"{ObjectResolver.Describe(go)}: " + (changes.Count == 0 ? "nothing changed" : string.Join(", ", changes));
            if (problems.Count > 0) text += "\nProblems: " + string.Join("; ", problems);
            return Task.FromResult(new ToolResult { Text = text, IsError = changes.Count == 0 && problems.Count > 0 });
        }
    }

    public sealed class DeleteObjectsTool : AgentTool
    {
        public override string Name => "delete_objects";
        public override string Description => "Deletes GameObjects (with their children). The user can undo it.";
        public override JObject InputSchema => Schema(
            ("targets", Arr(Str("Object path or #id."), "Objects to delete."), true));
        public override ToolRisk Risk => ToolRisk.Dangerous;

        public override string Summarize(JObject input) =>
            input["targets"] is JArray a ? string.Join(", ", a.Values<string>().Take(5)) + (a.Count > 5 ? $" (+{a.Count - 5})" : "") : "";

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var errors = new List<string>();
            var objects = ObjectResolver.FindMany(input["targets"], errors);
            var deleted = new List<string>();
            foreach (var go in objects)
            {
                if (go == null) continue; // a child of an object deleted earlier in this call
                var description = ObjectResolver.Describe(go);
                var scene = go.scene;
                Undo.DestroyObjectImmediate(go);
                if (scene.IsValid() && !EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(scene);
                deleted.Add(description);
            }
            var text = "Deleted: " + (deleted.Count == 0 ? "nothing" : string.Join(", ", deleted));
            if (errors.Count > 0) text += "\nNot found: " + string.Join("; ", errors);
            return Task.FromResult(new ToolResult { Text = text, IsError = deleted.Count == 0 });
        }
    }

    public sealed class AddComponentTool : AgentTool
    {
        public override string Name => "add_component";
        public override string Description =>
            "Adds a component (built-in like 'Rigidbody', 'AudioSource', 'Light', or a compiled script class) to a GameObject, " +
            "optionally setting its fields right away (same rules as set_properties).";
        public override JObject InputSchema => Schema(
            ("target", Str("Object path or #id."), true),
            ("type", Str("Component type name."), true),
            ("properties", Obj("Optional field values, e.g. {\"mass\": 2, \"useGravity\": false}."), false));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var go = ObjectResolver.Find(input.Value<string>("target"), out var error);
            if (go == null) return Task.FromResult(ToolResult.Error(error));
            var type = TypeResolver.FindComponentType(input.Value<string>("type"), out error);
            if (type == null) return Task.FromResult(ToolResult.Error(error));

            var component = Undo.AddComponent(go, type);
            if (component == null)
                return Task.FromResult(ToolResult.Error($"Unity refused to add {type.Name} to {go.name} (already there and only one allowed, or it needs another component first)."));

            var text = $"Added {type.FullName} to {ObjectResolver.Describe(go)}.";
            bool failed = false;
            if (input["properties"] is JObject props && props.Count > 0)
            {
                var lines = PropertyWriter.Apply(component, props, out failed);
                text += "\n" + string.Join("\n", lines);
            }
            SceneDirty.Mark(go);
            return Task.FromResult(new ToolResult { Text = text, IsError = false });
        }
    }

    public sealed class RemoveComponentTool : AgentTool
    {
        public override string Name => "remove_component";
        public override string Description => "Removes a component from a GameObject. The user can undo it.";
        public override JObject InputSchema => Schema(
            ("target", Str("Object path or #id."), true),
            ("type", Str("Component type name."), true));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var go = ObjectResolver.Find(input.Value<string>("target"), out var error);
            if (go == null) return Task.FromResult(ToolResult.Error(error));
            var component = TypeResolver.FindComponent(go, input.Value<string>("type"), out error);
            if (component == null) return Task.FromResult(ToolResult.Error(error));
            if (component is Transform) return Task.FromResult(ToolResult.Error("a Transform cannot be removed"));
            var typeName = component.GetType().Name;
            Undo.DestroyObjectImmediate(component);
            SceneDirty.Mark(go);
            return Task.FromResult(ToolResult.Ok($"Removed {typeName} from {ObjectResolver.Describe(go)}."));
        }
    }

    public sealed class SetPropertiesTool : AgentTool
    {
        public override string Name => "set_properties";
        public override string Description =>
            "Sets fields of a component, a material or another asset through Unity's serialization (undoable). " +
            "Field names are the ones inspect_object lists (e.g. 'm_Mass' or just 'mass', 'm_Color'); public C# properties work too. " +
            "Values: numbers, booleans, strings, enums by name, vectors as [x,y,z], colors as [r,g,b,a] or '#RRGGBB', " +
            "object references as an asset path ('Assets/Materials/Red.mat') or a scene object path/#id, lists as arrays. " +
            "For a material give its asset path as target (or component 'Material' on a renderer) and shader property names like '_BaseColor', '_Smoothness'.";
        public override JObject InputSchema => Schema(
            ("target", Str("Object path or #id, or an asset path."), true),
            ("component", Str("Component type on the object, 'GameObject', or 'Material' for the renderer's material. Not needed for assets."), false),
            ("properties", Obj("Field names and values."), true));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var target = input.Value<string>("target");
            var props = (JObject)input["properties"];
            var componentName = input.Value<string>("component");

            Object subject;
            if (target.StartsWith("Assets/") || target.StartsWith("Packages/"))
            {
                subject = AssetHelpers.Load(target, componentName);
                if (subject == null) return Task.FromResult(ToolResult.Error($"no asset at '{target}'"));
            }
            else
            {
                var go = ObjectResolver.Find(target, out var error);
                if (go == null) return Task.FromResult(ToolResult.Error(error));
                if (string.Equals(componentName, "GameObject", StringComparison.OrdinalIgnoreCase)) subject = go;
                else if (string.Equals(componentName, "Material", StringComparison.OrdinalIgnoreCase))
                {
                    var renderer = go.GetComponent<Renderer>();
                    if (renderer == null || renderer.sharedMaterial == null) return Task.FromResult(ToolResult.Error($"{go.name} has no renderer material"));
                    subject = renderer.sharedMaterial;
                }
                else
                {
                    if (string.IsNullOrEmpty(componentName)) return Task.FromResult(ToolResult.Error("say which component (e.g. 'Light', 'Rigidbody', 'Transform')"));
                    subject = TypeResolver.FindComponent(go, componentName, out error);
                    if (subject == null) return Task.FromResult(ToolResult.Error(error));
                }
                SceneDirty.Mark(go);
            }

            List<string> lines;
            bool failed;
            if (subject is Material material) lines = MaterialProperties.Apply(material, props, out failed);
            else lines = PropertyWriter.Apply(subject, props, out failed);
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(subject))) EditorUtility.SetDirty(subject);

            var text = $"{subject.name} ({subject.GetType().Name}):\n" + string.Join("\n", lines);
            return Task.FromResult(new ToolResult { Text = text, IsError = failed && lines.All(l => l.Contains("FAILED")) });
        }
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class MaterialProperties
    {
        static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "color", new[] { "_BaseColor", "_Color" } },
            { "basecolor", new[] { "_BaseColor", "_Color" } },
            { "texture", new[] { "_BaseMap", "_MainTex" } },
            { "basemap", new[] { "_BaseMap", "_MainTex" } },
            { "maintex", new[] { "_BaseMap", "_MainTex" } },
            { "smoothness", new[] { "_Smoothness", "_Glossiness" } },
            { "metallic", new[] { "_Metallic" } },
            { "emission", new[] { "_EmissionColor" } },
            { "normalmap", new[] { "_BumpMap" } },
        };

        public static List<string> Apply(Material m, JObject props, out bool anyFailed)
        {
            anyFailed = false;
            var lines = new List<string>();
            Undo.RecordObject(m, "AI Agent: edit material " + m.name);
            foreach (var p in props.Properties())
            {
                if (p.Name == "shader")
                {
                    var shader = Shader.Find(p.Value.ToString());
                    if (shader == null) { lines.Add($"shader: FAILED (no shader '{p.Value}')"); anyFailed = true; }
                    else { m.shader = shader; lines.Add("shader = " + shader.name); }
                    continue;
                }
                if (p.Name == "renderQueue") { m.renderQueue = p.Value.Value<int>(); lines.Add("renderQueue = " + m.renderQueue); continue; }

                var name = Resolve(m, p.Name);
                if (name == null)
                {
                    lines.Add($"{p.Name}: FAILED (shader {m.shader.name} has no such property; it has {string.Join(", ", PropertyNames(m).Take(25))})");
                    anyFailed = true;
                    continue;
                }
                var shaderIndex = m.shader.FindPropertyIndex(name);
                var kind = m.shader.GetPropertyType(shaderIndex);
                string error = null;
                switch (kind)
                {
                    case ShaderPropertyType.Color:
                        if (ValueParser.TryColor(p.Value, out var c, out error))
                        {
                            m.SetColor(name, c);
                            if (name == "_EmissionColor") { m.EnableKeyword("_EMISSION"); m.globalIlluminationFlags = UnityCompat.RealtimeEmission; }
                        }
                        break;
                    case ShaderPropertyType.Vector:
                        if (ValueParser.TryVector(p.Value, 4, out var v, out error)) m.SetVector(name, v);
                        break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        m.SetFloat(name, p.Value.Value<float>());
                        break;
                    case ShaderPropertyType.Int:
                        m.SetInteger(name, p.Value.Value<int>());
                        break;
                    case ShaderPropertyType.Texture:
                        var path = p.Value.ToString();
                        var texture = string.IsNullOrEmpty(path) || path == "null" ? null : AssetDatabase.LoadAssetAtPath<Texture>(path);
                        if (texture == null && !(string.IsNullOrEmpty(path) || path == "null")) error = $"no texture at '{path}'";
                        else m.SetTexture(name, texture);
                        break;
                }
                if (error != null) { lines.Add($"{p.Name}: FAILED ({error})"); anyFailed = true; }
                else lines.Add($"{name} = {p.Value.ToString(Newtonsoft.Json.Formatting.None)}");
            }
            EditorUtility.SetDirty(m);
            return lines;
        }

        static string Resolve(Material m, string name)
        {
            if (m.HasProperty(name)) return name;
            if (m.HasProperty("_" + name)) return "_" + name;
            if (Aliases.TryGetValue(name.TrimStart('_'), out var options))
                return options.FirstOrDefault(m.HasProperty);
            return PropertyNames(m).FirstOrDefault(n => string.Equals(n.TrimStart('_'), name.TrimStart('_'), StringComparison.OrdinalIgnoreCase));
        }

        static IEnumerable<string> PropertyNames(Material m)
        {
            for (int i = 0; i < m.shader.GetPropertyCount(); i++) yield return m.shader.GetPropertyName(i);
        }
    }
}
