using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Fal;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Images on fal.ai: tiling PBR materials (Patina), skyboxes, icons and other pictures (Nano Banana 3).</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class GenerateImageTool : AgentTool
    {
        const string ImageEndpoint = "google/nano-banana-3";
        const string EditEndpoint = "google/nano-banana-3/edit";
        const string MaterialEndpoint = "fal-ai/patina/material";
        static readonly string[] Kinds = { "texture", "skybox", "icon", "image", "views", "upscale" };

        public override string Name => "generate_image";
        public override string Description =>
            "Makes images with fal.ai and imports them ready to use (the user is always asked; the price is on the button):\n" +
            "- texture: a seamlessly tiling PBR material (base color, normal, metallic/smoothness, height) from a description, e.g. " +
            "'mossy cobblestone street, wet'; makes a material (URP Lit or Standard) and can put it on objects (apply_to). ≈ $0.09 at 1024 px.\n" +
            "- skybox: a 360° panorama sky/surroundings, set as the scene's skybox (Skybox/Panoramic). ≈ $0.15.\n" +
            "- icon: a game icon or sprite on a transparent background (items, abilities, UI), imported as a Sprite. ≈ $0.05.\n" +
            "- image: any other picture (concept art, UI background, loading screen, store art, a reference view for generate_3d_model; " +
            "for a character that will be rigged: full body, front view, face toward the camera, T-pose, plain background); " +
            "with reference images it edits or keeps their style and subject (e.g. 'the same character seen from the left'). ≈ $0.05–0.15.\n" +
            "- views: front, left, back and right views of the object in one reference picture, for generate_3d_model(views: …): on " +
            "Tripo Studio (plan credits) or fal.ai (three edits, ≈ $0.15), as the user chose for images in Preferences.\n" +
            "- upscale: a bigger, sharper copy of one reference picture (Tripo Studio, ≈ 10 credits).\n" +
            "Write prompts in English. Look for free assets first (the project, Asset Store library, Poly Haven-style CC0 packs).";
        public override JObject InputSchema => Schema(
            ("kind", OneOf("What to make.", Kinds), true),
            ("prompt", Str("What it shows, in English: subject, material or scene, style, colors, lighting. For views and upscale: a short note on the subject."), true),
            ("name", Str("Asset name, e.g. 'Cobblestone' or 'Sword Icon'."), false),
            ("reference", Arr(new JObject { ["type"] = "string" }, "image (and icon): up to 4 reference images to edit or follow; views and upscale: the one picture ('chat', 'chat:2', a project path or an https URL)."), false),
            ("aspect", OneOf("image: aspect ratio. Default 1:1.", "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "21:9"), false),
            ("resolution", OneOf("image/skybox: 1K, 2K or 4K. Defaults: image 2K, skybox 4K, icon 1K.", "1K", "2K", "4K"), false),
            ("size", OneOf("texture: pixels per side. Default 1024.", "512", "1024", "2048"), false),
            ("tiling", Num("texture: how many times it repeats on the material (both axes). Default 1."), false),
            ("apply_to", Arr(new JObject { ["type"] = "string" }, "texture: objects (path or #id) that get the new material."), false),
            ("set_skybox", Bool("skybox: make it the scene's skybox now. Default true."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;

        static double Estimate(JObject input)
        {
            var kind = input.Value<string>("kind");
            if (kind == "texture")
            {
                var side = int.TryParse(input.Value<string>("size"), out var s) ? s : 1024;
                var mp = side * side / 1_000_000.0;
                return 0.01 + 0.02 * mp + 0.01 * mp * 5;
            }
            var resolution = input.Value<string>("resolution") ?? (kind == "skybox" ? "4K" : kind == "icon" ? "1K" : "2K");
            return resolution == "4K" ? 0.15 : resolution == "2K" ? 0.08 : 0.05;
        }

        /// <summary>views on Tripo Studio when the user chose it for images; upscale always there.</summary>
        static bool OnTripo(JObject input)
        {
            var kind = input.Value<string>("kind");
            return kind == "upscale" || kind == "views" && ServiceRoutes.Uses(ServiceRoutes.Job.Image, ServiceRoutes.TripoStudio);
        }

        static string Cost(JObject input)
        {
            if (OnTripo(input)) return input.Value<string>("kind") == "upscale" ? "≈ 10 Tripo Studio credits" : "Tripo Studio credits";
            return input.Value<string>("kind") == "views" ? "≈ $0.15" : $"≈ ${Estimate(input):0.00}";
        }

        public override string ApproveLabelFor(JObject input) => OnTripo(input) ? $"Generate on Tripo Studio ({Cost(input)})" : $"Generate ({Cost(input)})";
        public override string Summarize(JObject input) => $"{input.Value<string>("kind")}: “{Short(input.Value<string>("prompt"), 60)}” · {Cost(input)}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var kind = input.Value<string>("kind");
            var prompt = input.Value<string>("prompt")?.Trim() ?? "";
            if (!Kinds.Contains(kind) || prompt.Length == 0) return ToolResult.Error("Give kind and prompt.");
            var name = input.Value<string>("name") ?? Title(prompt);
            if (kind == "views" || kind == "upscale")
            {
                var source = (input["reference"] as JArray)?.Select(t => t.ToString()).FirstOrDefault(t => t.Length > 0);
                if (source == null) return ToolResult.Error($"{kind} needs one reference picture.");
                if (OnTripo(input)) return await TripoImages(kind, source, name, context);
                if (kind == "upscale") return ToolResult.Error("Upscaling runs on Tripo Studio: the user can sign in under Preferences › AI Agent › MCP servers.");
            }
            var key = AgentSettings.GetApiKey(AgentSettings.FalProvider);
            if (string.IsNullOrEmpty(key))
                return ToolResult.Error("Pictures from text are made on fal.ai (Tripo Studio does not make them): the user can add a fal.ai key in Preferences › AI Agent (or set FAL_KEY).");
            try
            {
                if (kind == "views") return await FalViews(input, key, prompt, name, context);
                switch (kind)
                {
                    case "texture": return await Texture(input, key, prompt, name, context);
                    case "skybox": return await Picture(input, key, prompt, name, kind, context);
                    default: return await Picture(input, key, prompt, name, kind, context);
                }
            }
            catch (FalException e) { return ToolResult.Error(e.Message); }
        }

        // ── Views and upscaling ─────────────────────────────────────────────────────────────

        static readonly string[] ViewNames = { "front", "left", "back", "right" };

        /// <summary>Views (four sides) or an upscale on Tripo Studio; the pictures land in one folder.</summary>
        async Task<ToolResult> TripoImages(string kind, string source, string name, ToolContext context)
        {
            try
            {
                var (bytes, type, error) = await ReferenceBytes(source, context.Cancellation);
                if (bytes == null) return ToolResult.Error(error);
                context.Report("Uploading the picture to Tripo Studio");
                var key = await Providers.Tripo.TripoStudio.UploadImage(bytes, type, context.Cancellation);
                var images = kind == "views"
                    ? await Providers.Tripo.TripoStudio.Images("tripo_generate_multiview_images", new JObject { ["image_key"] = key }, context.Report, context.Cancellation)
                    : await Providers.Tripo.TripoStudio.Images("tripo_upscale_image", new JObject { ["resource_key"] = key }, context.Report, context.Cancellation);
                if (images.Count == 0) return ToolResult.Error("Tripo Studio finished without pictures.");
                var folder = GeneratedAssets.NewFolder(name + (kind == "views" ? " Views" : " Upscaled"));
                var saved = new List<(string view, string path, byte[] bytes, string type)>();
                int n = 0;
                foreach (var (data, view) in images)
                {
                    var mediaType = ImageData.Sniff(data);
                    var extension = mediaType == "image/png" ? ".png" : mediaType == "image/jpeg" ? ".jpg" : mediaType == "image/webp" ? ".webp" : ".img";
                    var label = kind == "views" ? (string.IsNullOrEmpty(view) ? "view" + (++n) : view) : FileName(name);
                    var path = $"{folder}/{label}{extension}";
                    File.WriteAllBytes(path, data);
                    saved.Add((label, path, data, mediaType));
                }
                File.WriteAllText($"{folder}/info.json", new JObject
                {
                    ["name"] = name, ["kind"] = kind, ["source"] = "Tripo Studio " + (kind == "views" ? "tripo_generate_multiview_images" : "tripo_upscale_image"),
                    ["reference"] = source.StartsWith("chat") ? "image attached in the chat" : source, ["created"] = DateTime.Now.ToString("s"),
                }.ToString());
                AssetDatabase.Refresh();
                var sb = new StringBuilder();
                sb.AppendLine(kind == "views" ? $"Views from Tripo Studio in {folder}:" : $"Upscaled on Tripo Studio:");
                foreach (var item in saved) sb.AppendLine($"- {item.view}: {item.path}{(item.type == "image/webp" ? " (WebP: Unity does not show it as a texture, but generate_3d_model reads it)" : "")}");
                if (kind == "views")
                {
                    var views = saved.Where(v => ViewNames.Contains(v.view)).ToDictionary(v => v.view, v => v.path);
                    sb.AppendLine("Use them: generate_3d_model(views: " + new JObject(views.Select(v => new JProperty(v.Key, v.Value))).ToString(Newtonsoft.Json.Formatting.None) + "). Look at them first: the sides must match.");
                }
                var result = ToolResult.Ok(sb.ToString().TrimEnd() + (kind == "upscale" ? "\n≈ 10 Tripo Studio credits." : "\nTripo Studio credits from the user's plan (Studio shows the charge)."));
                if (kind == "upscale") result.TripoCredits = 10;
                foreach (var item in saved.Take(4))
                    if (item.type != null) result.Images.Add((item.type, Convert.ToBase64String(item.bytes)));
                return result;
            }
            catch (Providers.Tripo.TripoException e) { return ToolResult.Error(e.Message); }
        }

        /// <summary>Views on fal.ai: the reference is the front; three edits make the other sides.</summary>
        async Task<ToolResult> FalViews(JObject input, string key, string prompt, string name, ToolContext context)
        {
            var source = (input["reference"] as JArray).Select(t => t.ToString()).First(t => t.Length > 0);
            var (url, error) = Generate3DModelTool.ResolveImage(source);
            if (url == null) return ToolResult.Error(error);
            var (frontBytes, frontType, frontError) = await ReferenceBytes(source, context.Cancellation);
            if (frontBytes == null) return ToolResult.Error(frontError);
            var folder = GeneratedAssets.NewFolder(name + " Views");
            var paths = new Dictionary<string, string>();
            var result = new ToolResult();
            double cost = 0;
            var frontPath = $"{folder}/front{(frontType == "image/jpeg" ? ".jpg" : frontType == "image/webp" ? ".webp" : ".png")}";
            File.WriteAllBytes(frontPath, frontBytes);
            paths["front"] = frontPath;
            foreach (var side in new[] { "left", "back", "right" })
            {
                context.Report($"Drawing the {side} view on fal.ai");
                var body = new JObject
                {
                    ["prompt"] = $"The same {prompt} seen exactly from the {(side == "back" ? "back" : side + " side")}, same proportions, colors and materials, " +
                                 "same lighting, orthographic-like neutral camera at the same height, centered, plain light gray background, nothing else in the picture.",
                    ["image_urls"] = new JArray(url),
                    ["num_images"] = 1,
                    ["aspect_ratio"] = "1:1",
                    ["resolution"] = "1K",
                    ["output_format"] = "png",
                    ["limit_generations"] = true,
                };
                var (output, _) = await FalClient.Run(AgentSettings.FalBaseUrl, key, EditEndpoint, body, context.Progress, context.Cancellation);
                var fileUrl = (output["images"] as JArray)?.OfType<JObject>().FirstOrDefault()?.Value<string>("url");
                if (fileUrl == null) return ToolResult.Error($"fal.ai returned no {side} view.");
                cost += output["usage"]?.Value<double?>("cost") ?? 0.05;
                var bytes = await FalClient.Download(fileUrl, context.Cancellation);
                var type = ImageData.Sniff(bytes);
                var path = $"{folder}/{side}{(type == "image/jpeg" ? ".jpg" : ".png")}";
                File.WriteAllBytes(path, bytes);
                paths[side] = path;
                if (type != null) result.Images.Add((type, Convert.ToBase64String(bytes)));
            }
            AssetDatabase.Refresh();
            result.Text = $"Views in {folder}: " + string.Join(", ", paths.Select(p => $"{p.Key} {p.Value}")) +
                          $".\nUse them: generate_3d_model(views: {new JObject(paths.Select(p => new JProperty(p.Key, p.Value))).ToString(Newtonsoft.Json.Formatting.None)}). " +
                          $"Look at them first: the sides must match.\nCost ≈ ${cost:0.00} on fal.ai.";
            result.CostUsd = cost;
            return result;
        }

        /// <summary>A reference picture's bytes: chat, project file or URL.</summary>
        static async Task<(byte[] bytes, string mediaType, string error)> ReferenceBytes(string reference, System.Threading.CancellationToken ct)
        {
            if (reference.StartsWith("https://") || reference.StartsWith("http://"))
            {
                var downloaded = await Providers.Tripo.TripoStudio.Download(reference, ct);
                var type = ImageData.Sniff(downloaded);
                return type == null || type == "image/gif" ? (null, null, "The URL is not a PNG, JPEG or WebP image.") : (downloaded, type, null);
            }
            var (url, error) = Generate3DModelTool.ResolveImage(reference);
            if (url == null) return (null, null, error);
            var bytes = Convert.FromBase64String(url.Substring(url.IndexOf(',') + 1));
            return (bytes, ImageData.Sniff(bytes), null);
        }

        // ── Pictures: skybox, icon, image ────────────────────────────────────────────────────────

        async Task<ToolResult> Picture(JObject input, string key, string prompt, string name, string kind, ToolContext context)
        {
            var references = (input["reference"] as JArray)?.Select(t => t.ToString()).Where(t => t.Length > 0).Take(4).ToList() ?? new List<string>();
            var body = new JObject { ["num_images"] = 1, ["limit_generations"] = true };
            string text = prompt;
            switch (kind)
            {
                case "skybox":
                    text = "Seamless 360-degree equirectangular panorama for a game skybox: " + prompt +
                           ". The horizon runs straight across the middle, the left and right edges join without a seam, even lighting, no people, no text, no frame.";
                    body["aspect_ratio"] = "21:9";
                    body["resolution"] = input.Value<string>("resolution") ?? "4K";
                    body["output_format"] = "jpeg";
                    break;
                case "icon":
                    text = "Game icon, centered, filling most of the frame, clean readable silhouette, no text: " + prompt;
                    body["aspect_ratio"] = "1:1";
                    body["resolution"] = input.Value<string>("resolution") ?? "1K";
                    body["background"] = "transparent";
                    body["output_format"] = "png";
                    break;
                default:
                    body["aspect_ratio"] = input.Value<string>("aspect") ?? "1:1";
                    body["resolution"] = input.Value<string>("resolution") ?? "2K";
                    body["output_format"] = "png";
                    break;
            }
            body["prompt"] = text;
            var endpoint = ImageEndpoint;
            if (references.Count > 0)
            {
                var urls = new JArray();
                foreach (var reference in references)
                {
                    var (url, error) = Generate3DModelTool.ResolveImage(reference);
                    if (url == null) return ToolResult.Error($"Reference '{reference}': {error}");
                    urls.Add(url);
                }
                body["image_urls"] = urls;
                endpoint = EditEndpoint;
            }

            context.Report($"Generating the {kind} on fal.ai");
            var (output, requestId) = await FalClient.Run(AgentSettings.FalBaseUrl, key, endpoint, body, context.Progress, context.Cancellation);
            var file = (output["images"] as JArray)?.OfType<JObject>().FirstOrDefault();
            var fileUrl = file?.Value<string>("url");
            if (fileUrl == null) return ToolResult.Error("fal.ai returned no image: " + Short(output.ToString(Newtonsoft.Json.Formatting.None), 300));
            var cost = output["usage"]?.Value<double?>("cost") ?? Estimate(input);

            context.Report("Downloading the image");
            var bytes = await FalClient.Download(fileUrl, context.Cancellation);
            var type = ImageData.Sniff(bytes);
            var extension = type == "image/jpeg" ? ".jpg" : type == "image/png" ? ".png" : null;
            if (extension == null) return ToolResult.Error("The image came back in a format Unity cannot import (" + (type ?? "unknown") + ").");
            var folder = GeneratedAssets.NewFolder(name);
            var path = $"{folder}/{FileName(name)}{extension}";
            File.WriteAllBytes(path, bytes);
            WriteInfo(folder, name, kind, prompt, endpoint, requestId, cost, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            var sb = new StringBuilder();
            sb.AppendLine($"Generated with fal.ai {endpoint}.");
            sb.AppendLine($"Image asset: {path}");
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (kind == "icon")
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = false;
                importer.SaveAndReimport();
                sb.AppendLine("Imported as a Sprite with transparency (use it in UI Image components or SpriteRenderers).");
            }
            else if (kind == "skybox")
            {
                importer.mipmapEnabled = false; // mipmaps draw a seam line on panoramas
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.maxTextureSize = 8192;
                importer.SaveAndReimport();
                var material = new Material(Shader.Find("Skybox/Panoramic"));
                material.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(path));
                material.SetFloat("_Mapping", 1f);  // latitude-longitude layout
                material.SetFloat("_ImageType", 0f); // 360°
                var materialPath = $"{folder}/{FileName(name)} Skybox.mat";
                AssetDatabase.CreateAsset(material, materialPath);
                sb.AppendLine($"Material: {materialPath}");
                if (input.Value<bool?>("set_skybox") ?? true)
                {
                    var previous = RenderSettings.skybox;
                    RenderSettings.skybox = material;
                    DynamicGI.UpdateEnvironment();
                    if (!EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
                    sb.AppendLine($"Set as the active scene's skybox (was {(previous != null ? AssetDatabase.GetAssetPath(previous) : "none")}; Lighting › Environment › Skybox Material to change it back). Save the scene to keep it.");
                }
            }
            sb.AppendLine($"Cost ≈ ${cost:0.00} on fal.ai.");
            var result = ToolResult.Ok(sb.ToString().TrimEnd());
            result.CostUsd = cost;
            var preview = Preview(bytes, 768);
            if (preview != null) result.Images.Add(("image/jpeg", Convert.ToBase64String(preview)));
            return result;
        }

        // ── Tiling PBR material ───────────────────────────────────────────────────────────────────

        async Task<ToolResult> Texture(JObject input, string key, string prompt, string name, ToolContext context)
        {
            var side = int.TryParse(input.Value<string>("size"), out var s) ? Mathf.Clamp(s, 256, 2048) : 1024;
            var body = new JObject
            {
                ["prompt"] = prompt + ", seamless tiling texture, top-down, flat even lighting",
                ["image_size"] = new JObject { ["width"] = side, ["height"] = side },
                ["tiling_mode"] = "both",
                ["output_format"] = "png",
                ["maps"] = new JArray("basecolor", "normal", "roughness", "metalness", "height"),
            };
            var reference = (input["reference"] as JArray)?.Select(t => t.ToString()).FirstOrDefault();
            if (!string.IsNullOrEmpty(reference))
            {
                var (url, error) = Generate3DModelTool.ResolveImage(reference);
                if (url == null) return ToolResult.Error($"Reference: {error}");
                body["image_url"] = url;
            }
            context.Report("Generating the tiling material on fal.ai");
            var (output, requestId) = await FalClient.Run(AgentSettings.FalBaseUrl, key, MaterialEndpoint, body, context.Progress, context.Cancellation);
            var files = (output["images"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            string Url(string map) => files.FirstOrDefault(f => f.Value<string>("map_type") == map)?.Value<string>("url");
            var baseUrl = Url("basecolor") ?? files.FirstOrDefault(f => f["map_type"] == null)?.Value<string>("url");
            if (baseUrl == null) return ToolResult.Error("fal.ai returned no texture: " + Short(output.ToString(Newtonsoft.Json.Formatting.None), 300));

            var folder = GeneratedAssets.NewFolder(name);
            var file = FileName(name);
            context.Report("Downloading the maps");
            var baseBytes = await FalClient.Download(baseUrl, context.Cancellation);
            var maps = new Dictionary<string, byte[]>();
            foreach (var map in new[] { "normal", "roughness", "metalness", "height" })
            {
                var url = Url(map);
                if (url != null) maps[map] = await FalClient.Download(url, context.Cancellation);
            }

            var basePath = $"{folder}/{file}_BaseColor.png";
            File.WriteAllBytes(basePath, baseBytes);
            string normalPath = null, maskPath = null, heightPath = null;
            if (maps.TryGetValue("normal", out var normal)) File.WriteAllBytes(normalPath = $"{folder}/{file}_Normal.png", normal);
            if (maps.TryGetValue("height", out var height)) File.WriteAllBytes(heightPath = $"{folder}/{file}_Height.png", height);
            // URP and Standard read metallic from R and smoothness from A of one texture.
            var mask = MetallicSmoothness(maps.TryGetValue("metalness", out var metal) ? metal : null, maps.TryGetValue("roughness", out var rough) ? rough : null);
            if (mask != null) File.WriteAllBytes(maskPath = $"{folder}/{file}_MetallicSmoothness.png", mask);
            var cost = Estimate(input);
            WriteInfo(folder, name, "texture", prompt, MaterialEndpoint, requestId, cost, basePath);

            AssetDatabase.Refresh();
            void Import(string path, Action<TextureImporter> setup)
            {
                if (path == null || !(AssetImporter.GetAtPath(path) is TextureImporter importer)) return;
                importer.wrapMode = TextureWrapMode.Repeat;
                setup?.Invoke(importer);
                importer.SaveAndReimport();
            }
            Import(basePath, null);
            Import(normalPath, i => i.textureType = TextureImporterType.NormalMap);
            Import(maskPath, i => i.sRGBTexture = false);
            Import(heightPath, i => { i.sRGBTexture = false; i.textureCompression = TextureImporterCompression.CompressedHQ; });

            var tiling = Vector2.one * Mathf.Max(0.01f, input.Value<float?>("tiling") ?? 1f);
            var materialPath = $"{folder}/{file}.mat";
            var material = PbrMaterials.Build(materialPath, basePath, normalPath, maskPath, null, tiling);

            var sb = new StringBuilder();
            sb.AppendLine($"Generated with fal.ai {MaterialEndpoint} ({side}×{side}, tiles both ways).");
            sb.AppendLine($"Image asset: {materialPath}");
            sb.AppendLine($"Maps: base color{(normalPath != null ? ", normal" : "")}{(maskPath != null ? ", metallic/smoothness" : "")}{(heightPath != null ? ", height (not used by default; for parallax or terrain)" : "")}; tiling {tiling.x:0.##}.");
            var targets = (input["apply_to"] as JArray)?.Select(t => t.ToString()).ToList() ?? new List<string>();
            var applied = new List<string>();
            foreach (var target in targets)
            {
                var go = ObjectResolver.Find(target, out var error);
                var renderer = go != null ? go.GetComponent<Renderer>() : null;
                if (renderer == null) { sb.AppendLine($"Not applied to {target}: {error ?? "no Renderer"}"); continue; }
                Undo.RecordObject(renderer, "Apply generated material");
                renderer.sharedMaterial = material;
                SceneDirty.Mark(go);
                applied.Add(ObjectResolver.Describe(go));
            }
            if (applied.Count > 0) sb.AppendLine("Applied to: " + string.Join(", ", applied) + ". Big surfaces may need a higher tiling (the material's Tiling).");
            sb.AppendLine($"Cost ≈ ${cost:0.00} on fal.ai.");
            var result = ToolResult.Ok(sb.ToString().TrimEnd());
            result.CostUsd = cost;
            var preview = Preview(baseBytes, 512);
            if (preview != null) result.Images.Add(("image/jpeg", Convert.ToBase64String(preview)));
            return result;
        }

        static byte[] MetallicSmoothness(byte[] metalness, byte[] roughness)
        {
            if (metalness == null && roughness == null) return null;
            var metal = Load(metalness);
            var rough = Load(roughness);
            try
            {
                var size = rough ?? metal;
                int w = size.width, h = size.height;
                var mp = metal != null && metal.width == w && metal.height == h ? metal.GetPixels32() : null;
                var rp = rough != null ? rough.GetPixels32() : null;
                var output = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                var pixels = new Color32[w * h];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte m = mp != null ? mp[i].r : (byte)0;
                    byte smooth = rp != null ? (byte)(255 - rp[i].r) : (byte)128;
                    pixels[i] = new Color32(m, m, m, smooth);
                }
                output.SetPixels32(pixels);
                output.Apply();
                var png = output.EncodeToPNG();
                Object.DestroyImmediate(output);
                return png;
            }
            finally
            {
                if (metal != null) Object.DestroyImmediate(metal);
                if (rough != null) Object.DestroyImmediate(rough);
            }
        }

        static Texture2D Load(byte[] bytes)
        {
            if (bytes == null) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (texture.LoadImage(bytes)) return texture;
            Object.DestroyImmediate(texture);
            return null;
        }

        /// <summary>A small JPEG of the result, so the model sees what it made.</summary>
        public static byte[] Preview(byte[] bytes, int maxSide)
        {
            var texture = new Texture2D(2, 2);
            try
            {
                if (!texture.LoadImage(bytes)) return null;
                float scale = Mathf.Min(1f, (float)maxSide / Mathf.Max(texture.width, texture.height));
                int w = Mathf.Max(1, Mathf.RoundToInt(texture.width * scale)), h = Mathf.Max(1, Mathf.RoundToInt(texture.height * scale));
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                var previous = RenderTexture.active;
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                var small = new Texture2D(w, h, TextureFormat.RGB24, false);
                small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                small.Apply();
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                var jpg = small.EncodeToJPG(85);
                Object.DestroyImmediate(small);
                return jpg;
            }
            finally { Object.DestroyImmediate(texture); }
        }

        static void WriteInfo(string folder, string name, string kind, string prompt, string endpoint, string requestId, double cost, string main)
        {
            File.WriteAllText($"{folder}/info.json", new JObject
            {
                ["name"] = name,
                ["kind"] = kind,
                ["prompt"] = prompt,
                ["endpoint"] = endpoint,
                ["request_id"] = requestId,
                ["cost_usd"] = cost,
                ["main"] = main,
                ["created"] = DateTime.Now.ToString("s"),
            }.ToString());
        }

        static string Title(string prompt) =>
            string.Join(" ", prompt.Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).Take(3)
                .Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));

        static string FileName(string name)
        {
            var clean = new string((name ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            return clean.Length == 0 ? "Image" : clean.Length > 48 ? clean.Substring(0, 48).Trim() : clean;
        }
    }

    /// <summary>A lit material from PBR maps, for URP (Lit) or the built-in pipeline (Standard).</summary>
    public static class PbrMaterials
    {
        public static Material Build(string materialPath, string basePath, string normalPath, string maskPath, string occlusionPath, Vector2 tiling)
        {
            bool urp = GraphicsSettings.defaultRenderPipeline != null && Shader.Find("Universal Render Pipeline/Lit") != null;
            var material = new Material(Shader.Find(urp ? "Universal Render Pipeline/Lit" : "Standard"));
            var baseMap = AssetDatabase.LoadAssetAtPath<Texture2D>(basePath);
            material.SetTexture(urp ? "_BaseMap" : "_MainTex", baseMap);
            if (urp) material.SetTexture("_MainTex", baseMap);
            material.SetTextureScale(urp ? "_BaseMap" : "_MainTex", tiling);
            if (normalPath != null)
            {
                material.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath));
                material.EnableKeyword("_NORMALMAP");
            }
            if (maskPath != null)
            {
                material.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(maskPath));
                material.EnableKeyword(urp ? "_METALLICSPECGLOSSMAP" : "_METALLICGLOSSMAP");
                material.SetFloat(urp ? "_Smoothness" : "_GlossMapScale", 1f);
            }
            if (occlusionPath != null)
            {
                material.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(occlusionPath));
                if (urp) material.EnableKeyword("_OCCLUSIONMAP");
            }
            AssetDatabase.CreateAsset(material, materialPath);
            return material;
        }

        /// <summary>Metallic in R (and G, B), smoothness in A, from separate maps or a packed ARM map (R AO, G roughness, B metal).</summary>
        public static byte[] MetallicSmoothness(byte[] metalness, byte[] roughness, byte[] arm = null)
        {
            Texture2D Load(byte[] bytes)
            {
                if (bytes == null) return null;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                if (t.LoadImage(bytes)) return t;
                Object.DestroyImmediate(t);
                return null;
            }
            var packed = Load(arm);
            var metal = packed == null ? Load(metalness) : null;
            var rough = packed == null ? Load(roughness) : null;
            try
            {
                var size = packed ?? rough ?? metal;
                if (size == null) return null;
                int w = size.width, h = size.height;
                var pp = packed?.GetPixels32();
                var mp = metal != null && metal.width == w && metal.height == h ? metal.GetPixels32() : null;
                var rp = rough != null && rough.width == w && rough.height == h ? rough.GetPixels32() : null;
                var output = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                var pixels = new Color32[w * h];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte m = pp != null ? pp[i].b : mp != null ? mp[i].r : (byte)0;
                    byte smooth = pp != null ? (byte)(255 - pp[i].g) : rp != null ? (byte)(255 - rp[i].r) : (byte)128;
                    pixels[i] = new Color32(m, m, m, smooth);
                }
                output.SetPixels32(pixels);
                output.Apply();
                var png = output.EncodeToPNG();
                Object.DestroyImmediate(output);
                return png;
            }
            finally
            {
                foreach (var t in new[] { packed, metal, rough }) if (t != null) Object.DestroyImmediate(t);
            }
        }
    }
}
