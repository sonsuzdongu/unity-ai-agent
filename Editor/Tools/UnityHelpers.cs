using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Finds scene objects by hierarchy path ("Parent/Child") or instance id ("#1234").</summary>
    public static class ObjectResolver
    {
        // Ids are EntityIds turned into text (UnityCompat), so they work in Unity 6.3 and 6.7 alike.
        public static string IdOf(Object o) => UnityCompat.IdOf(o);
        static Object FromId(string id) => UnityCompat.FromId(id);

        public static IEnumerable<GameObject> Roots()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.prefabContentsRoot != null) yield return stage.prefabContentsRoot;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects()) yield return root;
            }
        }

        public static IEnumerable<GameObject> AllObjects()
        {
            foreach (var root in Roots())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    yield return t.gameObject;
        }

        public static string PathOf(GameObject go)
        {
            var sb = new StringBuilder(go.name);
            var t = go.transform.parent;
            while (t != null)
            {
                sb.Insert(0, t.name + "/");
                t = t.parent;
            }
            return sb.ToString();
        }

        public static string Describe(GameObject go) => go == null ? "(none)" : $"{PathOf(go)} #{IdOf(go)}";

        public static GameObject Find(string target, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(target)) { error = "no object given"; return null; }
            target = target.Trim();

            var idText = target.StartsWith("#") ? target.Substring(1) : target;
            if (UnityCompat.LooksLikeId(idText))
            {
                var id = idText;
                var byId = AsGameObject(FromId(id));
                if (byId != null) return byId;
                if (target.StartsWith("#"))
                {
                    error = $"no object with id #{id} (ids change when the editor restarts; call get_scene_hierarchy)";
                    return null;
                }
            }

            // "Path #1234" as printed by the tools
            int hash = target.LastIndexOf(" #", StringComparison.Ordinal);
            if (hash > 0 && UnityCompat.LooksLikeId(target.Substring(hash + 2)))
            {
                var trailingId = target.Substring(hash + 2);
                var byTrailingId = AsGameObject(FromId(trailingId));
                if (byTrailingId != null) return byTrailingId;
                target = target.Substring(0, hash).Trim();
            }

            var parts = target.Trim('/').Split('/');
            var found = new List<GameObject>();
            foreach (var root in Roots()) Match(root.transform, parts, 0, found);

            if (found.Count == 0 && parts.Length > 1)
            {
                // "SceneName/Root/Child"
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded || scene.name != parts[0]) continue;
                    var rest = parts.Skip(1).ToArray();
                    foreach (var root in scene.GetRootGameObjects()) Match(root.transform, rest, 0, found);
                }
            }

            if (found.Count == 0 && parts.Length == 1)
                found = AllObjects().Where(g => g.name == parts[0]).ToList();

            if (found.Count == 1) return found[0];
            if (found.Count > 1)
            {
                error = $"'{target}' matches {found.Count} objects: "
                        + string.Join(", ", found.Take(6).Select(Describe)) + ". Pass an id like #1234 instead.";
                return null;
            }
            error = $"no GameObject '{target}' in the open scenes. Call get_scene_hierarchy for names and ids.";
            return null;
        }

        static GameObject AsGameObject(Object o)
        {
            if (o is GameObject g) return g;
            if (o is Component c) return c.gameObject;
            return null;
        }

        static void Match(Transform t, string[] parts, int depth, List<GameObject> found)
        {
            if (t.name != parts[depth]) return;
            if (depth == parts.Length - 1)
            {
                found.Add(t.gameObject);
                return;
            }
            foreach (Transform child in t) Match(child, parts, depth + 1, found);
        }

        public static List<GameObject> FindMany(JToken targets, List<string> errors)
        {
            var list = new List<GameObject>();
            if (targets == null) return list;
            var names = targets.Type == JTokenType.Array ? targets.Values<string>() : new[] { targets.ToString() };
            foreach (var name in names)
            {
                var go = Find(name, out var error);
                if (go != null) { if (!list.Contains(go)) list.Add(go); }
                else errors.Add(error);
            }
            return list;
        }
    }

    public static class TypeResolver
    {
        public static Type FindComponentType(string name, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(name)) { error = "no component type given"; return null; }
            name = name.Trim();
            var all = TypeCache.GetTypesDerivedFrom<Component>();
            var matches = all.Where(t => !t.IsAbstract && !t.IsGenericType &&
                                         (string.Equals(t.FullName, name, StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                             .ToList();
            if (string.Equals(name, "Transform", StringComparison.OrdinalIgnoreCase)) return typeof(Transform);
            if (matches.Count == 0)
            {
                error = $"no component type '{name}'. If it is a new script, it must compile first (write_file reports the result).";
                return null;
            }
            return matches.FirstOrDefault(t => t.FullName == name || t.Name == name && t.Namespace == "UnityEngine")
                   ?? matches.FirstOrDefault(t => t.Name == name)
                   ?? matches.FirstOrDefault(t => t.Namespace != null && t.Namespace.StartsWith("UnityEngine"))
                   ?? matches[0];
        }

        public static Component FindComponent(GameObject go, string typeName, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(typeName) || typeName.Equals("Transform", StringComparison.OrdinalIgnoreCase))
                return go.transform;
            var components = go.GetComponents<Component>().Where(c => c != null).ToList();
            var match = components.FirstOrDefault(c => string.Equals(c.GetType().Name, typeName, StringComparison.OrdinalIgnoreCase)
                                                       || string.Equals(c.GetType().FullName, typeName, StringComparison.OrdinalIgnoreCase))
                        ?? components.FirstOrDefault(c => IsOrDerivesFrom(c.GetType(), typeName));
            if (match == null)
                error = $"{ObjectResolver.Describe(go)} has no {typeName}. It has: "
                        + string.Join(", ", components.Select(c => c.GetType().Name));
            return match;
        }

        public static bool IsOrDerivesFrom(Type type, string typeName)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    public static class ValueParser
    {
        static float F(JToken t) => t.Value<float>();

        public static bool TryVector(JToken token, int size, out Vector4 v, out string error)
        {
            v = Vector4.zero;
            error = null;
            float[] values = null;
            if (token is JArray a && a.Count >= size)
                values = a.Take(size).Select(F).ToArray();
            else if (token is JObject o)
            {
                var keys = new[] { "x", "y", "z", "w" };
                values = keys.Take(size).Select(k => o[k] != null ? F(o[k]) : 0f).ToArray();
            }
            else if (token != null && token.Type == JTokenType.String)
            {
                var pieces = token.ToString().Trim('(', ')', '[', ']').Split(',');
                if (pieces.Length >= size)
                    values = pieces.Take(size).Select(p => float.Parse(p.Trim(), CultureInfo.InvariantCulture)).ToArray();
            }
            else if (size == 1 && token != null && (token.Type == JTokenType.Float || token.Type == JTokenType.Integer))
                values = new[] { F(token) };

            if (values == null)
            {
                error = $"expected {size} numbers like [{string.Join(", ", Enumerable.Repeat("0", size))}]";
                return false;
            }
            for (int i = 0; i < size; i++) v[i] = values[i];
            return true;
        }

        public static bool TryVector3(JToken token, out Vector3 v, out string error)
        {
            var ok = TryVector(token, 3, out var v4, out error);
            v = v4;
            return ok;
        }

        public static bool TryColor(JToken token, out Color color, out string error)
        {
            color = Color.white;
            error = null;
            if (token == null) { error = "no color"; return false; }
            if (token.Type == JTokenType.String)
            {
                var s = token.ToString().Trim();
                if (s.Contains(","))
                    return TryColor(new JArray(s.Trim('(', ')', '[', ']').Split(',')
                        .Select(p => (JToken)float.Parse(p.Trim(), CultureInfo.InvariantCulture))), out color, out error);
                if (ColorUtility.TryParseHtmlString(s, out color)) return true;
                if (!s.StartsWith("#") && ColorUtility.TryParseHtmlString("#" + s, out color)) return true;
                error = $"'{s}' is not a color; use [r,g,b,a] (0-1), '#RRGGBB' or a name like 'red'";
                return false;
            }
            if (token is JArray a && a.Count >= 3)
            {
                var values = a.Select(F).ToArray();
                bool bytes = values.Any(x => x > 1f);
                float Div(float x) => bytes ? x / 255f : x;
                color = new Color(Div(values[0]), Div(values[1]), Div(values[2]), values.Length > 3 ? Div(values[3]) : 1f);
                return true;
            }
            if (token is JObject o)
            {
                color = new Color(o.Value<float?>("r") ?? 0, o.Value<float?>("g") ?? 0, o.Value<float?>("b") ?? 0, o.Value<float?>("a") ?? 1);
                return true;
            }
            error = "expected a color like [1, 0.5, 0, 1] or '#FF8800'";
            return false;
        }

        public static string Format(Vector3 v) => $"({v.x:0.###}, {v.y:0.###}, {v.z:0.###})";
    }

    public static class AssetHelpers
    {
        /// <summary>Loads the asset at a path, preferring a sub-asset of the wanted type ("Assets/Model.fbx:Body" picks by name).</summary>
        public static Object Load(string path, string wantedTypeName)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string subName = null;
            int colon = path.IndexOf(':', 2);
            if (colon > 0)
            {
                subName = path.Substring(colon + 1);
                path = path.Substring(0, colon);
            }
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);
            if (assets == null || assets.Length == 0)
            {
                var main = AssetDatabase.LoadMainAssetAtPath(path);
                return main;
            }
            IEnumerable<Object> pool = assets.Where(a => a != null);
            if (subName != null) pool = pool.Where(a => a.name == subName);
            if (!string.IsNullOrEmpty(wantedTypeName) && wantedTypeName != "Object")
            {
                var typed = pool.FirstOrDefault(a => TypeResolver.IsOrDerivesFrom(a.GetType(), wantedTypeName));
                if (typed != null) return typed;
                // a component on a prefab asset's root
                if (AssetDatabase.LoadMainAssetAtPath(path) is GameObject root)
                    return root.GetComponents<Component>().FirstOrDefault(x => x != null && TypeResolver.IsOrDerivesFrom(x.GetType(), wantedTypeName));
                return null;
            }
            return AssetDatabase.LoadMainAssetAtPath(path) ?? pool.FirstOrDefault();
        }

        /// <summary>Creates "Assets/A/B" folders as needed and returns the normalized folder path.</summary>
        public static string EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(folder)) return folder;
            var parts = folder.Split('/');
            var current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
            return folder;
        }

        public static bool IsInsideProject(string path, out string fullPath, out string error)
        {
            error = null;
            var root = Path.GetFullPath(Directory.GetCurrentDirectory());
            fullPath = Path.GetFullPath(Path.Combine(root, path));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                error = "the path must be inside the Unity project";
                return false;
            }
            return true;
        }

        public static Shader DefaultShader()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline != null && pipeline.defaultMaterial != null) return pipeline.defaultMaterial.shader;
            return Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        }

        public static void SetMainColor(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        /// <summary>Returns a material asset with this color, reusing one made earlier.</summary>
        public static Material ColorMaterial(Color color)
        {
            var hex = ColorUtility.ToHtmlStringRGBA(color);
            var folder = EnsureFolder("Assets/AIAgent/Materials");
            var path = $"{folder}/Color_{hex}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null) return existing;
            var material = new Material(DefaultShader()) { name = "Color_" + hex };
            SetMainColor(material, color);
            if (color.a < 1f) MakeTransparent(material);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        public static void MakeTransparent(Material m)
        {
            if (m.HasProperty("_Surface"))
            {
                // URP Lit
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
            }
        }
    }

    /// <summary>Reads and writes serialized properties, so any component field can be set through Undo.</summary>
    public static class PropertyWriter
    {
        public static SerializedProperty FindProperty(SerializedObject so, string name)
        {
            var sp = so.FindProperty(name);
            if (sp != null) return sp;
            if (!name.StartsWith("m_") && name.Length > 0)
            {
                sp = so.FindProperty("m_" + char.ToUpperInvariant(name[0]) + name.Substring(1));
                if (sp != null) return sp;
            }
            var wanted = Normalize(name);
            var it = so.GetIterator();
            bool enter = true;
            while (it.NextVisible(enter))
            {
                enter = false;
                if (Normalize(it.name) == wanted || Normalize(it.displayName) == wanted)
                    return it.Copy();
            }
            return null;
        }

        static string Normalize(string s)
        {
            if (s == null) return "";
            if (s.StartsWith("m_")) s = s.Substring(2);
            return new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        /// <summary>Applies every property; returns one line per property.</summary>
        public static List<string> Apply(Object target, JObject properties, out bool anyFailed)
        {
            var lines = new List<string>();
            anyFailed = false;
            var so = new SerializedObject(target);
            var viaReflection = new List<JProperty>();
            foreach (var p in properties.Properties())
            {
                var sp = FindProperty(so, p.Name);
                if (sp == null)
                {
                    viaReflection.Add(p);
                    continue;
                }
                if (Set(sp, p.Value, out var error)) lines.Add($"{p.Name} → {sp.propertyPath} = {Format(sp)}");
                else { lines.Add($"{p.Name}: FAILED ({error})"); anyFailed = true; }
            }
            so.ApplyModifiedProperties();

            foreach (var p in viaReflection)
            {
                if (TrySetMember(target, p.Name, p.Value, out var error)) lines.Add($"{p.Name} = {p.Value.ToString(Newtonsoft.Json.Formatting.None)} (C# property)");
                else { lines.Add($"{p.Name}: FAILED ({error})"); anyFailed = true; }
            }
            return lines;
        }

        public static bool Set(SerializedProperty sp, JToken value, out string error)
        {
            error = null;
            try
            {
                switch (sp.propertyType)
                {
                    case SerializedPropertyType.Integer:
                        if (sp.type == "long" || sp.type == "ulong") sp.longValue = value.Value<long>();
                        else sp.intValue = value.Value<int>();
                        return true;
                    case SerializedPropertyType.Boolean:
                        sp.boolValue = value.Value<bool>();
                        return true;
                    case SerializedPropertyType.Float:
                        if (sp.type == "double") sp.doubleValue = value.Value<double>();
                        else sp.floatValue = value.Value<float>();
                        return true;
                    case SerializedPropertyType.String:
                        sp.stringValue = value.Type == JTokenType.Null ? "" : value.ToString();
                        return true;
                    case SerializedPropertyType.Color:
                        if (!ValueParser.TryColor(value, out var color, out error)) return false;
                        sp.colorValue = color;
                        return true;
                    case SerializedPropertyType.Enum:
                        return SetEnum(sp, value, out error);
                    case SerializedPropertyType.LayerMask:
                        if (value.Type == JTokenType.Integer) sp.intValue = value.Value<int>();
                        else
                        {
                            var names = value.Type == JTokenType.Array ? value.Values<string>().ToArray() : value.ToString().Split(',').Select(s => s.Trim()).ToArray();
                            sp.intValue = LayerMask.GetMask(names);
                        }
                        return true;
                    case SerializedPropertyType.Vector2:
                    {
                        if (!ValueParser.TryVector(value, 2, out var v, out error)) return false;
                        sp.vector2Value = v;
                        return true;
                    }
                    case SerializedPropertyType.Vector3:
                    {
                        if (!ValueParser.TryVector(value, 3, out var v, out error)) return false;
                        sp.vector3Value = v;
                        return true;
                    }
                    case SerializedPropertyType.Vector4:
                    {
                        if (!ValueParser.TryVector(value, 4, out var v, out error)) return false;
                        sp.vector4Value = v;
                        return true;
                    }
                    case SerializedPropertyType.Vector2Int:
                    {
                        if (!ValueParser.TryVector(value, 2, out var v, out error)) return false;
                        sp.vector2IntValue = new Vector2Int(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.y));
                        return true;
                    }
                    case SerializedPropertyType.Vector3Int:
                    {
                        if (!ValueParser.TryVector(value, 3, out var v, out error)) return false;
                        sp.vector3IntValue = new Vector3Int(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.y), Mathf.RoundToInt(v.z));
                        return true;
                    }
                    case SerializedPropertyType.Quaternion:
                    {
                        if (value is JArray q && q.Count == 4)
                        {
                            ValueParser.TryVector(value, 4, out var v4, out error);
                            sp.quaternionValue = new Quaternion(v4.x, v4.y, v4.z, v4.w);
                            return true;
                        }
                        if (!ValueParser.TryVector(value, 3, out var euler, out error)) return false;
                        sp.quaternionValue = Quaternion.Euler(euler);
                        return true;
                    }
                    case SerializedPropertyType.Rect:
                    {
                        if (!ValueParser.TryVector(value, 4, out var v, out error)) return false;
                        sp.rectValue = new Rect(v.x, v.y, v.z, v.w);
                        return true;
                    }
                    case SerializedPropertyType.ArraySize:
                        sp.intValue = value.Value<int>();
                        return true;
                    case SerializedPropertyType.ObjectReference:
                        return SetReference(sp, value, out error);
                    case SerializedPropertyType.Generic:
                        if (sp.isArray && value is JArray items)
                        {
                            sp.arraySize = items.Count;
                            for (int i = 0; i < items.Count; i++)
                                if (!Set(sp.GetArrayElementAtIndex(i), items[i], out error)) { error = $"[{i}]: {error}"; return false; }
                            return true;
                        }
                        if (value is JObject fields)
                        {
                            foreach (var f in fields.Properties())
                            {
                                var child = sp.FindPropertyRelative(f.Name) ?? sp.FindPropertyRelative("m_" + f.Name);
                                if (child == null) { error = $"no field '{f.Name}' in {sp.type}"; return false; }
                                if (!Set(child, f.Value, out error)) { error = $"{f.Name}: {error}"; return false; }
                            }
                            return true;
                        }
                        error = $"{sp.propertyPath} is a {sp.type}; pass an array for lists or an object for its fields";
                        return false;
                    default:
                        error = $"setting {sp.propertyType} properties is not supported; use execute_csharp";
                        return false;
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        static bool SetEnum(SerializedProperty sp, JToken value, out string error)
        {
            error = null;
            if (value.Type == JTokenType.Integer)
            {
                sp.intValue = value.Value<int>();
                return true;
            }
            var wanted = Normalize(value.ToString());
            for (int i = 0; i < sp.enumNames.Length; i++)
            {
                if (Normalize(sp.enumNames[i]) == wanted || Normalize(sp.enumDisplayNames[i]) == wanted)
                {
                    sp.enumValueIndex = i;
                    return true;
                }
            }
            error = $"'{value}' is not one of: {string.Join(", ", sp.enumNames)}";
            return false;
        }

        static string ReferenceTypeName(SerializedProperty sp)
        {
            // "PPtr<$Material>" → "Material"
            var t = sp.type;
            if (t.StartsWith("PPtr<")) t = t.Substring(5).TrimEnd('>').TrimStart('$');
            return t;
        }

        static bool SetReference(SerializedProperty sp, JToken value, out string error)
        {
            error = null;
            var text = value.Type == JTokenType.Null ? "" : value.ToString().Trim();
            if (text == "" || text == "null" || text == "none")
            {
                sp.objectReferenceValue = null;
                return true;
            }
            var typeName = ReferenceTypeName(sp);
            Object candidate;
            if (text.StartsWith("Assets/") || text.StartsWith("Packages/"))
            {
                candidate = AssetHelpers.Load(text, typeName);
                if (candidate == null) { error = $"no {typeName} at '{text}'"; return false; }
            }
            else
            {
                var go = ObjectResolver.Find(text, out error);
                if (go == null) return false;
                if (typeName == "GameObject" || typeName == "Object") candidate = go;
                else
                {
                    candidate = go.GetComponents<Component>().FirstOrDefault(c => c != null && TypeResolver.IsOrDerivesFrom(c.GetType(), typeName));
                    if (candidate == null) { error = $"{ObjectResolver.Describe(go)} has no {typeName}"; return false; }
                }
            }
            sp.objectReferenceValue = candidate;
            if (sp.objectReferenceValue == null)
            {
                error = $"{candidate.name} ({candidate.GetType().Name}) does not fit a {typeName} field";
                return false;
            }
            return true;
        }

        static bool TrySetMember(Object target, string name, JToken value, out string error)
        {
            error = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase;
            var type = target.GetType();
            var property = type.GetProperty(name, flags);
            var field = property == null ? type.GetField(name, flags) : null;
            if (property == null && field == null)
            {
                error = $"{type.Name} has no property '{name}'. Call inspect_object to see its fields.";
                return false;
            }
            if (property != null && (!property.CanWrite || property.GetSetMethod() == null))
            {
                error = $"{type.Name}.{property.Name} is read-only";
                return false;
            }
            var memberType = property != null ? property.PropertyType : field.FieldType;
            if (!TryConvert(value, memberType, out var converted, out error)) return false;
            Undo.RecordObject(target, "AI Agent: set " + name);
            if (property != null) property.SetValue(target, converted);
            else field.SetValue(target, converted);
            EditorUtility.SetDirty(target);
            return true;
        }

        public static bool TryConvert(JToken value, Type type, out object result, out string error)
        {
            result = null;
            error = null;
            try
            {
                if (type == typeof(Vector3)) { var ok = ValueParser.TryVector3(value, out var v, out error); result = v; return ok; }
                if (type == typeof(Vector2)) { var ok = ValueParser.TryVector(value, 2, out var v, out error); result = (Vector2)v; return ok; }
                if (type == typeof(Vector4)) { var ok = ValueParser.TryVector(value, 4, out var v, out error); result = v; return ok; }
                if (type == typeof(Color)) { var ok = ValueParser.TryColor(value, out var c, out error); result = c; return ok; }
                if (type == typeof(Quaternion)) { var ok = ValueParser.TryVector3(value, out var e, out error); result = Quaternion.Euler(e); return ok; }
                if (type.IsEnum)
                {
                    result = value.Type == JTokenType.Integer ? System.Enum.ToObject(type, value.Value<int>()) : System.Enum.Parse(type, value.ToString(), true);
                    return true;
                }
                if (typeof(Object).IsAssignableFrom(type))
                {
                    var text = value.ToString();
                    if (text.StartsWith("Assets/") || text.StartsWith("Packages/")) result = AssetHelpers.Load(text, type.Name);
                    else
                    {
                        var go = ObjectResolver.Find(text, out error);
                        if (go == null) return false;
                        result = type == typeof(GameObject) ? (object)go : go.GetComponent(type);
                    }
                    if (result == null) { error = $"nothing of type {type.Name} at '{text}'"; return false; }
                    return true;
                }
                result = value.ToObject(type);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        public static string Format(SerializedProperty sp)
        {
            switch (sp.propertyType)
            {
                case SerializedPropertyType.Integer: return sp.type == "long" ? sp.longValue.ToString() : sp.intValue.ToString();
                case SerializedPropertyType.Boolean: return sp.boolValue ? "true" : "false";
                case SerializedPropertyType.Float: return sp.floatValue.ToString("0.####", CultureInfo.InvariantCulture);
                case SerializedPropertyType.String: return "\"" + Shorten(sp.stringValue, 120) + "\"";
                case SerializedPropertyType.Color:
                {
                    var c = sp.colorValue;
                    return $"RGBA({c.r:0.##}, {c.g:0.##}, {c.b:0.##}, {c.a:0.##})";
                }
                case SerializedPropertyType.ObjectReference:
                {
                    var o = sp.objectReferenceValue;
                    if (o == null) return "None";
                    var path = AssetDatabase.GetAssetPath(o);
                    if (!string.IsNullOrEmpty(path)) return $"{o.name} ({o.GetType().Name}, {path})";
                    if (o is GameObject g) return ObjectResolver.Describe(g);
                    if (o is Component c) return $"{c.GetType().Name} on {ObjectResolver.Describe(c.gameObject)}";
                    return $"{o.name} ({o.GetType().Name})";
                }
                case SerializedPropertyType.Enum:
                    return sp.enumValueIndex >= 0 && sp.enumValueIndex < sp.enumDisplayNames.Length
                        ? sp.enumDisplayNames[sp.enumValueIndex]
                        : sp.intValue.ToString();
                case SerializedPropertyType.LayerMask: return $"mask {sp.intValue}";
                case SerializedPropertyType.Vector2: return sp.vector2Value.ToString();
                case SerializedPropertyType.Vector3: return ValueParser.Format(sp.vector3Value);
                case SerializedPropertyType.Vector4: return sp.vector4Value.ToString();
                case SerializedPropertyType.Vector2Int: return sp.vector2IntValue.ToString();
                case SerializedPropertyType.Vector3Int: return sp.vector3IntValue.ToString();
                case SerializedPropertyType.Quaternion: return "euler " + ValueParser.Format(sp.quaternionValue.eulerAngles);
                case SerializedPropertyType.Rect: return sp.rectValue.ToString();
                case SerializedPropertyType.Bounds: return sp.boundsValue.ToString();
                case SerializedPropertyType.ArraySize: return sp.intValue.ToString();
                case SerializedPropertyType.Generic:
                    if (sp.isArray) return $"{sp.type} list, {sp.arraySize} items";
                    return "{" + sp.type + "}";
                default:
                    return sp.propertyType.ToString();
            }
        }

        static string Shorten(string s, int max) => s == null ? "" : s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
