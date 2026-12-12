using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class ReadConsoleTool : AgentTool
    {
        public override string Name => "read_console";
        public override string Description =>
            "Reads the newest messages of the Unity Console (errors, warnings, logs), newest last. Use it after play-testing or when something fails.";
        public override JObject InputSchema => Schema(
            ("types", Arr(OneOf("Message type.", "error", "warning", "log"), "Which types. Default all."), false),
            ("limit", Int("How many messages. Default 30."), false),
            ("contains", Str("Only messages containing this text."), false),
            ("clear", Bool("Clear the Console after reading."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        // UnityEditor.LogEntries is internal; reflection is the usual way to read the Console.
        static readonly Type EntriesType = typeof(Editor).Assembly.GetType("UnityEditor.LogEntries");
        static readonly Type EntryType = typeof(Editor).Assembly.GetType("UnityEditor.LogEntry");

        const int ErrorMask = 1 | 2 | 16 | 64 | 256 | 2048 | 131072 | 1048576 | 2097152 | 4194304;
        const int WarningMask = 128 | 512 | 4096;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (EntriesType == null || EntryType == null)
                return Task.FromResult(ToolResult.Error("this Unity version does not expose the Console entries"));

            var wanted = input["types"] is JArray t ? new HashSet<string>(t.Values<string>()) : new HashSet<string> { "error", "warning", "log" };
            int limit = input.Value<int?>("limit") ?? 30;
            var contains = input.Value<string>("contains");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            var found = new List<string>();
            try
            {
                EntriesType.GetMethod("StartGettingEntries", flags)?.Invoke(null, null);
                int count = (int)EntriesType.GetMethod("GetCount", flags).Invoke(null, null);
                var getEntry = EntriesType.GetMethod("GetEntryInternal", flags);
                var entry = Activator.CreateInstance(EntryType);
                var messageField = EntryType.GetField("message") ?? EntryType.GetField("condition");
                var modeField = EntryType.GetField("mode");
                for (int i = count - 1; i >= 0 && found.Count < limit; i--)
                {
                    getEntry.Invoke(null, new[] { (object)i, entry });
                    var message = messageField?.GetValue(entry) as string ?? "";
                    int mode = modeField != null ? (int)modeField.GetValue(entry) : 0;
                    var type = (mode & ErrorMask) != 0 ? "error" : (mode & WarningMask) != 0 ? "warning" : "log";
                    if (!wanted.Contains(type)) continue;
                    if (!string.IsNullOrEmpty(contains) && message.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var lines = message.Split('\n');
                    var shown = string.Join("\n    ", lines.Take(type == "error" ? 6 : 2));
                    if (shown.Length > 1500) shown = shown.Substring(0, 1500) + "…";
                    found.Add($"[{type}] {shown}");
                }
            }
            finally
            {
                EntriesType.GetMethod("EndGettingEntries", flags)?.Invoke(null, null);
            }

            if (input.Value<bool?>("clear") == true) EntriesType.GetMethod("Clear", flags)?.Invoke(null, null);
            found.Reverse();
            return Task.FromResult(ToolResult.Ok(found.Count == 0 ? "The Console has no matching messages." : string.Join("\n", found)));
        }
    }

    public sealed class CaptureViewTool : AgentTool
    {
        public override string Name => "capture_view";
        public override string Description =>
            "Takes a picture so you can see the result: 'scene' renders from the Scene view camera (optionally framed on objects first), " +
            "'game' renders from the main camera (what the player sees). Use it to check visual changes.";
        public override JObject InputSchema => Schema(
            ("view", OneOf("Which view.", "scene", "game"), true),
            ("focus", Arr(Str("Object path or #id."), "scene only: frame these objects first."), false),
            ("width", Int("Width in pixels. Default 1280, max 1920."), false),
            ("height", Int("Height in pixels. Default 720, max 1080."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            int width = Mathf.Clamp(input.Value<int?>("width") ?? 1280, 64, 1920);
            int height = Mathf.Clamp(input.Value<int?>("height") ?? 720, 64, 1080);

            Camera source = null;
            Bounds? frame = null;
            string description;

            if (input.Value<string>("view") == "game")
            {
                source = Camera.main;
                if (source == null)
                    source = UnityCompat.FindAll<Camera>()
                        .Where(c => c.enabled && c.gameObject.activeInHierarchy && c.targetTexture == null)
                        .OrderByDescending(c => c.depth).FirstOrDefault();
                if (source == null) return Task.FromResult(ToolResult.Error("the open scenes have no enabled camera"));
                description = $"Game view from {ObjectResolver.Describe(source.gameObject)}";
            }
            else
            {
                var errors = new List<string>();
                var targets = ObjectResolver.FindMany(input["focus"], errors);
                if (targets.Count > 0) frame = BoundsOf(targets);

                var view = SceneView.lastActiveSceneView;
                if (view == null && SceneView.sceneViews.Count > 0) view = SceneView.sceneViews[0] as SceneView;
                if (view != null)
                {
                    if (frame.HasValue) view.Frame(frame.Value, true);
                    source = view.camera;
                    description = $"Scene view from {ValueParser.Format(source.transform.position)} looking {ValueParser.Format(source.transform.forward)}";
                }
                else
                {
                    // No Scene view window: look at the focus objects (or the whole scene) from above and to the side.
                    if (!frame.HasValue) frame = BoundsOf(ObjectResolver.Roots().ToList());
                    description = "No Scene view open; rendered from a three-quarter view of " + (targets.Count > 0 ? "the focus objects" : "the scene");
                }
            }

            var data = Render(source, frame, width, height);
            var result = ToolResult.Ok($"{description}, {width}x{height}.");
            result.Images.Add(("image/jpeg", Convert.ToBase64String(data)));
            return Task.FromResult(result);
        }

        static Bounds BoundsOf(List<GameObject> objects)
        {
            var renderers = objects.SelectMany(g => g.GetComponentsInChildren<Renderer>()).Where(r => !(r is ParticleSystemRenderer)).ToList();
            var bounds = renderers.Count > 0 ? renderers[0].bounds : new Bounds(objects.Count > 0 ? objects[0].transform.position : Vector3.zero, Vector3.one);
            foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
            return bounds;
        }

        public static byte[] Render(Camera source, Bounds? frame, int width, int height)
        {
            // A hidden camera, so the user's camera and Scene view are left as they were.
            var holder = new GameObject("AI Agent Capture") { hideFlags = HideFlags.HideAndDontSave };
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D texture = null;
            try
            {
                var camera = holder.AddComponent<Camera>();
                if (source != null)
                {
                    camera.CopyFrom(source);
                    if (source.scene.IsValid()) camera.scene = source.scene;
                }
                else
                {
                    var b = frame ?? new Bounds(Vector3.zero, Vector3.one * 10);
                    camera.fieldOfView = 50;
                    float radius = Mathf.Max(b.extents.magnitude, 0.5f);
                    float distance = radius / Mathf.Sin(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.1f;
                    var direction = new Vector3(-1f, 0.8f, -1f).normalized;
                    camera.transform.position = b.center + direction * distance;
                    camera.transform.LookAt(b.center);
                    camera.nearClipPlane = Mathf.Max(0.01f, distance - radius * 3f);
                    camera.farClipPlane = distance + radius * 4f + 1000f;
                    camera.clearFlags = CameraClearFlags.Skybox;
                }
                camera.cameraType = CameraType.Game;
                camera.aspect = (float)width / height;
                camera.targetTexture = rt;
                camera.Render();

                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                texture = new Texture2D(width, height, TextureFormat.RGB24, false);
                texture.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                texture.Apply();
                RenderTexture.active = previous;
                return texture.EncodeToJPG(85);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(rt);
                if (texture != null) Object.DestroyImmediate(texture);
                Object.DestroyImmediate(holder);
            }
        }
    }
}
