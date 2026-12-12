using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Sonsuzdongu.AIAgent.Tools
{
    public sealed class GeneratedAsset
    {
        public string Folder;
        /// <summary>The model, or the audio clip when IsAudio.</summary>
        public string ModelPath;
        public bool IsAudio;
        /// <summary>A generated picture or material (texture, skybox, icon, image).</summary>
        public bool IsImage;
        public string PreviewPath;
        public string Name;
        public string Prompt;
        public DateTime Created;
    }

    /// <summary>Models made by generation tools live in Assets/AIAgent/Generated/&lt;name&gt;-&lt;time&gt;/ with a preview and an info.json.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class GeneratedAssets
    {
        public const string Root = "Assets/AIAgent/Generated";
        static readonly string[] ModelExtensions = { ".glb", ".gltf", ".fbx", ".prefab", ".obj" };
        static readonly string[] AudioExtensions = { ".wav", ".mp3", ".ogg" };

        public static string NewFolder(string name)
        {
            var slug = new string((name ?? "model").Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            if (slug.Length == 0) slug = "model";
            if (slug.Length > 40) slug = slug.Substring(0, 40).Trim('-');
            var folder = $"{Root}/{slug}-{DateTime.Now:yyyyMMdd-HHmmss}";
            AssetHelpers.EnsureFolder(folder);
            return folder;
        }

        public static List<GeneratedAsset> List(int max = 40)
        {
            var list = new List<GeneratedAsset>();
            if (!AssetDatabase.IsValidFolder(Root)) return list;
            foreach (var folder in AssetDatabase.GetSubFolders(Root))
            {
                var files = Directory.Exists(folder) ? Directory.GetFiles(folder).Select(f => f.Replace('\\', '/')).ToList() : new List<string>();
                var model = files.FirstOrDefault(f => ModelExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
                var audio = model == null ? files.FirstOrDefault(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())) : null;
                string image = null;
                if (model == null && audio == null)
                {
                    // Images name their main asset (the material of a texture) in info.json.
                    try
                    {
                        var infoPath = Path.Combine(folder, "info.json");
                        if (File.Exists(infoPath)) image = JObject.Parse(File.ReadAllText(infoPath)).Value<string>("main");
                    }
                    catch (Exception) { /* not an image folder */ }
                    if (image != null && !File.Exists(image)) image = null;
                }
                if (model == null && audio == null && image == null) continue;
                var item = new GeneratedAsset
                {
                    Folder = folder,
                    ModelPath = model ?? audio ?? image,
                    IsAudio = model == null && audio != null,
                    IsImage = image != null,
                    Name = Path.GetFileName(folder),
                    Created = Directory.GetCreationTime(folder),
                };
                var preview = Directory.GetFiles(folder).Select(f => f.Replace('\\', '/'))
                    .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == "preview");
                item.PreviewPath = preview;
                var info = Path.Combine(folder, "info.json");
                if (File.Exists(info))
                {
                    try
                    {
                        var json = JObject.Parse(File.ReadAllText(info));
                        item.Name = json.Value<string>("name") ?? item.Name;
                        item.Prompt = json.Value<string>("prompt");
                    }
                    catch (Exception) { /* keep the folder name */ }
                }
                list.Add(item);
            }
            return list.OrderByDescending(a => a.Created).Take(max).ToList();
        }

        public static GameObject LoadModel(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path);

        /// <summary>Where a new object should go: the surface the Scene view looks at, or the ground plane in front of it.</summary>
        public static Vector3 DefaultSpot()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null && SceneView.sceneViews.Count > 0) view = SceneView.sceneViews[0] as SceneView;
            if (view == null || view.camera == null) return Vector3.zero;
            var ray = new Ray(view.camera.transform.position, view.camera.transform.forward);
            if (Physics.Raycast(ray, out var hit, 500f)) return hit.point;
            if (new Plane(Vector3.up, Vector3.zero).Raycast(ray, out var distance) && distance < 300f) return ray.GetPoint(distance);
            var pivot = view.pivot;
            pivot.y = 0f;
            return pivot;
        }

        public static Bounds? RendererBounds(GameObject go)
        {
            var renderers = go.GetComponentsInChildren<Renderer>().Where(r => !(r is ParticleSystemRenderer)).ToArray();
            if (renderers.Length == 0) return null;
            var bounds = renderers[0].bounds;
            foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
            return bounds;
        }

        /// <summary>Scales uniformly so the object is this tall (meters).</summary>
        public static void FitHeight(GameObject go, float height)
        {
            var bounds = RendererBounds(go);
            if (bounds == null || bounds.Value.size.y < 1e-5f || height <= 0f) return;
            go.transform.localScale *= height / bounds.Value.size.y;
        }

        /// <summary>Moves the object up or down so its lowest point rests at groundY.</summary>
        public static void RestOn(GameObject go, float groundY)
        {
            var bounds = RendererBounds(go);
            if (bounds == null) return;
            go.transform.position += Vector3.up * (groundY - bounds.Value.min.y);
        }

        /// <summary>Puts an instance of a model asset into the active scene, standing on the ground where the Scene view looks.</summary>
        public static GameObject PlaceInScene(GameObject asset, Vector3? at = null, float? height = null)
        {
            if (asset == null) return null;
            var spot = at ?? DefaultSpot();
            var go = (GameObject)PrefabUtility.InstantiatePrefab(asset, SceneManager.GetActiveScene());
            go.transform.position = spot;
            if (height.HasValue) FitHeight(go, height.Value);
            RestOn(go, spot.y);
            Undo.RegisterCreatedObjectUndo(go, "Place " + go.name);
            if (!EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(go.scene);
            Selection.activeGameObject = go;
            return go;
        }
    }
}
