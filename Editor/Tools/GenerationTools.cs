using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Fal;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Text- or image-to-3D with Tripo H3.5 on fal.ai. The model lands in Assets/AIAgent/Generated, not in the scene.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class Generate3DModelTool : AgentTool
    {
        const string TextEndpoint = "tripo3d/h3.5/text-to-3d";
        const string ImageEndpoint = "tripo3d/h3.5/image-to-3d";
        const string MultiviewEndpoint = "tripo3d/h3.5/multiview-to-3d";
        static readonly string[] ViewOrder = { "front", "left", "back", "right" };

        public override string Name => "generate_3d_model";
        public override string Description =>
            "Generates a 3D model (Tripo H3.5) from a text prompt, one reference image, or several views of the same object " +
            "(front + left [+ back + right] for a more exact shape), textured by default, and imports it into Assets/AIAgent/Generated. " +
            "It runs on the service the user chose in Preferences: fal.ai (pay per model) or Tripo Studio (the user's plan credits). " +
            "It costs money or credits (shown on the button; the user is always asked) and takes 1–3 minutes. " +
            "Before using it, check the project and the user's Asset Store library for an existing model. The result is NOT placed in the " +
            "scene: look at the preview that comes back, then ask the user with ask_user (e.g. 'Place it' / 'Try again' / 'Discard'); " +
            "place it with create_object(prefab: <model asset>, ground: true). The user can also drag it from the chat or the Assets strip. " +
            "Write prompts in English, describing one object: shape, material, colors, style. A character (person or humanoid creature) is " +
            "the exception: give role character or hero_character and it is made standing in a T-pose (arms straight out at shoulder " +
            "height, facing forward, nothing in the hands), which the tool adds to a text prompt that names no pose (name one, e.g. " +
            "'sitting pose', only for a statue that will not be rigged); if it will move, go straight on to rig_character and " +
            "swap_character_model. Its reference image (or front view) " +
            "must show the whole body from the front with the face toward the camera: rigging fails on models made from side, back or " +
            "three-quarter pictures, so turn such a picture into a front view with generate_image (kind image) first.";
        public override JObject InputSchema => Schema(
            ("prompt", Str("What to make, in English, e.g. 'a weathered wooden treasure chest with iron bands, stylized'. Not needed with image."), false),
            ("image", Str("Reference image instead of a prompt: 'chat' (the newest image the user attached), 'chat:2' (the one before), a project path like 'Assets/Ref/chair.png', or an https URL. For a character that will be rigged: a full-body front view in a T-pose, face toward the camera."), false),
            ("views", new JObject
            {
                ["type"] = "object",
                ["description"] = "Several views of the same object instead of one image (multiview, a more exact model): front and left are needed, back and right help. Each takes what 'image' takes. Views can come from the user, or be made with generate_image (kind image, edit of the front view: 'same object seen from the left, same lighting, plain background').",
                ["properties"] = new JObject
                {
                    ["front"] = new JObject { ["type"] = "string" },
                    ["left"] = new JObject { ["type"] = "string" },
                    ["back"] = new JObject { ["type"] = "string" },
                    ["right"] = new JObject { ["type"] = "string" },
                },
            }, false),
            ("name", Str("Short asset name, e.g. 'Treasure Chest'."), false),
            ("texture", OneOf("Texture quality: none ($0.30), standard 2K ($0.40), detailed 4K ($0.50), extreme 8K ($0.60). Default: standard on phones, detailed for PC hero characters and vehicles.", "none", "standard", "detailed", "extreme"), false),
            ("detailed_geometry", Bool("Finer geometry (+$0.15). Default false."), false),
            ("role", OneOf("What the model is in the game; sets the triangle budget for the project's weakest device (from the project memory or the build target). character and hero_character also put a text prompt's figure in a T-pose for rigging. Default prop.",
                "hero_character", "character", "small_prop", "prop", "large_prop", "vehicle", "building", "environment"), false),
            ("face_limit", Int("Exact triangle limit instead of the role's budget."), false),
            ("negative_prompt", Str("Things to avoid (text only)."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;
        public override string ApproveLabelFor(JObject input) => OnTripoStudio
            ? $"Generate on Tripo Studio (≈ {StudioCredits(input)} credits, ≤ {Budget(input).faces:N0} tris)"
            : $"Generate (≈ ${Price(input):0.00}, ≤ {Budget(input).faces:N0} tris)";

        static bool OnTripoStudio => ServiceRoutes.Uses(ServiceRoutes.Job.Model3D, ServiceRoutes.TripoStudio);

        static int StudioCredits(JObject input) => Providers.Tripo.TripoStudio.Credits(Budget(input).texture, input.Value<bool?>("detailed_geometry") == true);

        /// <summary>
        /// Triangle budget and texture quality for the model's role on the project's weakest device: mobile games get light
        /// meshes and standard (2K) textures, PC games more. The project memory says which (kickoff), else the build target.
        /// </summary>
        public static (int faces, string texture, string tier) Budget(JObject input)
        {
            var tier = DeviceTier();
            var role = input.Value<string>("role") ?? "prop";
            int faces;
            switch (role)
            {
                case "hero_character": faces = tier == "low_phone" ? 12000 : tier == "phone" ? 20000 : 50000; break;
                case "character": faces = tier == "low_phone" ? 7000 : tier == "phone" ? 12000 : 30000; break;
                case "small_prop": faces = tier == "pc" ? 3000 : 1000; break;
                case "large_prop": faces = tier == "low_phone" ? 3000 : tier == "phone" ? 5000 : 15000; break;
                case "vehicle": faces = tier == "low_phone" ? 6000 : tier == "phone" ? 10000 : 40000; break;
                case "building": faces = tier == "low_phone" ? 5000 : tier == "phone" ? 8000 : 30000; break;
                case "environment": faces = tier == "low_phone" ? 8000 : tier == "phone" ? 15000 : 60000; break;
                default: faces = tier == "low_phone" ? 1500 : tier == "phone" ? 2500 : 8000; break;
            }
            if (input["face_limit"] != null) faces = Mathf.Clamp(input.Value<int>("face_limit"), 1000, 5000000);
            faces = Math.Max(1000, faces);
            // Phones show textures small and pay for them in memory: standard (2K); PC hero assets get detailed (4K).
            var texture = input.Value<string>("texture") ?? (tier == "pc" && (role == "hero_character" || role == "vehicle") ? "detailed" : "standard");
            return (faces, texture, tier);
        }

        static string DeviceTier()
        {
            var memory = ProjectDocs.LoadMemory();
            var text = (memory.Overview + " " + string.Join(" ", memory.Decisions)).ToLowerInvariant();
            if (text.Contains("low-end phone") || text.Contains("low-end mobile") || text.Contains("2–3 gb") || text.Contains("2-3 gb")) return "low_phone";
            if (text.Contains("phone") || text.Contains("android") || text.Contains("ios") || text.Contains("mobile")) return "phone";
            if (text.Contains("steam") || text.Contains(" pc") || text.Contains("desktop") || text.Contains("console")) return "pc";
            var target = EditorUserBuildSettings.activeBuildTarget;
            return target == BuildTarget.Android || target == BuildTarget.iOS ? "phone" : "pc";
        }

        public override string Summarize(JObject input)
        {
            var what = input["views"] is JObject v ? $"from {v.Properties().Count()} views" :
                input.Value<string>("prompt") is string p && p.Length > 0 ? $"“{Short(p, 60)}”" : "from image " + input.Value<string>("image");
            var budget = Budget(input);
            var cost = OnTripoStudio ? $"≈ {StudioCredits(input)} Tripo Studio credits" : $"≈ ${Price(input):0.00} on fal.ai";
            return $"{what} · {input.Value<string>("role") ?? "prop"} for {budget.tier}: ≤ {budget.faces:N0} tris, {budget.texture} texture · {cost}";
        }

        static double Price(JObject input)
        {
            double price;
            switch (Budget(input).texture)
            {
                case "none": price = 0.30; break;
                case "detailed": price = 0.50; break;
                case "extreme": price = 0.60; break;
                default: price = 0.40; break;
            }
            if (input.Value<bool?>("detailed_geometry") == true) price += 0.15;
            return price;
        }

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var route = ServiceRoutes.Resolve(ServiceRoutes.Job.Model3D);
            if (route == null) return ToolResult.Error(ServiceRoutes.Missing(ServiceRoutes.Job.Model3D));
            if (route.Id == ServiceRoutes.TripoStudio) return await RunOnTripoStudio(input, context);
            var key = AgentSettings.GetApiKey(AgentSettings.FalProvider);

            var prompt = WithCharacterPose(input, input.Value<string>("prompt")?.Trim());
            var image = input.Value<string>("image")?.Trim();
            var views = input["views"] as JObject;
            bool multiview = views != null && views.Properties().Any(p => !string.IsNullOrWhiteSpace(p.Value?.ToString()));
            if (string.IsNullOrEmpty(prompt) && string.IsNullOrEmpty(image) && !multiview) return ToolResult.Error("Give a prompt, an image or views.");
            bool fromImage = !string.IsNullOrEmpty(image) || multiview;
            var budget = Budget(input);
            var texture = budget.texture;

            var body = new JObject();
            if (multiview)
            {
                // fal's order is fixed: [front, left, back, right]; a missing view may only be at the end.
                var viewUrls = new JArray();
                bool gap = false;
                foreach (var view in ViewOrder)
                {
                    var reference = views.Value<string>(view)?.Trim();
                    if (string.IsNullOrEmpty(reference)) { gap = true; continue; }
                    if (gap) return ToolResult.Error($"Views go in the order front, left, back, right without gaps: '{view}' is given but an earlier one is missing.");
                    var (url, viewError) = ResolveImage(reference);
                    if (url == null) return ToolResult.Error($"{view} view: {viewError}");
                    viewUrls.Add(url);
                }
                if (viewUrls.Count < 2) return ToolResult.Error("Multiview needs at least the front and left views (or use image for one picture).");
                body["image_urls"] = viewUrls;
                image = string.Join(", ", ViewOrder.Take(viewUrls.Count)) + " views";
            }
            else if (fromImage)
            {
                var (url, imageError) = ResolveImage(image);
                if (url == null) return ToolResult.Error(imageError);
                body["image_url"] = url;
            }
            else
            {
                body["prompt"] = prompt.Length > 1024 ? prompt.Substring(0, 1024) : prompt;
                var negative = input.Value<string>("negative_prompt");
                if (!string.IsNullOrWhiteSpace(negative)) body["negative_prompt"] = negative.Length > 255 ? negative.Substring(0, 255) : negative;
            }
            body["texture"] = texture != "none";
            body["pbr"] = texture != "none";
            if (texture != "none") body["texture_quality"] = texture;
            body["geometry_quality"] = input.Value<bool?>("detailed_geometry") == true ? "detailed" : "standard";
            body["face_limit"] = budget.faces;
            body["auto_size"] = true; // real-world meters, which is also Unity's unit

            var endpoint = multiview ? MultiviewEndpoint : fromImage ? ImageEndpoint : TextEndpoint;
            context.Report("Sending the request to fal.ai (Tripo H3.5)");
            JObject output;
            string requestId;
            try
            {
                (output, requestId) = await FalClient.Run(AgentSettings.FalBaseUrl, key, endpoint, body, context.Progress, context.Cancellation);
            }
            catch (FalException e)
            {
                return ToolResult.Error(e.Message);
            }

            // Pick the file: the PBR-textured GLB when textured, else the plain GLB; FBX only without glTFast.
            bool gltfast = UnityCompat.HasAssembly("glTFast.Editor");
            var urls = output["model_urls"] as JObject;
            JObject file = null;
            if (gltfast)
                file = (texture != "none" ? urls?["pbr_model"] as JObject : null) ?? urls?["glb"] as JObject ?? output["model_mesh"] as JObject;
            else
                file = urls?["fbx"] as JObject ?? output["model_mesh"] as JObject;
            var modelUrl = file?.Value<string>("url");
            if (string.IsNullOrEmpty(modelUrl)) return ToolResult.Error("fal.ai finished but sent no model file.");

            context.Report("Downloading the model");
            byte[] modelBytes, previewBytes = null;
            try
            {
                modelBytes = await FalClient.Download(modelUrl, context.Cancellation);
                if (output["rendered_image"] is JObject rendered && rendered.Value<string>("url") is string previewUrl)
                    previewBytes = await FalClient.Download(previewUrl, context.Cancellation);
            }
            catch (FalException e)
            {
                return ToolResult.Error(e.Message);
            }
            var price = Price(input);
            return Finish(input, prompt, image, fromImage, modelBytes, ExtensionOf(file, ".glb"), previewBytes,
                $"fal.ai {endpoint} (request {requestId})", requestId, budget, price, 0, $"Cost ≈ ${price:0.00} on fal.ai.");
        }

        /// <summary>The same job on Tripo Studio through its MCP server: upload references, submit, wait, export, download.</summary>
        async Task<ToolResult> RunOnTripoStudio(JObject input, ToolContext context)
        {
            var prompt = WithCharacterPose(input, input.Value<string>("prompt")?.Trim());
            var image = input.Value<string>("image")?.Trim();
            var views = input["views"] as JObject;
            bool multiview = views != null && views.Properties().Any(p => !string.IsNullOrWhiteSpace(p.Value?.ToString()));
            if (string.IsNullOrEmpty(prompt) && string.IsNullOrEmpty(image) && !multiview) return ToolResult.Error("Give a prompt, an image or views.");
            bool fromImage = !string.IsNullOrEmpty(image) || multiview;
            var budget = Budget(input);
            var texture = budget.texture;
            var ct = context.Cancellation;
            var arguments = new JObject
            {
                ["family"] = "hd",
                ["model_version"] = Providers.Tripo.TripoStudio.ModelVersion,
                ["texture"] = texture != "none",
                ["face_limit"] = Math.Max(500, budget.faces),
                ["geometry_quality"] = input.Value<bool?>("detailed_geometry") == true ? "detailed" : "standard",
                ["idempotency_key"] = "unity-model-" + Guid.NewGuid().ToString("N"),
            };
            if (texture != "none")
            {
                arguments["pbr"] = true;
                arguments["texture_quality"] = texture;
            }
            string tool;
            try
            {
                if (multiview)
                {
                    tool = "tripo_multiview_to_model";
                    foreach (var view in ViewOrder)
                    {
                        var reference = views.Value<string>(view)?.Trim();
                        if (string.IsNullOrEmpty(reference)) continue;
                        var (bytes, type, viewError) = await ImageBytes(reference, ct);
                        if (bytes == null) return ToolResult.Error($"{view} view: {viewError}");
                        context.Report($"Uploading the {view} view to Tripo Studio");
                        arguments[view] = await Providers.Tripo.TripoStudio.UploadImage(bytes, type, ct);
                    }
                    if (arguments["front"] == null || arguments.Properties().Count(p => ViewOrder.Contains(p.Name)) < 2)
                        return ToolResult.Error("Multiview needs the front view and at least one of left, back, right.");
                    image = string.Join(", ", ViewOrder.Where(v => arguments[v] != null)) + " views";
                }
                else if (fromImage)
                {
                    tool = "tripo_image_to_model";
                    var (bytes, type, imageError) = await ImageBytes(image, ct);
                    if (bytes == null) return ToolResult.Error(imageError);
                    context.Report("Uploading the reference to Tripo Studio");
                    arguments["image_key"] = await Providers.Tripo.TripoStudio.UploadImage(bytes, type, ct);
                }
                else
                {
                    tool = "tripo_text_to_model";
                    arguments["prompt_text"] = prompt.Length > 2000 ? prompt.Substring(0, 2000) : prompt;
                    var negative = input.Value<string>("negative_prompt");
                    if (!string.IsNullOrWhiteSpace(negative)) arguments["negative_prompt"] = negative.Length > 2000 ? negative.Substring(0, 2000) : negative;
                }

                context.Report("Sending the request to Tripo Studio (H3.5)");
                var submitted = await Providers.Tripo.TripoStudio.Call(tool, arguments, TimeSpan.FromMinutes(2), ct);
                var task = await Providers.Tripo.TripoStudio.WaitForTask(submitted, context.Report, TimeSpan.FromMinutes(15), ct);
                var modelId = (task["model_ids"] as JArray)?.FirstOrDefault()?.ToString() ?? throw new Providers.Tripo.TripoException("The task finished without a model.");
                bool gltfast = UnityCompat.HasAssembly("glTFast.Editor");
                var (modelBytes, fileName) = await Providers.Tripo.TripoStudio.Export(modelId, gltfast ? "glb" : "fbx", context.Report, ct);
                var previewBytes = await Providers.Tripo.TripoStudio.Preview(modelId, ct);
                var credits = Providers.Tripo.TripoStudio.Credits(texture, input.Value<bool?>("detailed_geometry") == true);
                var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
                if (extension != ".glb" && extension != ".fbx") extension = gltfast ? ".glb" : ".fbx";
                var result = Finish(input, prompt, image, fromImage, modelBytes, extension, previewBytes,
                    $"Tripo Studio {tool} (task {task.Value<string>("task_id")}, model {modelId})", modelId, budget, 0, credits,
                    $"≈ {credits} Tripo Studio credits from the user's plan (reference rates; Studio shows the exact charge). " +
                    "Tripo Studio does not scale to real-world size: check the size above and scale the instance if needed.");
                return result;
            }
            catch (Providers.Tripo.TripoException e) { return ToolResult.Error(e.Message); }
            catch (System.Net.Http.HttpRequestException e) { return ToolResult.Error("Tripo Studio could not be reached: " + e.Message); }
        }

        /// <summary>A reference image as bytes (chat, project file or URL), for services that take uploads.</summary>
        static async Task<(byte[] bytes, string mediaType, string error)> ImageBytes(string reference, System.Threading.CancellationToken ct)
        {
            if (reference.StartsWith("https://") || reference.StartsWith("http://"))
            {
                var downloaded = await Providers.Tripo.TripoStudio.Download(reference, ct);
                var type = ImageData.Sniff(downloaded);
                return type == null || type == "image/gif" ? (null, null, "The URL is not a PNG, JPEG or WebP image.") : (downloaded, type, null);
            }
            var (url, error) = ResolveImage(reference);
            if (url == null) return (null, null, error);
            var comma = url.IndexOf(',');
            var bytes = Convert.FromBase64String(url.Substring(comma + 1));
            return (bytes, ImageData.Sniff(bytes), null);
        }

        /// <summary>Saves the model and its preview, imports them and reports size, place and cost.</summary>
        static ToolResult Finish(JObject input, string prompt, string image, bool fromImage, byte[] modelBytes, string extension, byte[] previewBytes,
            string source, string requestId, (int faces, string texture, string tier) budget, double usd, int tripoCredits, string costLine)
        {
            var texture = budget.texture;
            var name = input.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name)) name = fromImage ? "Generated Model" : Title(prompt);
            var folder = GeneratedAssets.NewFolder(name);
            var modelPath = $"{folder}/{FileName(name)}{extension}";
            File.WriteAllBytes(modelPath, modelBytes);
            string previewPath = null, previewType = previewBytes == null ? null : ImageData.Sniff(previewBytes);
            if (previewType == "image/png" || previewType == "image/jpeg")
            {
                previewPath = $"{folder}/preview{(previewType == "image/png" ? ".png" : ".jpg")}";
                File.WriteAllBytes(previewPath, previewBytes);
            }
            bool gltfast = UnityCompat.HasAssembly("glTFast.Editor");
            var info = new JObject
            {
                ["name"] = name,
                ["prompt"] = prompt,
                ["image"] = fromImage && image != null && !image.StartsWith("chat") ? image : (fromImage ? "image attached in the chat" : null),
                ["source"] = source,
                ["request_id"] = requestId,
                ["texture"] = texture,
                ["cost_usd"] = usd,
                ["tripo_credits"] = tripoCredits > 0 ? (JToken)tripoCredits : null,
                ["tripo_model_id"] = tripoCredits > 0 ? requestId : null,
                ["created"] = DateTime.Now.ToString("s"),
            };
            File.WriteAllText($"{folder}/info.json", info.ToString());
            var endpoint = source;

            AssetDatabase.ImportAsset(modelPath, ImportAssetOptions.ForceSynchronousImport);
            if (previewPath != null) AssetDatabase.ImportAsset(previewPath, ImportAssetOptions.ForceSynchronousImport);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);

            var text = $"Generated with {endpoint}: {input.Value<string>("role") ?? "prop"} for {budget.tier}, at most {budget.faces:N0} triangles, {texture} texture.\nModel asset: {modelPath}\n";
            if (previewPath != null) text += $"Preview: {previewPath}\n";
            if (model != null)
            {
                var temp = (GameObject)Object.Instantiate(model);
                temp.hideFlags = HideFlags.HideAndDontSave;
                var bounds = GeneratedAssets.RendererBounds(temp);
                Object.DestroyImmediate(temp);
                if (bounds.HasValue) text += $"Size: {ValueParser.Format(bounds.Value.size)} m (width, height, depth)\n";
            }
            else
            {
                text += extension == ".glb" && !gltfast
                    ? "Unity cannot import .glb without the glTFast package (com.unity.cloud.gltfast).\n"
                    : "Unity has not imported the file yet.\n";
            }
            text += costLine + "\nIt is not in the scene yet. Look at the preview, then ask the user (ask_user) whether to place it; " +
                    $"place it with create_object(prefab: \"{modelPath}\", ground: true).";

            var result = ToolResult.Ok(text);
            result.CostUsd = usd;
            result.TripoCredits = tripoCredits;
            if (previewBytes != null && previewType != null) result.Images.Add((previewType, Convert.ToBase64String(previewBytes)));
            return result;
        }

        /// <summary>A URL fal.ai can read: https as is, project images and chat images as data URIs.</summary>
        public static (string url, string error) ResolveImage(string image)
        {
            if (image.StartsWith("https://") || image.StartsWith("http://")) return (image, null);
            if (image.StartsWith("chat"))
            {
                int which = 1;
                if (image.Contains(":") && !int.TryParse(image.Substring(image.IndexOf(':') + 1), out which)) which = 1;
                var images = AgentRunner.Session.Messages
                    .Where(m => m.Value<string>("role") == "user" && m["content"] is JArray)
                    .SelectMany(m => ((JArray)m["content"]).OfType<JObject>())
                    .Where(b => b.Value<string>("type") == "image" && b["source"]?.Value<string>("type") == "base64")
                    .Reverse()
                    .ToList();
                if (images.Count < which) return (null, "There is no such image in this chat; ask the user to drag one into the chat window.");
                var source = images[which - 1]["source"];
                return ($"data:{source.Value<string>("media_type")};base64,{source.Value<string>("data")}", null);
            }
            if (!Sandbox.SandboxPolicy.CheckReadablePath(image, out var full, out var error) || !File.Exists(full))
                return (null, error ?? $"No image at '{image}'.");
            var bytes = File.ReadAllBytes(full);
            var mediaType = ImageData.Sniff(bytes);
            if (mediaType == null || mediaType == "image/gif") return (null, "Use a PNG, JPEG or WebP image.");
            if (bytes.Length > 8_000_000) return (null, "The image is over 8 MB; use a smaller one.");
            return ($"data:{mediaType};base64,{Convert.ToBase64String(bytes)}", null);
        }

        static string ExtensionOf(JObject file, string fallback)
        {
            var fileName = file.Value<string>("file_name") ?? file.Value<string>("url") ?? "";
            var extension = Path.GetExtension(fileName.Split('?')[0]).ToLowerInvariant();
            if (extension == ".glb" || extension == ".gltf" || extension == ".fbx" || extension == ".obj") return extension;
            var type = file.Value<string>("content_type") ?? "";
            if (type.Contains("gltf-binary")) return ".glb";
            if (type.Contains("fbx")) return ".fbx";
            return fallback;
        }

        const string TPose = "Full body, standing in a T-pose: arms straight out to the sides at shoulder height, legs slightly apart, facing forward, nothing in the hands.";
        static readonly Regex NamesPose = new Regex(@"\b(pose[sd]?|posing|[ta]-?pose)\b", RegexOptions.IgnoreCase);

        /// <summary>
        /// Characters are made in a T-pose so the rigging services read them well. Neither fal's Tripo endpoints nor Tripo
        /// Studio has a pose option, so it goes at the end of the text prompt (kept inside fal's 1024 characters), unless the
        /// prompt already names a pose.
        /// </summary>
        static string WithCharacterPose(JObject input, string prompt)
        {
            var role = input.Value<string>("role");
            if (string.IsNullOrEmpty(prompt) || (role != "character" && role != "hero_character") || NamesPose.IsMatch(prompt)) return prompt;
            var room = 1024 - TPose.Length - 2;
            var subject = prompt.TrimEnd('.', ' ');
            if (subject.Length > room) subject = subject.Substring(0, room);
            return subject + ". " + TPose;
        }

        // fal labels Tripo's WebP previews as image/png: only the bytes are trusted.
        static string MediaType(JObject file, byte[] bytes) => ImageData.Sniff(bytes);

        static string Title(string prompt)
        {
            var words = prompt.Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2 && !new[] { "the", "with", "and", "for", "from" }.Contains(w.ToLowerInvariant()))
                .Take(3);
            var title = string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
            return title.Length > 0 ? title : "Generated Model";
        }

        static string FileName(string name)
        {
            var clean = new string(name.Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            return clean.Length == 0 ? "Model" : clean.Length > 48 ? clean.Substring(0, 48).Trim() : clean;
        }
    }
}
