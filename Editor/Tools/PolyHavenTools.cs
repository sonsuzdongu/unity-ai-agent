using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Poly Haven's public API (CC0 HDRIs, textures and models; no key).</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class PolyHaven
    {
        public const string Api = "https://api.polyhaven.com";
        public const string Folder = "Assets/AIAgent/PolyHaven";
        static readonly HttpClient Http = CreateClient();
        static readonly Dictionary<string, (DateTime at, JObject list)> Lists = new Dictionary<string, (DateTime, JObject)>();

        static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            // Poly Haven asks API users to name their app.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Sonsuzdongu-AIAgent-Unity/0.1");
            return client;
        }

        public static Task<JObject> Json(string pathAndQuery, CancellationToken ct) => Task.Run(async () =>
        {
            using (var response = await Http.GetAsync(Api + pathAndQuery, ct).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new IOException($"Poly Haven: {(int)response.StatusCode} {text}");
                return JObject.Parse(text);
            }
        }, ct);

        public static Task<byte[]> Bytes(string url, CancellationToken ct) => Task.Run(async () =>
        {
            using (var response = await Http.GetAsync(url, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) throw new IOException($"Download failed ({(int)response.StatusCode}): {url}");
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }, ct);

        /// <summary>All assets of a type (cached for an hour).</summary>
        public static async Task<JObject> List(string type, CancellationToken ct)
        {
            if (Lists.TryGetValue(type, out var cached) && (DateTime.UtcNow - cached.at).TotalMinutes < 60) return cached.list;
            var list = await Json("/assets?type=" + type, ct);
            Lists[type] = (DateTime.UtcNow, list);
            return list;
        }

        public static string TypeName(int type) => type == 0 ? "hdri" : type == 1 ? "texture" : "model";

        /// <summary>Keeps the project's credits: Poly Haven is CC0, but naming the source and authors is kind and good practice.</summary>
        public static void Credit(string id, JObject info)
        {
            const string path = "Assets/AIAgent/Docs/CREDITS.md";
            AssetHelpers.EnsureFolder("Assets/AIAgent/Docs");
            var authors = (info["authors"] as JObject)?.Properties().Select(p => p.Name).ToList() ?? new List<string>();
            var line = $"- {info.Value<string>("name") ?? id} — Poly Haven ({string.Join(", ", authors)}), CC0 — https://polyhaven.com/a/{id}";
            var text = File.Exists(path) ? File.ReadAllText(path) : "# Credits\n\nThird-party assets used in this project and their licences.\n\n";
            if (text.Contains($"polyhaven.com/a/{id}")) return;
            File.WriteAllText(path, text.TrimEnd() + "\n" + line + "\n");
            AssetDatabase.ImportAsset(path);
        }
    }

    public sealed class SearchPolyHavenTool : AgentTool
    {
        public override string Name => "search_polyhaven";
        public override string Description =>
            "Searches Poly Haven: free CC0 HDRIs (skies and lighting), PBR textures (ground, walls, wood, rock, fabric…) and realistic " +
            "models (furniture, props, plants…). Free and usable in commercial games without credit, so check it before paying to " +
            "generate a texture, sky or prop. Returns ids with name, categories and tags, and small previews of the best matches.";
        public override JObject InputSchema => Schema(
            ("type", OneOf("What to look for.", "hdri", "texture", "model"), true),
            ("query", Str("Words, e.g. 'sunset clouds', 'cobblestone', 'wooden chair'."), true),
            ("limit", Int("How many results, up to 20. Default 8."), false),
            ("previews", Int("How many preview pictures to show (0–4). Default 4."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;
        public override string Summarize(JObject input) => $"{input.Value<string>("type")}: {input.Value<string>("query")}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var type = input.Value<string>("type");
            var apiType = type == "hdri" ? "hdris" : type == "texture" ? "textures" : "models";
            var terms = (input.Value<string>("query") ?? "").ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            var limit = Mathf.Clamp(input.Value<int?>("limit") ?? 8, 1, 20);
            JObject list;
            try { list = await PolyHaven.List(apiType, context.Cancellation); }
            catch (Exception e) when (!(e is OperationCanceledException)) { return ToolResult.Error(e.Message); }

            var scored = list.Properties().Select(p =>
            {
                var a = (JObject)p.Value;
                var name = (a.Value<string>("name") ?? "").ToLowerInvariant();
                var tags = string.Join(" ", a["tags"]?.Values<string>() ?? Enumerable.Empty<string>()).ToLowerInvariant();
                var cats = string.Join(" ", a["categories"]?.Values<string>() ?? Enumerable.Empty<string>()).ToLowerInvariant();
                var desc = (a.Value<string>("description") ?? "").ToLowerInvariant();
                int score = terms.Sum(t => (name.Contains(t) ? 4 : 0) + (tags.Contains(t) ? 3 : 0) + (cats.Contains(t) ? 2 : 0) + (desc.Contains(t) ? 1 : 0));
                // Every word should match somewhere; popular assets first among equals.
                bool all = terms.All(t => name.Contains(t) || tags.Contains(t) || cats.Contains(t) || desc.Contains(t));
                return (id: p.Name, a, score: all ? score + 100 : score, downloads: a.Value<long?>("download_count") ?? 0);
            }).Where(x => x.score > 0).OrderByDescending(x => x.score).ThenByDescending(x => x.downloads).Take(limit).ToList();

            if (scored.Count == 0) return ToolResult.Ok($"Nothing on Poly Haven for '{input.Value<string>("query")}' ({type}). Try broader words.");
            var sb = new StringBuilder($"{scored.Count} Poly Haven {type} results (CC0, free):\n");
            int n = 0;
            foreach (var (id, a, _, downloads) in scored)
            {
                n++;
                var extra = "";
                if (a["dimensions"] is JArray dims && dims.Count == 3) extra = $" · {dims[0]}×{dims[1]}×{dims[2]} mm";
                if (a["polycount"] != null) extra += $" · {a.Value<long>("polycount"):N0} tris";
                if (a["max_resolution"] is JArray max && max.Count == 2) extra += $" · up to {max[0]}×{max[1]}";
                sb.AppendLine($"{n}. {id} — {a.Value<string>("name")} · {string.Join(", ", a["categories"]?.Values<string>().Take(4) ?? Enumerable.Empty<string>())}{extra} · {downloads:N0} downloads");
            }
            var result = ToolResult.Ok(sb.ToString().TrimEnd() + "\nGet one with get_polyhaven_asset(id).");
            var previews = Mathf.Clamp(input.Value<int?>("previews") ?? 4, 0, 4);
            foreach (var (id, a, _, _) in scored.Take(previews))
            {
                try
                {
                    var url = $"https://cdn.polyhaven.com/asset_img/thumbs/{id}.png?width=256&height=256";
                    var bytes = await PolyHaven.Bytes(url, context.Cancellation);
                    var mediaType = ImageData.Sniff(bytes);
                    if (mediaType != null) result.Images.Add((mediaType, Convert.ToBase64String(bytes)));
                }
                catch (Exception e) when (!(e is OperationCanceledException)) { /* no preview */ }
            }
            if (result.Images.Count > 0) result.Text += $"\nPreviews: the first {result.Images.Count} results, in order.";
            return result;
        }
    }

    public sealed class GetPolyHavenAssetTool : AgentTool
    {
        public override string Name => "get_polyhaven_asset";
        public override string Description =>
            "Downloads a Poly Haven asset (CC0, free) into Assets/AIAgent/PolyHaven and makes it ready to use: an HDRI becomes the " +
            "scene's skybox and ambient light (cubemap + Skybox/Cubemap material), a texture becomes a PBR material (URP Lit or " +
            "Standard) that can go straight onto objects, a model comes in as glTF with its textures. Adds the asset to " +
            "Assets/AIAgent/Docs/CREDITS.md. Use 2k for most things, 1k for mobile props, 4k for close-ups and big skies.";
        public override JObject InputSchema => Schema(
            ("id", Str("Asset id from search_polyhaven, e.g. 'kloofendal_48d_partly_cloudy_puresky'."), true),
            ("resolution", OneOf("Default 2k.", "1k", "2k", "4k"), false),
            ("set_skybox", Bool("HDRI: make it the scene's skybox now. Default true."), false),
            ("apply_to", Arr(new JObject { ["type"] = "string" }, "Texture: objects (path or #id) that get the material."), false),
            ("tiling", Num("Texture: repeats on the material. Default 1."), false));
        public override ToolRisk Risk => ToolRisk.Modifies;
        public override string Summarize(JObject input) => $"{input.Value<string>("id")} · {input.Value<string>("resolution") ?? "2k"}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var id = (input.Value<string>("id") ?? "").Trim();
            var res = input.Value<string>("resolution") ?? "2k";
            JObject info, files;
            try
            {
                info = await PolyHaven.Json("/info/" + Uri.EscapeDataString(id), context.Cancellation);
                files = await PolyHaven.Json("/files/" + Uri.EscapeDataString(id), context.Cancellation);
            }
            catch (Exception e) when (!(e is OperationCanceledException)) { return ToolResult.Error($"No Poly Haven asset '{id}' ({e.Message}). Use search_polyhaven."); }
            var type = PolyHaven.TypeName(info.Value<int?>("type") ?? -1);
            var folder = $"{PolyHaven.Folder}/{id}";
            AssetHelpers.EnsureFolder(folder);
            try
            {
                ToolResult result;
                switch (type)
                {
                    case "hdri": result = await Hdri(input, id, res, files, folder, context); break;
                    case "texture": result = await Texture(input, id, res, files, folder, context); break;
                    default: result = await Model(id, res, files, folder, context); break;
                }
                if (!result.IsError) PolyHaven.Credit(id, info);
                return result;
            }
            catch (IOException e) { return ToolResult.Error(e.Message); }
        }

        static JObject Pick(JObject files, string map, string res, params string[] formats)
        {
            var byRes = files[map] as JObject;
            if (byRes == null) return null;
            var at = byRes[res] as JObject ?? byRes["2k"] as JObject ?? byRes["1k"] as JObject;
            if (at == null) return null;
            foreach (var format in formats) if (at[format] is JObject file) return file;
            return null;
        }

        async Task<ToolResult> Hdri(JObject input, string id, string res, JObject files, string folder, ToolContext context)
        {
            var file = Pick(files, "hdri", res, "hdr", "exr");
            if (file == null) return ToolResult.Error("No HDR file in that resolution.");
            context.Report($"Downloading the HDRI ({file.Value<long>("size") / 1048576.0:0.0} MB)");
            var ext = Path.GetExtension(file.Value<string>("url"));
            var path = $"{folder}/{id}_{res}{ext}";
            File.WriteAllBytes(path, await PolyHaven.Bytes(file.Value<string>("url"), context.Cancellation));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureShape = TextureImporterShape.TextureCube;
            importer.generateCubemap = TextureImporterGenerateCubemap.AutoCubemap;
            importer.mipmapEnabled = true;
            importer.SaveAndReimport();
            var cubemap = AssetDatabase.LoadAssetAtPath<Cubemap>(path);
            var material = new Material(Shader.Find("Skybox/Cubemap"));
            material.SetTexture("_Tex", cubemap);
            var materialPath = $"{folder}/{id} Skybox.mat";
            AssetDatabase.CreateAsset(material, materialPath);
            var sb = new StringBuilder($"HDRI {id} ({res}) imported as a cubemap.\nImage asset: {materialPath}\n");
            if (input.Value<bool?>("set_skybox") ?? true)
            {
                var previous = RenderSettings.skybox;
                RenderSettings.skybox = material;
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
                DynamicGI.UpdateEnvironment();
                if (!EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
                sb.AppendLine($"Set as the active scene's skybox and ambient light (was {(previous != null ? AssetDatabase.GetAssetPath(previous) : "none")}). " +
                              "Match the sun: rotate the Directional Light to the HDRI's sun, and change the skybox's Exposure on the material if it is too bright or dark. Save the scene to keep it.");
            }
            return ToolResult.Ok(sb.ToString().TrimEnd());
        }

        async Task<ToolResult> Texture(JObject input, string id, string res, JObject files, string folder, ToolContext context)
        {
            var diffuse = Pick(files, "Diffuse", res, "jpg", "png");
            if (diffuse == null) return ToolResult.Error("No color map in that resolution.");
            var normal = Pick(files, "nor_gl", res, "jpg", "png");
            var arm = Pick(files, "arm", res, "jpg", "png");
            async Task<byte[]> Get(JObject f) => f == null ? null : await PolyHaven.Bytes(f.Value<string>("url"), context.Cancellation);
            context.Report("Downloading the texture maps");
            var baseBytes = await Get(diffuse);
            var normalBytes = await Get(normal);
            var armBytes = await Get(arm);

            var basePath = $"{folder}/{id}_BaseColor{Path.GetExtension(diffuse.Value<string>("url"))}";
            File.WriteAllBytes(basePath, baseBytes);
            string normalPath = null, maskPath = null, aoPath = null;
            if (normalBytes != null) File.WriteAllBytes(normalPath = $"{folder}/{id}_Normal{Path.GetExtension(normal.Value<string>("url"))}", normalBytes);
            if (armBytes != null)
            {
                var mask = PbrMaterials.MetallicSmoothness(null, null, armBytes);
                if (mask != null) File.WriteAllBytes(maskPath = $"{folder}/{id}_MetallicSmoothness.png", mask);
                var ao = AmbientOcclusion(armBytes);
                if (ao != null) File.WriteAllBytes(aoPath = $"{folder}/{id}_AO.png", ao);
            }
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
            Import(aoPath, i => i.sRGBTexture = false);
            var tiling = Vector2.one * Mathf.Max(0.01f, input.Value<float?>("tiling") ?? 1f);
            var materialPath = $"{folder}/{id}.mat";
            var material = PbrMaterials.Build(materialPath, basePath, normalPath, maskPath, aoPath, tiling);

            var sb = new StringBuilder($"Texture {id} ({res}) as a PBR material.\nImage asset: {materialPath}\n");
            var applied = new List<string>();
            foreach (var target in (input["apply_to"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>())
            {
                var go = ObjectResolver.Find(target, out var error);
                var renderer = go != null ? go.GetComponent<Renderer>() : null;
                if (renderer == null) { sb.AppendLine($"Not applied to {target}: {error ?? "no Renderer"}"); continue; }
                Undo.RecordObject(renderer, "Apply Poly Haven material");
                renderer.sharedMaterial = material;
                SceneDirty.Mark(go);
                applied.Add(ObjectResolver.Describe(go));
            }
            if (applied.Count > 0) sb.AppendLine("Applied to: " + string.Join(", ", applied) + ". Raise the material's Tiling on big surfaces.");
            return ToolResult.Ok(sb.ToString().TrimEnd());
        }

        static byte[] AmbientOcclusion(byte[] arm)
        {
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!source.LoadImage(arm)) return null;
                var pixels = source.GetPixels32();
                for (int i = 0; i < pixels.Length; i++) { var ao = pixels[i].r; pixels[i] = new Color32(ao, ao, ao, 255); }
                var output = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true);
                output.SetPixels32(pixels);
                output.Apply();
                var png = output.EncodeToPNG();
                UnityEngine.Object.DestroyImmediate(output);
                return png;
            }
            finally { UnityEngine.Object.DestroyImmediate(source); }
        }

        async Task<ToolResult> Model(string id, string res, JObject files, string folder, ToolContext context)
        {
            var gltf = Pick(files, "gltf", res, "gltf");
            if (gltf == null) return ToolResult.Error("No glTF in that resolution.");
            if (!UnityCompat.HasAssembly("glTFast.Editor"))
                return ToolResult.Error("Importing glTF needs the glTFast package (com.unity.cloud.gltfast).");
            context.Report("Downloading the model");
            var path = $"{folder}/{id}_{res}.gltf";
            // Write the textures and buffers first, so the glTF finds them when Unity imports it.
            foreach (var include in (gltf["include"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                var relative = include.Name.Replace('\\', '/');
                if (relative.Contains("..") || Path.IsPathRooted(relative)) continue;
                var target = $"{folder}/{relative}";
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? folder);
                File.WriteAllBytes(target, await PolyHaven.Bytes(include.Value.Value<string>("url"), context.Cancellation));
            }
            File.WriteAllBytes(path, await PolyHaven.Bytes(gltf.Value<string>("url"), context.Cancellation));
            AssetDatabase.Refresh();
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var text = new StringBuilder($"Model {id} ({res} textures).\nModel asset: {path}\n");
            var height = HumanoidModels.Height(model);
            if (height != null) text.AppendLine($"Height {height.Value:0.00} m (real-world size).");
            text.Append($"Not in the scene yet: create_object(prefab: \"{path}\", ground: true).");
            return model != null ? ToolResult.Ok(text.ToString()) : ToolResult.Error("Downloaded, but Unity did not import the glTF: " + path);
        }
    }
}
