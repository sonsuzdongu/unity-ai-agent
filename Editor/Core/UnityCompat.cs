using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sonsuzdongu.AIAgent
{
    /// <summary>
    /// The Unity APIs that differ between 6.3 and 6.7, in one place. Unity 6.7 replaced int instance ids with EntityId
    /// (the int casts and the old calls no longer compile) and renamed a few calls. AIAGENT_UNITY_6_7 comes from the
    /// assembly definition's version defines (Unity 6000.7 or newer).
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class UnityCompat
    {
        /// <summary>The object's id as text, the "#id" the tools print and the model types back.</summary>
        public static string IdOf(Object o)
        {
            if (o == null) return "0";
#if AIAGENT_UNITY_6_7
            return EntityId.ToULong(o.GetEntityId()).ToString(CultureInfo.InvariantCulture);
#else
            return ((int)o.GetEntityId()).ToString(CultureInfo.InvariantCulture);
#endif
        }

        /// <summary>The object with an id printed by IdOf, or null.</summary>
        public static Object FromId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
#if AIAGENT_UNITY_6_7
            return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                ? EditorUtility.EntityIdToObject(EntityId.FromULong(id))
                : null;
#else
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                ? EditorUtility.EntityIdToObject((EntityId)id)
                : null;
#endif
        }

        /// <summary>Whether text has the shape of an id (digits, a minus sign before Unity 6.7).</summary>
        public static bool LooksLikeId(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
#if AIAGENT_UNITY_6_7
            return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
#else
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
#endif
        }

        public static bool IsLoadingPreview(Object o) => o != null && AssetPreview.IsLoadingAssetPreview(o.GetEntityId());

        /// <summary>A reference field that points at something that no longer exists (shown as "Missing" in the Inspector).</summary>
        public static bool IsMissingReference(SerializedProperty property)
        {
            if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue != null) return false;
#if AIAGENT_UNITY_6_7
            return property.objectReferenceEntityIdValue.IsValid();
#else
#pragma warning disable 618
            return property.objectReferenceInstanceIDValue != 0;
#pragma warning restore 618
#endif
        }

        /// <summary>Every loaded object of a type, in no particular order.</summary>
        public static T[] FindAll<T>(bool includeInactive = false) where T : Object
        {
            var inactive = includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude;
#if AIAGENT_UNITY_6_7
            return Object.FindObjectsByType<T>(inactive);
#else
            return Object.FindObjectsByType<T>(inactive, FindObjectsSortMode.None);
#endif
        }

        /// <summary>Imports a .unitypackage without the import dialog.</summary>
        public static void ImportPackage(string path)
        {
#if AIAGENT_UNITY_6_7
            UnityEditor.AssetPackage.Package.Import(path, false);
#else
            AssetDatabase.ImportPackage(path, false);
#endif
        }

        /// <summary>Emission that lights other objects in realtime GI.</summary>
        public static MaterialGlobalIlluminationFlags RealtimeEmission =>
#if AIAGENT_UNITY_6_7
            MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
#else
            MaterialGlobalIlluminationFlags.RealtimeEmissive;
#endif

        /// <summary>The assemblies loaded in the editor (Unity 6.7 asks for its own API, ready for CoreCLR).</summary>
        public static IEnumerable<Assembly> LoadedAssemblies()
        {
#if AIAGENT_UNITY_6_7
            return UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
            return System.AppDomain.CurrentDomain.GetAssemblies();
#endif
        }

        /// <summary>Where an assembly was loaded from, or "" for in-memory ones.</summary>
        public static string PathOf(Assembly assembly)
        {
            try
            {
#if AIAGENT_UNITY_6_7
                return assembly.GetLoadedAssemblyPath() ?? "";
#else
                return assembly.Location ?? "";
#endif
            }
            catch (System.NotSupportedException) { return ""; }
        }

        /// <summary>Loads a compiled snippet.</summary>
        public static Assembly LoadBytes(byte[] image)
        {
#if AIAGENT_UNITY_6_7
            return UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(image);
#else
            return Assembly.Load(image);
#endif
        }

        /// <summary>Whether an assembly with this name is loaded (e.g. "glTFast.Editor").</summary>
        public static bool HasAssembly(string name)
        {
            foreach (var assembly in LoadedAssemblies())
                if (assembly.GetName().Name == name) return true;
            return false;
        }

        /// <summary>How snippets should list objects in this Unity version (for the execute_csharp example).</summary>
        public const string FindExample =
#if AIAGENT_UNITY_6_7
            "Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude)";
#else
            "Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None)";
#endif
    }
}
