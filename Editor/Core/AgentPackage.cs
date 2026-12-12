using UnityEditor.PackageManager;

namespace Sonsuzdongu.AIAgent
{
    /// <summary>Where this package is, asked from the Package Manager so a rename or move never breaks a path.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class AgentPackage
    {
        public const string Name = "com.sonsuzdongu.unityaiagent";
        static PackageInfo info;
        static bool looked;

        public static PackageInfo Info
        {
            get
            {
                if (!looked) { info = PackageInfo.FindForAssembly(typeof(AgentPackage).Assembly); looked = true; }
                return info;
            }
        }

        /// <summary>The package's asset path, e.g. "Packages/com.sonsuzdongu.unityaiagent".</summary>
        public static string AssetPath => Info?.assetPath ?? "Packages/" + Name;
    }
}
