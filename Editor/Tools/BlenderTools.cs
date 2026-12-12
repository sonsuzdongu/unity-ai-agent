using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Mcp;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Moving models between Unity and Blender through the Blender MCP server (its execute_blender_code tool).</summary>
    static class BlenderBridge
    {
        public const string CodeTool = "execute_blender_code";
        public const string Folder = "Assets/AIAgent/Blender";

        /// <summary>Python that every script starts with: a window context for operators (code runs from a timer).</summary>
        public const string Prelude = @"
import bpy, os, json
def _ctx():
    wm = bpy.context.window_manager
    win = wm.windows[0] if wm and wm.windows else None
    if win is None:
        return {}
    area = next((a for a in win.screen.areas if a.type == 'VIEW_3D'), win.screen.areas[0])
    region = next((r for r in area.regions if r.type == 'WINDOW'), area.regions[0])
    return dict(window=win, screen=win.screen, area=area, region=region)
";

        public static async Task<(JObject json, ToolResult error)> Run(string code, CancellationToken ct)
        {
            var server = McpHub.WithTool(CodeTool);
            if (server == null)
            {
                if (McpHub.HasEnabled) await McpHub.EnsureStarted(ct);
                server = McpHub.WithTool(CodeTool);
            }
            if (server == null)
                return (null, ToolResult.Error("Blender is not connected. In Preferences › AI Agent › MCP servers add 'Blender MCP' (needs uv), open Blender " +
                                               "with the Blender MCP add-on and press its 'Connect to MCP server' button, then try again."));
            var result = await McpHub.Call(server.Config.Name, CodeTool, new JObject { ["code"] = code }, TimeSpan.FromMinutes(5), ct);
            if (result.IsError) return (null, ToolResult.Error("Blender: " + result.Text));
            // The script prints one JSON line last.
            var line = result.Text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("{") && l.EndsWith("}"));
            if (line == null) return (null, ToolResult.Error("Blender did not report a result: " + result.Text));
            try { return (JObject.Parse(line), null); }
            catch (JsonException) { return (null, ToolResult.Error("Blender sent: " + result.Text)); }
        }

        public static string Py(string s) => JsonConvert.ToString(s ?? ""); // a safe Python string literal
    }

    public sealed class BlenderOpenModelTool : AgentTool
    {
        public override string Name => "blender_open_model";
        public override string Description =>
            "Opens a model from the Unity project in Blender (through the Blender MCP server) so it can be fixed or reworked there: " +
            "it is imported into its own collection, selected and framed. Then work on it with the Blender server's tools (" +
            "blender__execute_blender_code, blender__look, blender__get_scene_info) and bring the result back with blender_export_to_unity. " +
            "Typical uses: fix scale, pivot and facing, decimate or remesh, UV unwrap, merge parts, bake AO, add a rig.";
        public override JObject InputSchema => Schema(
            ("model", Str("Model asset in the project: .glb, .gltf, .fbx or .obj."), true),
            ("clear_scene", Bool("Hide every other object first (they are kept). Default false."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabel => "Open in Blender";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var model = input.Value<string>("model")?.Trim() ?? "";
            if (!Sandbox.SandboxPolicy.CheckReadablePath(model, out var full, out var error) || !File.Exists(full)) return ToolResult.Error(error ?? $"No file at {model}.");
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!new[] { ".glb", ".gltf", ".fbx", ".obj" }.Contains(ext)) return ToolResult.Error("Blender can open .glb, .gltf, .fbx or .obj here.");
            var name = Path.GetFileNameWithoutExtension(full);
            var code = BlenderBridge.Prelude + $@"
path = {BlenderBridge.Py(Path.GetFullPath(full))}
name = {BlenderBridge.Py(name)}
before = set(bpy.data.objects)
col = bpy.data.collections.new(name)
bpy.context.scene.collection.children.link(col)
layer = bpy.context.view_layer.layer_collection.children[col.name]
bpy.context.view_layer.active_layer_collection = layer
if {(input.Value<bool?>("clear_scene") == true ? "True" : "False")}:
    for o in bpy.context.scene.objects:
        o.hide_set(True)
with bpy.context.temp_override(**_ctx()):
    ext = os.path.splitext(path)[1].lower()
    if ext in ('.glb', '.gltf'):
        bpy.ops.import_scene.gltf(filepath=path)
    elif ext == '.fbx':
        bpy.ops.import_scene.fbx(filepath=path)
    else:
        bpy.ops.wm.obj_import(filepath=path)
    new = [o for o in bpy.data.objects if o not in before]
    for o in new:
        for c in list(o.users_collection):
            if c != col:
                c.objects.unlink(o)
        if o.name not in col.objects:
            col.objects.link(o)
    bpy.ops.object.select_all(action='DESELECT')
    for o in new:
        o.hide_set(False)
        o.select_set(True)
    if new:
        bpy.context.view_layer.objects.active = new[0]
        try:
            bpy.ops.view3d.view_selected()
        except Exception:
            pass
dims = {{}}
for o in new:
    if o.type == 'MESH':
        dims[o.name] = [round(v, 3) for v in o.dimensions]
print(json.dumps({{'collection': col.name, 'objects': [o.name for o in new], 'types': sorted(set(o.type for o in new)), 'mesh_dimensions': dims}}))
";
            context.Report("Opening it in Blender");
            var (json, failed) = await BlenderBridge.Run(code, context.Cancellation);
            if (failed != null) return failed;
            var objects = json["objects"]?.Values<string>().ToList() ?? new System.Collections.Generic.List<string>();
            return ToolResult.Ok($"Opened {model} in Blender as collection '{json.Value<string>("collection")}': {objects.Count} objects ({string.Join(", ", objects.Take(12))}{(objects.Count > 12 ? ", …" : "")}); " +
                                 $"types {string.Join(", ", json["types"]?.Values<string>() ?? Enumerable.Empty<string>())}; mesh sizes (m) {json["mesh_dimensions"]?.ToString(Formatting.None)}. " +
                                 "They are selected. Work on them with blender__execute_blender_code (look with blender__look), then blender_export_to_unity.");
        }
    }

    public sealed class BlenderExportToUnityTool : AgentTool
    {
        public override string Name => "blender_export_to_unity";
        public override string Description =>
            "Exports objects from Blender (through the Blender MCP server) into the Unity project and imports them. By default a GLB " +
            "(textures kept) for static models and an FBX for rigged ones (meters, Y up, -Z forward, modifiers applied, textures " +
            "embedded, extracted and put on a URP/Standard material). Files land in Assets/AIAgent/Blender/<name>/. " +
            "Then place it with create_object(prefab: <model asset>), or use it like any other model (rig_character, swap_character_model…).";
        public override JObject InputSchema => Schema(
            ("objects", Str("What to export: 'selected' (default), a collection name, or object names separated by commas."), false),
            ("name", Str("Asset name, e.g. 'Market Stall'."), true),
            ("format", OneOf("auto (default: fbx when there is an armature, else glb), fbx or glb.", "auto", "fbx", "glb"), false),
            ("animation", Bool("Include animation (actions). Default false."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabel => "Bring into Unity";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var name = (input.Value<string>("name") ?? "Blender Model").Trim();
            var clean = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            if (clean.Length == 0) clean = "Blender Model";
            var slug = new string(clean.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            var folder = $"{BlenderBridge.Folder}/{slug}";
            AssetHelpers.EnsureFolder(folder);
            var format = input.Value<string>("format") ?? "auto";
            var stem = $"{folder}/{clean}";
            var what = (input.Value<string>("objects") ?? "selected").Trim();
            bool anim = input.Value<bool?>("animation") ?? false;

            var code = BlenderBridge.Prelude + $@"
what = {BlenderBridge.Py(what)}
stem = {BlenderBridge.Py(Path.GetFullPath(stem))}
fmt = {BlenderBridge.Py(format)}
def _export():
    if what.lower() == 'selected':
        objs = [o for o in bpy.context.selected_objects]
    elif what in bpy.data.collections:
        objs = list(bpy.data.collections[what].all_objects)
    else:
        names = [n.strip() for n in what.split(',') if n.strip()]
        missing = [n for n in names if n not in bpy.data.objects]
        if missing:
            return {{'error': 'not found: ' + ', '.join(missing)}}
        objs = [bpy.data.objects[n] for n in names]
    extra = []
    for o in objs:
        extra += list(o.children_recursive)
    objs = list(dict.fromkeys(objs + extra))
    if not objs:
        return {{'error': 'nothing to export (select objects in Blender or name them)'}}
    use_fbx = fmt == 'fbx' or (fmt == 'auto' and any(o.type == 'ARMATURE' for o in objs))
    path = stem + ('.fbx' if use_fbx else '.glb')
    with bpy.context.temp_override(**_ctx()):
        bpy.ops.object.select_all(action='DESELECT')
        for o in objs:
            o.hide_set(False)
            o.select_set(True)
        bpy.context.view_layer.objects.active = objs[0]
        if path.endswith('.fbx'):
            bpy.ops.export_scene.fbx(filepath=path, use_selection=True, object_types={{'MESH', 'ARMATURE', 'EMPTY'}},
                apply_unit_scale=True, apply_scale_options='FBX_SCALE_UNITS', axis_forward='-Z', axis_up='Y',
                use_mesh_modifiers=True, mesh_smooth_type='FACE', add_leaf_bones=False, bake_anim={(anim ? "True" : "False")},
                path_mode='COPY', embed_textures=True)
        else:
            bpy.ops.export_scene.gltf(filepath=path, use_selection=True, export_format='GLB', export_apply=True,
                export_yup=True, export_animations={(anim ? "True" : "False")})
    tris = 0
    for o in objs:
        if o.type == 'MESH':
            tris += sum(len(p.vertices) - 2 for p in o.data.polygons)
    return {{'objects': [o.name for o in objs], 'triangles': tris, 'size': os.path.getsize(path), 'path': path}}
print(json.dumps(_export()))
";
            context.Report("Exporting from Blender");
            var (json, failed) = await BlenderBridge.Run(code, context.Cancellation);
            if (failed != null) return failed;
            if (json["error"] != null) return ToolResult.Error("Blender: " + json.Value<string>("error"));
            var exported = json.Value<string>("path") ?? "";
            var path = $"{folder}/{Path.GetFileName(exported)}";
            if (!File.Exists(path)) return ToolResult.Error("Blender reported an export but the file is not there: " + path);
            format = Path.GetExtension(path).TrimStart('.');

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            string materialNote = null;
            if (format == "fbx" && AssetImporter.GetAtPath(path) is ModelImporter importer) materialNote = FbxTextures(importer, path, folder);
            var objects = json["objects"]?.Values<string>().ToList() ?? new System.Collections.Generic.List<string>();
            var text = new StringBuilder();
            text.AppendLine($"Exported {objects.Count} objects from Blender ({string.Join(", ", objects.Take(10))}{(objects.Count > 10 ? ", …" : "")}), {json.Value<long?>("triangles") ?? 0:N0} triangles.");
            text.AppendLine($"Model asset: {path}");
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var height = HumanoidModels.Height(asset);
            if (height != null) text.AppendLine($"Height in Unity {height.Value:0.00} m.");
            if (materialNote != null) text.AppendLine(materialNote);
            text.Append("Not in the scene yet: place it with create_object(prefab: \"" + path + "\", ground: true).");
            return ToolResult.Ok(text.ToString());
        }

        /// <summary>
        /// FBX from Blender carries its textures inside; Unity's embedded materials often do not find them again (images from a
        /// GLB have no file extension). Extract them, name them by their content, and build a material that uses them.
        /// </summary>
        static string FbxTextures(ModelImporter importer, string path, string folder)
        {
            var textures = $"{folder}/Textures";
            Directory.CreateDirectory(textures);
            if (!importer.ExtractTextures(textures))
            {
                if (!Directory.EnumerateFileSystemEntries(textures).Any()) Directory.Delete(textures);
                return null;
            }
            foreach (var file in Directory.GetFiles(textures).Where(f => !f.EndsWith(".meta") && Path.GetExtension(f).Length == 0))
            {
                var type = ImageData.Sniff(File.ReadAllBytes(file));
                var ext = type == "image/png" ? ".png" : type == "image/jpeg" ? ".jpg" : null;
                if (ext == null) continue;
                if (File.Exists(file + ".meta")) File.Delete(file + ".meta");
                File.Move(file, file + ext);
            }
            AssetDatabase.Refresh();
            var files = Directory.GetFiles(textures).Where(f => !f.EndsWith(".meta")).Select(f => f.Replace('\\', '/')).ToList();
            bool Is(string f, params string[] words) => words.Any(w => Path.GetFileName(f).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            var normal = files.FirstOrDefault(f => Is(f, "normal", "_nor", "nrm"));
            var color = files.FirstOrDefault(f => f != normal && Is(f, "color", "diffuse", "albedo", "base", "diff")) ?? files.FirstOrDefault(f => f != normal && !Is(f, "rough", "metal", "occlusion", "_ao", "height", "disp"));
            if (normal != null && AssetImporter.GetAtPath(normal) is TextureImporter n && n.textureType != TextureImporterType.NormalMap)
            {
                n.textureType = TextureImporterType.NormalMap;
                n.SaveAndReimport();
            }
            var materials = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().ToList();
            if (color == null || materials.Count == 0) return "Textures extracted to " + textures + ".";
            if (materials.Count > 1)
                return $"Textures extracted to {textures}; the model has {materials.Count} materials, so assign them by hand or with set_material.";
            var material = PbrMaterials.Build($"{folder}/{Path.GetFileNameWithoutExtension(path)}.mat", color, normal, null, null, Vector2.one);
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(materials[0]), material);
            importer.SaveAndReimport();
            return $"Material {AssetDatabase.GetAssetPath(material)} with {Path.GetFileName(color)}{(normal != null ? " and " + Path.GetFileName(normal) : "")}.";
        }
    }
}