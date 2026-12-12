using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Mcp;

namespace Sonsuzdongu.AIAgent.Providers.Tripo
{
    public sealed class TripoException : Exception
    {
        public TripoException(string message) : base(message) { }
    }

    /// <summary>
    /// Tripo Studio through its own MCP server (the user's Studio account and credits): the chained calls a generation needs
    /// (upload a reference, submit, wait for the task, export, download) so tools can offer Tripo Studio next to fal.ai.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public static class TripoStudio
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        /// <summary>Tripo's current HD model (H3.5); Studio validates the version string.</summary>
        public const string ModelVersion = "v3.5-20261108";

        /// <summary>The Tripo Studio entry of the MCP servers, if added and switched on.</summary>
        public static McpServerConfig Config =>
            McpHub.Configs.FirstOrDefault(c => c.Enabled && c.Remote && c.Url.IndexOf("tripo3d.ai", StringComparison.OrdinalIgnoreCase) >= 0);

        public static bool Ready
        {
            get
            {
                var config = Config;
                if (config == null) return false;
                if (AgentRunner.IsMainThread) McpOAuth.Preload(new[] { config });
                return McpOAuth.SignedIn(config);
            }
        }

        /// <summary>Reference credits from Tripo's published rules (HD v3.5 30; 2K/4K/8K texture 10/20/30; detailed geometry 15).</summary>
        public static int Credits(string texture, bool detailedGeometry)
        {
            int credits = 30;
            switch (texture)
            {
                case "none": break;
                case "detailed": credits += 20; break;
                case "extreme": credits += 30; break;
                default: credits += 10; break;
            }
            if (detailedGeometry) credits += 15;
            return credits;
        }

        /// <summary>One tool call; returns its structured result, or throws with the server's message.</summary>
        public static async Task<JObject> Call(string tool, JObject arguments, TimeSpan timeout, CancellationToken ct)
        {
            var config = Config ?? throw new TripoException("Tripo Studio is not connected: Preferences › AI Agent › MCP servers › Add Tripo Studio.");
            var (result, error) = await McpHub.CallRaw(config.Name, tool, arguments, timeout, ct);
            if (error != null) throw new TripoException(error);
            var text = string.Join("\n", (result["content"] as JArray)?.OfType<JObject>().Where(c => c.Value<string>("type") == "text").Select(c => c.Value<string>("text")) ?? Enumerable.Empty<string>());
            var data = result["structuredContent"] as JObject;
            if (data == null)
                try { data = JObject.Parse(text); }
                catch (JsonException) { data = new JObject(); }
            if (result.Value<bool?>("isError") == true)
                throw new TripoException($"Tripo Studio {tool}: " + (text.Length > 0 ? text : data.ToString(Formatting.None)));
            return data;
        }

        /// <summary>Uploads an image (PNG, JPEG or WebP, ≤ 20 MB) and returns the key the modeling tools take.</summary>
        public static Task<string> UploadImage(byte[] bytes, string mediaType, CancellationToken ct) =>
            Upload("tripo_create_image_upload_grant", new JObject { ["content_type"] = mediaType, ["size_bytes"] = bytes.Length }, bytes, mediaType, ct);

        /// <summary>Uploads a model file (GLB, FBX, OBJ or STL, ≤ 100 MB) for tripo_import_model.</summary>
        public static Task<string> UploadModel(byte[] bytes, string format, CancellationToken ct) =>
            Upload("tripo_create_model_upload_grant", new JObject { ["format"] = format, ["size_bytes"] = bytes.Length }, bytes, "application/octet-stream", ct);

        static async Task<string> Upload(string grantTool, JObject grantArguments, byte[] bytes, string mediaType, CancellationToken ct)
        {
            var answer = await Call(grantTool, grantArguments, TimeSpan.FromSeconds(60), ct);
            var grant = answer["upload_grant"] as JObject ?? throw new TripoException("Tripo Studio gave no upload grant.");
            var url = grant.Value<string>("upload_url") ?? throw new TripoException("The upload grant has no upload_url.");
            using (var request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Content = new ByteArrayContent(bytes);
                request.Content.Headers.TryAddWithoutValidation("Content-Type", mediaType);
                foreach (var header in (grant["required_headers"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                {
                    if (header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Content.Headers.Remove(header.Name);
                        request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value.ToString());
                    }
                    else if (!request.Headers.TryAddWithoutValidation(header.Name, header.Value.ToString()))
                        request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value.ToString());
                }
                using (var response = await Http.SendAsync(request, ct))
                    if (!response.IsSuccessStatusCode)
                        throw new TripoException($"The upload failed (HTTP {(int)response.StatusCode}).");
            }
            return grant.Value<string>("object_key") ?? throw new TripoException("The upload grant has no object_key.");
        }

        /// <summary>Polls a model, export or motion task until it ends; returns the task on success.</summary>
        public static async Task<JObject> WaitForTask(JObject submitted, Action<string> report, TimeSpan timeout, CancellationToken ct, string getter = "tripo_get_model_task")
        {
            var task = submitted["task"] as JObject ?? submitted;
            var id = task.Value<string>("task_id") ?? throw new TripoException("Tripo Studio returned no task id: " + submitted.ToString(Formatting.None));
            var started = DateTime.UtcNow;
            string last = null;
            while (true)
            {
                var status = task.Value<string>("status");
                if (status == "success") return task;
                if (status == "fail" || status == "expire" || status == "cancel")
                    throw new TripoException($"The Tripo Studio task {id} ended as '{status}'.");
                if (status != last) { report?.Invoke($"Tripo Studio: {status ?? "waiting"}"); last = status; }
                if (DateTime.UtcNow - started > timeout)
                    throw new TripoException($"The Tripo Studio task {id} is still '{status}' after {timeout.TotalMinutes:0} minutes; it may still finish in Studio.");
                await Task.Delay(TimeSpan.FromSeconds(4), ct);
                task = (await Call(getter, new JObject { ["task_id"] = id }, TimeSpan.FromSeconds(60), ct))["task"] as JObject ?? task;
            }
        }

        static string Key(string what) => $"unity-{what}-" + Guid.NewGuid().ToString("N");

        static string FirstModel(JObject task) =>
            (task["model_ids"] as JArray)?.FirstOrDefault()?.ToString() ?? throw new TripoException("The task finished without a model.");

        /// <summary>The Tripo Studio model behind a project asset (written in info.json when Tripo made or rigged it), or null.</summary>
        public static string ModelIdOf(string assetPath)
        {
            var info = Path.Combine(Path.GetDirectoryName(assetPath) ?? "", "info.json");
            if (!File.Exists(info)) return null;
            try
            {
                var json = JObject.Parse(File.ReadAllText(info));
                return json.Value<string>("tripo_model_id")
                       ?? ((json.Value<string>("source") ?? "").StartsWith("Tripo Studio") ? json.Value<string>("request_id") : null);
            }
            catch (JsonException) { return null; }
        }

        /// <summary>A project model as a Tripo Studio model: the one Tripo made it from, or the file uploaded and imported (UVs kept).</summary>
        public static async Task<string> ModelFor(string assetPath, string fullPath, Action<string> report, CancellationToken ct)
        {
            var known = ModelIdOf(assetPath);
            if (known != null) return known;
            var format = Path.GetExtension(fullPath).TrimStart('.').ToLowerInvariant();
            if (!new[] { "glb", "fbx", "obj", "stl" }.Contains(format)) throw new TripoException("Tripo Studio takes GLB, FBX, OBJ or STL models.");
            report?.Invoke("Uploading the model to Tripo Studio");
            var key = await UploadModel(File.ReadAllBytes(fullPath), format, ct);
            var task = await WaitForTask(await Call("tripo_import_model", new JObject
            {
                ["resource_key"] = key,
                ["use_original_uv"] = true,
                ["idempotency_key"] = Key("import"),
            }, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(10), ct);
            return FirstModel(task);
        }

        /// <summary>Gives a model a skeleton (Mixamo naming, which Unity maps to Humanoid by itself); returns the rigged model.</summary>
        public static async Task<string> Rig(string modelId, string topology, Action<string> report, CancellationToken ct)
        {
            report?.Invoke("Tripo Studio: rigging");
            var task = await WaitForTask(await Call("tripo_rig_model", new JObject
            {
                ["source_model_id"] = modelId,
                ["topology"] = topology,
                ["spec"] = "mixamo",
                ["idempotency_key"] = Key("rig"),
            }, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(15), ct);
            return FirstModel(task);
        }

        public sealed class Motion
        {
            public string Id, Title, Topology, ActionType;
            public bool Loops
            {
                get
                {
                    var text = (Title + " " + ActionType + " " + Id).ToLowerInvariant();
                    if (text.Contains("jump") || text.Contains("stop") || text.Contains("turn") || text.Contains("attack") || text.Contains("death") || text.Contains("die")) return false;
                    return text.Contains("idle") || text.Contains("walk") || text.Contains("run") || text.Contains("jog") || text.Contains("dance") || text.Contains("loop") || text.Contains("swim") || text.Contains("fly");
                }
            }
        }

        static readonly Dictionary<string, List<Motion>> presetCache = new Dictionary<string, List<Motion>>();

        /// <summary>Tripo Studio's motion presets for a skeleton type (read once per editor session).</summary>
        public static async Task<List<Motion>> MotionPresets(string topology, CancellationToken ct)
        {
            if (presetCache.TryGetValue(topology ?? "", out var cached)) return cached;
            var list = new List<Motion>();
            string page = null;
            for (int i = 0; i < 20; i++)
            {
                var arguments = new JObject { ["page_size"] = 50 };
                if (!string.IsNullOrEmpty(topology)) arguments["topology"] = topology;
                if (page != null) arguments["page_token"] = page;
                var answer = await Call("tripo_list_motion_presets", arguments, TimeSpan.FromSeconds(60), ct);
                foreach (var m in (answer["motions"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    list.Add(new Motion { Id = m.Value<string>("motion_id"), Title = m.Value<string>("title"), Topology = m.Value<string>("topology"), ActionType = m.Value<string>("action_type") });
                page = answer.Value<string>("next_page_token");
                if (string.IsNullOrEmpty(page)) break;
            }
            presetCache[topology ?? ""] = list;
            return list;
        }

        /// <summary>Presets by exact id, then by title or action type containing the words.</summary>
        public static List<Motion> Match(List<Motion> presets, string words, int max)
        {
            words = (words ?? "").Trim();
            var exact = presets.Where(p => string.Equals(p.Id, words, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Title, words, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) return exact.Take(max).ToList();
            var parts = words.ToLowerInvariant().Split(new[] { ' ', ',', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
            return presets
                .Select(p => (p, score: parts.Count(w => (p.Title + " " + p.ActionType + " " + p.Id).ToLowerInvariant().Contains(w))))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score).ThenBy(x => x.p.Title.Length)
                .Select(x => x.p).Take(max).ToList();
        }

        /// <summary>Puts a preset motion on a rigged model; returns the task (its retarget_result has the clip's download link).</summary>
        public static async Task<JObject> Retarget(string riggedId, Motion motion, Action<string> report, CancellationToken ct)
        {
            report?.Invoke("Tripo Studio: animating " + motion.Title);
            return await WaitForTask(await Call("tripo_retarget_model", new JObject
            {
                ["source_model_id"] = riggedId,
                ["motion_source"] = "preset",
                ["motion_id"] = motion.Id,
                ["idempotency_key"] = Key("retarget"),
            }, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(10), ct);
        }

        /// <summary>Runs an image task (views, upscale) and downloads its pictures with their view labels.</summary>
        public static async Task<List<(byte[] bytes, string view)>> Images(string tool, JObject arguments, Action<string> report, CancellationToken ct)
        {
            arguments["idempotency_key"] = Key("image");
            var task = await WaitForTask(await Call(tool, arguments, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(10), ct, "tripo_get_image_task");
            var images = new List<(byte[], string)>();
            foreach (var id in (task["image_ids"] as JArray)?.Select(t => t.ToString()) ?? Enumerable.Empty<string>())
            {
                var image = (await Call("tripo_get_image_asset", new JObject { ["image_id"] = id }, TimeSpan.FromSeconds(60), ct))["image"] as JObject;
                var url = image?.Value<string>("download_url");
                if (url == null) continue;
                images.Add((await Download(url, ct), image.Value<string>("result_key")));
            }
            return images;
        }

        /// <summary>New textures on a model from a text prompt or a picture; returns the textured model.</summary>
        public static async Task<string> Texture(string modelId, string prompt, string imageKey, string quality, Action<string> report, CancellationToken ct)
        {
            var arguments = new JObject
            {
                ["source_model_id"] = modelId,
                ["texture_quality"] = quality,
                ["delight"] = true,
                ["idempotency_key"] = Key("texture"),
            };
            if (imageKey != null) arguments["image_key"] = imageKey;
            else arguments["prompt_text"] = prompt.Length > 2000 ? prompt.Substring(0, 2000) : prompt;
            report?.Invoke("Tripo Studio: texturing");
            var task = await WaitForTask(await Call("tripo_texture_model", arguments, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(15), ct);
            return FirstModel(task);
        }

        /// <summary>Exports a model (GLB, or FBX with embedded textures) and downloads the file.</summary>
        /// <param name="animations">Retarget task ids to bake into the file (GLB/FBX of a rigged model), in order.</param>
        public static async Task<(byte[] bytes, string fileName)> Export(string modelId, string format, Action<string> report, CancellationToken ct, IEnumerable<string> animations = null)
        {
            var arguments = new JObject
            {
                ["source_model_id"] = modelId,
                ["format"] = format,
                ["idempotency_key"] = Key("export"),
            };
            if (animations != null && animations.Any()) arguments["animations"] = new JArray(animations);
            if (format == "fbx") arguments["texture_packaging"] = "embedded";
            report?.Invoke("Tripo Studio: exporting " + format.ToUpperInvariant());
            var task = await WaitForTask(await Call("tripo_export_model", arguments, TimeSpan.FromMinutes(2), ct), report, TimeSpan.FromMinutes(10), ct);
            var exportId = task.Value<string>("export_id") ?? throw new TripoException("The export task gave no export_id.");
            var export = (await Call("tripo_get_model_export", new JObject { ["export_id"] = exportId }, TimeSpan.FromSeconds(60), ct))["export"] as JObject;
            var url = export?.Value<string>("download_url") ?? throw new TripoException("The export has no download link yet.");
            report?.Invoke("Downloading the model");
            return (await Download(url, ct), export.Value<string>("file_name"));
        }

        /// <summary>The model's preview picture, when Studio has one.</summary>
        public static async Task<byte[]> Preview(string modelId, CancellationToken ct)
        {
            try
            {
                var asset = await Call("tripo_get_model_asset", new JObject { ["model_id"] = modelId }, TimeSpan.FromSeconds(60), ct);
                var url = asset.SelectTokens("$..image_url").Select(t => t.ToString()).FirstOrDefault(u => u.StartsWith("http"));
                return url == null ? null : await Download(url, ct);
            }
            catch (TripoException) { return null; }
            catch (HttpRequestException) { return null; }
        }

        public static async Task<byte[]> Download(string url, CancellationToken ct)
        {
            using (var response = await Http.GetAsync(url, ct))
            {
                if (!response.IsSuccessStatusCode) throw new TripoException($"Download failed (HTTP {(int)response.StatusCode}).");
                return await response.Content.ReadAsByteArrayAsync();
            }
        }
    }
}
