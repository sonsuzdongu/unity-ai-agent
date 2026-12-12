using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Tripo;
using Sonsuzdongu.AIAgent.Sandbox;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>New textures on an existing model with Tripo Studio: the mesh and its UVs stay, the surface is painted anew.</summary>
    public sealed class RetextureModelTool : AgentTool
    {
        public override string Name => "retexture_model";
        public override string Description =>
            "Paints new textures on an existing 3D model with Tripo Studio (the user's plan credits; the user is always asked), from a text " +
            "description or a reference picture. The mesh and its UVs stay; a textured copy is imported under Assets/AIAgent/Generated " +
            "and is not placed. Use it for hand-made or kit models that need a surface, or to restyle a generated one (e.g. 'weathered " +
            "bronze with green patina', 'hand-painted stylized wood'). Needs a Tripo Studio sign-in (Preferences › AI Agent › MCP servers).";
        public override JObject InputSchema => Schema(
            ("model", Str("The model: an asset path (.glb, .fbx, .obj) or a scene object made from one."), true),
            ("prompt", Str("The new surface, in English: materials, colors, wear, style. Not needed with image."), false),
            ("image", Str("Reference picture instead of a prompt: 'chat', 'chat:2', a project path or an https URL."), false),
            ("quality", OneOf("Texture size: standard 2K (≈ 10 credits), detailed 4K (≈ 20), extreme 8K (≈ 30). Default standard.", "standard", "detailed", "extreme"), false),
            ("name", Str("Asset name. Default: the model's name + ' Retextured'."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;

        static int Credits(JObject input)
        {
            switch (input.Value<string>("quality"))
            {
                case "detailed": return 20;
                case "extreme": return 30;
                default: return 10;
            }
        }

        public override string ApproveLabelFor(JObject input) => $"Retexture on Tripo Studio (≈ {Credits(input)} credits)";
        public override string Summarize(JObject input) =>
            $"{Path.GetFileNameWithoutExtension(input.Value<string>("model") ?? "")}: " +
            (input.Value<string>("prompt") is string p && p.Length > 0 ? $"“{Short(p, 60)}”" : "from image " + input.Value<string>("image")) +
            $" · {input.Value<string>("quality") ?? "standard"} · ≈ {Credits(input)} Tripo Studio credits";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (!TripoStudio.Ready)
                return ToolResult.Error("Retexturing runs on Tripo Studio: the user can sign in under Preferences › AI Agent › MCP servers (Sign in with Tripo).");
            var source = ResolveModel(input.Value<string>("model"), out var error);
            if (source == null) return ToolResult.Error(error);
            if (!SandboxPolicy.CheckReadablePath(source, out var fullPath, out error)) return ToolResult.Error(error);
            var prompt = input.Value<string>("prompt")?.Trim();
            var image = input.Value<string>("image")?.Trim();
            if (string.IsNullOrEmpty(prompt) && string.IsNullOrEmpty(image)) return ToolResult.Error("Give a prompt or an image.");
            var quality = input.Value<string>("quality") ?? "standard";
            var name = input.Value<string>("name") ?? Path.GetFileNameWithoutExtension(source) + " Retextured";
            var ct = context.Cancellation;
            try
            {
                var modelId = await TripoStudio.ModelFor(source, fullPath, context.Report, ct);
                string imageKey = null;
                if (!string.IsNullOrEmpty(image))
                {
                    byte[] bytes;
                    string type;
                    if (image.StartsWith("http://") || image.StartsWith("https://"))
                    {
                        bytes = await TripoStudio.Download(image, ct);
                        type = ImageData.Sniff(bytes);
                    }
                    else
                    {
                        var (url, imageError) = Generate3DModelTool.ResolveImage(image);
                        if (url == null) return ToolResult.Error(imageError);
                        bytes = Convert.FromBase64String(url.Substring(url.IndexOf(',') + 1));
                        type = ImageData.Sniff(bytes);
                    }
                    if (type == null || type == "image/gif") return ToolResult.Error("The reference must be a PNG, JPEG or WebP picture.");
                    context.Report("Uploading the reference to Tripo Studio");
                    imageKey = await TripoStudio.UploadImage(bytes, type, ct);
                }
                var textured = await TripoStudio.Texture(modelId, prompt, imageKey, quality, context.Report, ct);
                bool gltfast = UnityCompat.HasAssembly("glTFast.Editor");
                var (modelBytes, fileName) = await TripoStudio.Export(textured, gltfast ? "glb" : "fbx", context.Report, ct);
                var preview = await TripoStudio.Preview(textured, ct);

                var folder = GeneratedAssets.NewFolder(name);
                var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
                if (extension != ".glb" && extension != ".fbx") extension = gltfast ? ".glb" : ".fbx";
                var clean = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
                var path = $"{folder}/{(clean.Length > 0 ? clean : "Model")}{extension}";
                File.WriteAllBytes(path, modelBytes);
                var previewType = preview == null ? null : ImageData.Sniff(preview);
                if (previewType == "image/png" || previewType == "image/jpeg")
                    File.WriteAllBytes($"{folder}/preview{(previewType == "image/png" ? ".png" : ".jpg")}", preview);
                File.WriteAllText($"{folder}/info.json", new JObject
                {
                    ["name"] = name,
                    ["kind"] = "retextured model",
                    ["source"] = "Tripo Studio tripo_texture_model",
                    ["model"] = source,
                    ["prompt"] = prompt,
                    ["image"] = string.IsNullOrEmpty(image) ? null : image.StartsWith("chat") ? "image attached in the chat" : image,
                    ["tripo_model_id"] = textured,
                    ["tripo_credits"] = Credits(input),
                    ["created"] = DateTime.Now.ToString("s"),
                }.ToString());
                AssetDatabase.Refresh();
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

                var text = new StringBuilder($"Retextured on Tripo Studio (model {textured}, {quality} textures).\nModel asset: {path}\n");
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset != null)
                {
                    var temp = (GameObject)Object.Instantiate(asset);
                    temp.hideFlags = HideFlags.HideAndDontSave;
                    var bounds = GeneratedAssets.RendererBounds(temp);
                    Object.DestroyImmediate(temp);
                    if (bounds.HasValue) text.AppendLine($"Size: {ValueParser.Format(bounds.Value.size)} m (Tripo Studio may have normalized the size; match it to {Path.GetFileName(source)} when placing).");
                }
                else text.AppendLine("Unity has not imported the file yet.");
                text.AppendLine($"≈ {Credits(input)} Tripo Studio credits from the user's plan (reference rates).");
                text.Append($"Not placed: look at the preview, then ask the user; place it with create_object(prefab: \"{path}\", ground: true) or swap it in for the old model.");
                var result = ToolResult.Ok(text.ToString());
                result.TripoCredits = Credits(input);
                if (previewType != null) result.Images.Add((previewType, Convert.ToBase64String(preview)));
                return result;
            }
            catch (TripoException e) { return ToolResult.Error(e.Message); }
        }

        static string ResolveModel(string model, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(model)) { error = "Give the model."; return null; }
            model = model.Trim();
            if (model.StartsWith("Assets/") && AssetDatabase.LoadMainAssetAtPath(model) != null) return model;
            var go = ObjectResolver.Find(model, out error);
            if (go == null) return null;
            var asset = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
            var path = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            if (string.IsNullOrEmpty(path)) { error = $"{ObjectResolver.Describe(go)} is not made from a model asset; give the model's path."; return null; }
            return path;
        }
    }
}
