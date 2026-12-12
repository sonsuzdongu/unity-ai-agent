using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Sonsuzdongu.AIAgent.Tools
{
    static class ReleaseFacts
    {
        public static NamedBuildTarget Named(string platform)
        {
            switch (platform)
            {
                case "android": return NamedBuildTarget.Android;
                case "ios": return NamedBuildTarget.iOS;
                case "webgl": return NamedBuildTarget.WebGL;
                default: return NamedBuildTarget.Standalone;
            }
        }

        public static string Current()
        {
            switch (EditorUserBuildSettings.activeBuildTarget)
            {
                case BuildTarget.Android: return "android";
                case BuildTarget.iOS: return "ios";
                case BuildTarget.WebGL: return "webgl";
                case BuildTarget.StandaloneOSX: return "mac";
                case BuildTarget.StandaloneLinux64: return "linux";
                default: return "windows";
            }
        }

        /// <summary>The game's own scripts (not editor code), for scanning what ships.</summary>
        public static IEnumerable<(string path, string[] lines)> RuntimeScripts()
        {
            foreach (var path in Directory.GetFiles("Assets", "*.cs", SearchOption.AllDirectories))
            {
                var p = path.Replace('\\', '/');
                if (p.Contains("/Editor/") || p.StartsWith("Assets/AIAgent/")) continue;
                string[] lines;
                try { lines = File.ReadAllLines(p); } catch (IOException) { continue; }
                yield return (p, lines);
            }
        }
    }

    /// <summary>Store readiness: settings, SDKs, signing and code patterns that get builds rejected.</summary>
    public sealed class ReleaseCheckTool : AgentTool
    {
        public override string Name => "release_check";
        public override string Description =>
            "Checks store readiness for a platform (android, ios, windows/mac/linux for Steam, webgl) and lists what would block or " +
            "get a submission rejected, with the store rule: ids, version and build numbers, icons, scenes, development build flag, " +
            "Android target SDK / AAB / IL2CPP ARM64 / keystore, iOS team id / usage descriptions / privacy manifests, the ad, IAP, " +
            "analytics and login SDKs in the project and what each one requires (consent, ATT, Restore Purchases, Sign in with Apple, " +
            "Data safety), debug or cheat code that would ship, AI-generated content to disclose and the credits file. Read-only. " +
            "Use it with the store-plan skill early, and before every submission.";
        public override JObject InputSchema => Schema(
            ("platform", OneOf("Default: the active build target.", "android", "ios", "windows", "mac", "linux", "webgl"), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        readonly List<(string mark, string text)> lines = new List<(string, string)>();
        void Ok(string text) => lines.Add(("✓", text));
        void Warn(string text) => lines.Add(("⚠", text));
        void Fail(string text) => lines.Add(("✗", text));

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            lines.Clear();
            var platform = input.Value<string>("platform") ?? ReleaseFacts.Current();
            var named = ReleaseFacts.Named(platform);
            bool mobile = platform == "android" || platform == "ios";

            // Identity and build
            var id = PlayerSettings.GetApplicationIdentifier(named);
            if (string.IsNullOrEmpty(id) || id.StartsWith("com.DefaultCompany") || id.StartsWith("com.Company") || id.Contains("DefaultCompany"))
                Fail($"Bundle id is the default ({id}). Pick the final one now: it cannot change after the first upload.");
            else Ok($"Bundle id {id}");
            if (PlayerSettings.companyName == "DefaultCompany") Warn("Company name is DefaultCompany (shown in some stores and paths).");
            Ok($"Version {PlayerSettings.bundleVersion}" + (platform == "android" ? $", version code {PlayerSettings.Android.bundleVersionCode}" :
                platform == "ios" ? $", build {PlayerSettings.iOS.buildNumber}" : "") + " (raise the build number for every upload).");
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).ToList();
            if (scenes.Count == 0) Fail("No scene in the build.");
            else if (scenes.Any(s => !File.Exists(s.path))) Fail("A build scene is missing: " + string.Join(", ", scenes.Where(s => !File.Exists(s.path)).Select(s => s.path)));
            else Ok($"{scenes.Count} scene(s) in the build, first {Path.GetFileNameWithoutExtension(scenes[0].path)}");
            if (EditorUserBuildSettings.development) Warn("Development Build is on: never submit a development build.");
            var icons = PlayerSettings.GetIcons(named, IconKind.Any);
            var defaultIcons = PlayerSettings.GetIcons(NamedBuildTarget.Unknown, IconKind.Any);
            if ((icons == null || icons.All(i => i == null)) && (defaultIcons == null || defaultIcons.All(i => i == null)))
                Fail("No app icon set (Project Settings › Player › Icon).");
            else Ok("App icon set");

            if (platform == "android") CheckAndroid(named);
            if (platform == "ios") CheckIos();
            if (!mobile && platform != "webgl")
            {
                if (PlayerSettings.productName.Length == 0) Fail("Product name is empty.");
                Ok($"Steam/PC: product {PlayerSettings.productName}; fullscreen mode {PlayerSettings.fullScreenMode}");
                Warn("Steam: declare controller support honestly, test on Steam Deck if you claim it, and build depots with SteamCMD.");
            }

            CheckSdks(platform);
            CheckCode(platform);
            CheckContent();

            var sb = new StringBuilder($"Release check for {platform}:\n");
            foreach (var group in new[] { "✗", "⚠", "✓" })
                foreach (var (mark, text) in lines.Where(l => l.mark == group))
                    sb.AppendLine($"{mark} {text}");
            var fails = lines.Count(l => l.mark == "✗");
            var warns = lines.Count(l => l.mark == "⚠");
            sb.AppendLine($"\n{fails} blocking, {warns} to review. Store rules change: confirm in the store console. The store-plan skill has the full risk list.");
            return Task.FromResult(ToolResult.Ok(sb.ToString().TrimEnd()));
        }

        void CheckAndroid(NamedBuildTarget named)
        {
            var target = PlayerSettings.Android.targetSdkVersion;
            if (target == AndroidSdkVersions.AndroidApiLevelAuto) Ok("Target SDK: Automatic (highest installed); Google Play needs API 36 for new apps and updates since 31 Aug 2026: make sure the installed SDK is 36+.");
            else if ((int)target < 36) Fail($"Target SDK is API {(int)target}; Google Play needs API 36 (Android 16) for new apps and updates since 31 Aug 2026.");
            else Ok($"Target SDK API {(int)target}");
            Ok($"Minimum SDK API {(int)PlayerSettings.Android.minSdkVersion}");
            if (PlayerSettings.GetScriptingBackend(named) != ScriptingImplementation.IL2CPP) Fail("Scripting backend is Mono: Google Play needs 64-bit, so use IL2CPP with ARM64.");
            else if ((PlayerSettings.Android.targetArchitectures & AndroidArchitecture.ARM64) == 0) Fail("ARM64 is not in Target Architectures (64-bit is required).");
            else Ok("IL2CPP with ARM64");
            if (!EditorUserBuildSettings.buildAppBundle) Warn("Build App Bundle (AAB) is off: Google Play takes AAB for new apps.");
            else Ok("App Bundle (AAB)");
            if (!PlayerSettings.Android.useCustomKeystore) Warn("No release keystore: debug-signed builds cannot go to Google Play. Make one and back it up (losing it means a new app).");
            else if (!File.Exists(PlayerSettings.Android.keystoreName)) Fail($"The keystore file is missing: {PlayerSettings.Android.keystoreName}");
            else Ok("Release keystore set (its passwords are not saved in the project: enter them before building)");
            Warn("Google Play: personal developer accounts made after 13 Nov 2023 need a closed test with 12+ testers for 14 days before production. Plan it.");
            Warn("Google Play: fill Data safety from every SDK's data, the content rating questionnaire, and the ads declaration.");
        }

        void CheckIos()
        {
            if (string.IsNullOrEmpty(PlayerSettings.iOS.appleDeveloperTeamID)) Warn("No Apple team id (Player › iOS › Signing): Xcode will ask for it.");
            else Ok("Apple team id set");
            Ok($"Minimum iOS {PlayerSettings.iOS.targetOSVersionString}");
            Warn("App Store uploads must be built with Xcode 26 / iOS 26 SDK or later (since April 2026).");
            var code = string.Join("\n", ReleaseFacts.RuntimeScripts().Select(s => string.Join("\n", s.lines)));
            void Usage(string api, string what, string value)
            {
                if (!Regex.IsMatch(code, api)) return;
                if (string.IsNullOrWhiteSpace(value)) Fail($"The code uses the {what} but its usage description is empty (Player › iOS): rejected at upload.");
                else Ok($"{what} usage description set");
            }
            Usage(@"WebCamTexture", "camera", PlayerSettings.iOS.cameraUsageDescription);
            Usage(@"Microphone\.", "microphone", PlayerSettings.iOS.microphoneUsageDescription);
            Usage(@"Input\.location|LocationService", "location", PlayerSettings.iOS.locationUsageDescription);
            if (Regex.IsMatch(code, @"ATTrackingManager|RequestAuthorizationTracking|AppTrackingTransparency"))
                Warn("The code asks for tracking (ATT): add NSUserTrackingUsageDescription to Info.plist and fill the privacy labels.");
            var manifests = Directory.GetFiles("Assets", "PrivacyInfo.xcprivacy", SearchOption.AllDirectories);
            if (manifests.Length == 0) Warn("No PrivacyInfo.xcprivacy in Assets: Unity adds its own, but third-party SDKs (ads, analytics) need theirs in the Xcode build.");
            else Ok($"{manifests.Length} privacy manifest(s) found");
            Warn("Export compliance: if the game only uses HTTPS, set ITSAppUsesNonExemptEncryption = NO (Info.plist) to skip the question at every upload.");
        }

        void CheckSdks(string platform)
        {
            var manifest = File.Exists("Packages/manifest.json") ? File.ReadAllText("Packages/manifest.json") : "";
            bool Has(params string[] marks) => marks.Any(m => manifest.Contains(m) || Directory.Exists("Assets/" + m));
            bool ads = Has("com.unity.ads", "com.unity.services.levelplay", "GoogleMobileAds", "com.google.ads.mobile", "LevelPlay", "IronSource", "AppLovin", "MaxSdk");
            bool iap = Has("com.unity.purchasing");
            bool analytics = Has("com.unity.services.analytics", "Firebase", "com.google.firebase", "GameAnalytics", "AppsFlyer", "FacebookSDK");
            bool steam = Has("com.rlabrecque.steamworks.net", "Steamworks.NET", "Plugins/Steamworks.NET");
            var code = string.Join("\n", ReleaseFacts.RuntimeScripts().Select(s => string.Join("\n", s.lines)));
            if (ads)
            {
                Warn("Ads SDK found: EEA/UK consent form (e.g. Google UMP); on iOS either ATT + tracking or tracking off with 'no tracking' labels; app-ads.txt on the developer website; ads declaration in Play Console.");
                if (platform == "ios") Warn("Ads on iOS: the SDK's privacy manifest must reach the Xcode build.");
            }
            if (iap)
            {
                Ok("Unity IAP found: digital goods go through the store's payment (Apple 3.1.1).");
                if (platform == "ios" && !Regex.IsMatch(code, "Restore", RegexOptions.IgnoreCase))
                    Fail("IAP on iOS without a Restore Purchases button in the code (Apple 3.1.1): add one.");
            }
            if (analytics) Warn("Analytics SDK found: count its data in the privacy labels / Data safety form; ask consent where the law needs it.");
            if (Regex.IsMatch(code, @"GoogleSignIn|FB\.LogIn|FacebookLogin|PlayGamesPlatform\.Instance\.Authenticate|Firebase\.Auth"))
            {
                if (platform == "ios" && !Regex.IsMatch(code, @"AppleAuth|SignInWithApple|ASAuthorization"))
                    Fail("Third-party login found without Sign in with Apple (Apple 4.8).");
                Warn("Accounts: the app must let players delete their account in the app (Apple 5.1.1(v), Google account deletion).");
            }
            if (steam) Ok("Steamworks.NET found (overlay, achievements).");
            if (!ads && !iap && !analytics) Ok("No ads, IAP or analytics SDK found: privacy labels can say 'no data collected' if that is true.");
        }

        void CheckCode(string platform)
        {
            var pattern = new Regex(@"\b(cheat\w*|god ?mode|unlock ?all\w*|debug ?menu|dev ?menu|test ?mode|skip ?level|free ?coins?)\b", RegexOptions.IgnoreCase);
            var hits = new List<string>();
            foreach (var (path, fileLines) in ReleaseFacts.RuntimeScripts())
            {
                bool guarded = false;
                for (int i = 0; i < fileLines.Length; i++)
                {
                    var line = fileLines[i];
                    if (line.TrimStart().StartsWith("#if") && (line.Contains("UNITY_EDITOR") || line.Contains("DEVELOPMENT_BUILD"))) guarded = true;
                    if (line.TrimStart().StartsWith("#endif")) guarded = false;
                    if (!guarded && pattern.IsMatch(line) && !line.TrimStart().StartsWith("//"))
                        if (hits.Count < 8) hits.Add($"{path}:{i + 1}: {line.Trim()}");
                }
            }
            if (hits.Count > 0)
                Fail("Code that looks like debug, cheat or test features ships in the build (Apple 2.3.1: hidden features; switched off is not enough, compile it out with #if UNITY_EDITOR || DEVELOPMENT_BUILD or move it to an Editor folder):\n    " + string.Join("\n    ", hits));
            else Ok("No debug, cheat or test-mode code found outside editor-only code");
        }

        void CheckContent()
        {
            var generated = Directory.Exists(GeneratedAssets.Root) ? Directory.GetDirectories(GeneratedAssets.Root).Length : 0;
            if (generated > 0)
                Warn($"{generated} AI-generated assets in {GeneratedAssets.Root} (models, sounds, voices, music): disclose pre-generated AI content in Steam's Content Survey, and keep their sources in the credits.");
            var credits = Directory.GetFiles(".", "CREDITS*", SearchOption.TopDirectoryOnly).Concat(Directory.GetFiles("Assets", "CREDITS*", SearchOption.AllDirectories)).ToList();
            if (credits.Count == 0) Warn("No CREDITS file: list every third-party asset, font, sound and AI service with its licence (and show credits in the game if a licence asks for it).");
            else Ok("Credits file: " + credits[0].Replace('\\', '/'));
            if (File.Exists("Assets/AIAgent/Docs/StorePlan.md")) Ok("Store plan: Assets/AIAgent/Docs/StorePlan.md");
            else Warn("No store plan yet (store-plan skill writes Assets/AIAgent/Docs/StorePlan.md).");
        }
    }

    public sealed class BuildGameTool : AgentTool
    {
        public override string Name => "build_game";
        public override string Description =>
            "Builds the game for a platform from the scenes in Build Settings into Builds/<Platform>/ (next to Assets, outside the " +
            "project's assets), then reports the result: errors, time, size and the biggest assets in the build. Android makes an AAB " +
            "(or an APK with apk: true for testing), iOS an Xcode project, PC an app folder, WebGL a web folder. Building for another " +
            "platform than the active one switches the editor to it first (all assets are reimported: slow). Save the scenes first: " +
            "unsaved changes are not built. The user is asked first. Run release_check before a store build.";
        public override JObject InputSchema => Schema(
            ("platform", OneOf("Default: the active build target.", "android", "ios", "windows", "mac", "linux", "webgl"), false),
            ("development", Bool("Development build (profiler, debug logs); never for the store. Default false."), false),
            ("apk", Bool("Android: an APK to install for testing instead of an AAB. Default false."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabelFor(JObject input)
        {
            var platform = input.Value<string>("platform") ?? ReleaseFacts.Current();
            return platform == ReleaseFacts.Current() ? $"Build {platform}" : $"Switch to {platform} and build";
        }
        public override string Summarize(JObject input) =>
            (input.Value<string>("platform") ?? ReleaseFacts.Current()) + (input.Value<bool?>("development") == true ? " · development" : "") + (input.Value<bool?>("apk") == true ? " · apk" : "");

        static (BuildTarget target, BuildTargetGroup group) Target(string platform)
        {
            switch (platform)
            {
                case "android": return (BuildTarget.Android, BuildTargetGroup.Android);
                case "ios": return (BuildTarget.iOS, BuildTargetGroup.iOS);
                case "mac": return (BuildTarget.StandaloneOSX, BuildTargetGroup.Standalone);
                case "linux": return (BuildTarget.StandaloneLinux64, BuildTargetGroup.Standalone);
                case "webgl": return (BuildTarget.WebGL, BuildTargetGroup.WebGL);
                default: return (BuildTarget.StandaloneWindows64, BuildTargetGroup.Standalone);
            }
        }

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (EditorApplication.isPlaying) return Task.FromResult(ToolResult.Error("Exit Play mode first."));
            var platform = input.Value<string>("platform") ?? ReleaseFacts.Current();
            var (target, group) = Target(platform);
            if (!BuildPipeline.IsBuildTargetSupported(group, target))
                return Task.FromResult(ToolResult.Error($"This Unity install cannot build for {platform}: add its Build Support module in Unity Hub (Installs › ⚙ › Add modules)."));
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled && File.Exists(s.path)).Select(s => s.path).ToArray();
            if (scenes.Length == 0) return Task.FromResult(ToolResult.Error("No scene in Build Settings."));
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Where(s => s.isDirty && scenes.Contains(s.path)).Select(s => s.path).ToList();
            if (dirty.Count > 0) return Task.FromResult(ToolResult.Error("Unsaved changes in build scenes would be left out: " + string.Join(", ", dirty) + ". Save them first (with the user's OK)."));

            bool dev = input.Value<bool?>("development") ?? false;
            bool apk = input.Value<bool?>("apk") ?? false;
            var product = new string(PlayerSettings.productName.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
            if (product.Length == 0) product = "Game";
            var stamp = $"{PlayerSettings.bundleVersion}{(dev ? "-dev" : "")}";
            var folder = Path.Combine("Builds", char.ToUpperInvariant(platform[0]) + platform.Substring(1));
            string location;
            switch (platform)
            {
                case "android": location = Path.Combine(folder, $"{product}-{stamp}.{(apk ? "apk" : "aab")}"); break;
                case "mac": location = Path.Combine(folder, $"{product}.app"); break;
                case "linux": location = Path.Combine(folder, product, $"{product}.x86_64"); break;
                case "windows": location = Path.Combine(folder, product, $"{product}.exe"); break;
                default: location = Path.Combine(folder, $"{product}-{stamp}"); break; // iOS Xcode project, WebGL site
            }
            Directory.CreateDirectory(Path.GetDirectoryName(location) ?? folder);

            var notes = new List<string>();
            bool oldBundle = EditorUserBuildSettings.buildAppBundle;
            if (platform == "android")
            {
                EditorUserBuildSettings.buildAppBundle = !apk;
                if (!dev && !PlayerSettings.Android.useCustomKeystore) notes.Add("Signed with the debug key: fine for testing, not for Google Play.");
                if (PlayerSettings.Android.useCustomKeystore && string.IsNullOrEmpty(PlayerSettings.Android.keystorePass))
                    return Task.FromResult(ToolResult.Error("The release keystore's passwords are not entered (Player › Android › Publishing Settings). Ask the user to type them there; never put them in a file."));
            }
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = location,
                target = target,
                targetGroup = group,
                options = dev ? BuildOptions.Development : BuildOptions.None,
            };
            context.Report($"Building for {platform} (the editor is busy until it ends)");
            BuildReport report;
            try { report = BuildPipeline.BuildPlayer(options); }
            finally { if (platform == "android" && apk) EditorUserBuildSettings.buildAppBundle = oldBundle; }

            var s = report.summary;
            var sb = new StringBuilder();
            sb.AppendLine($"Build {s.result} for {platform} in {s.totalTime.TotalMinutes:0.0} min: {location} ({s.totalSize / 1048576.0:0.0} MB).");
            var errors = report.steps.SelectMany(st => st.messages).Where(m => m.type == LogType.Error || m.type == LogType.Exception).Select(m => m.content.Split('\n')[0]).Distinct().Take(8).ToList();
            if (errors.Count > 0) sb.AppendLine("Errors:\n- " + string.Join("\n- ", errors));
            var biggest = report.packedAssets.SelectMany(p => p.contents)
                .GroupBy(c => c.sourceAssetPath).Select(g => (path: g.Key, size: g.Sum(c => (long)c.packedSize)))
                .Where(x => !string.IsNullOrEmpty(x.path)).OrderByDescending(x => x.size).Take(10).ToList();
            if (biggest.Count > 0)
                sb.AppendLine("Biggest assets in the build:\n" + string.Join("\n", biggest.Select(b => $"- {b.path}: {b.size / 1048576.0:0.0} MB")));
            foreach (var note in notes) sb.AppendLine(note);
            if (platform == "ios") sb.AppendLine("Open the Xcode project, set signing, then Product › Archive and upload (Xcode 26 / iOS 26 SDK or later).");
            if (!File.Exists(".gitignore") || !File.ReadAllText(".gitignore").Contains("Builds")) sb.AppendLine("Add Builds/ to .gitignore so builds stay out of version control.");
            var result = s.result == BuildResult.Succeeded ? ToolResult.Ok(sb.ToString().TrimEnd()) : ToolResult.Error(sb.ToString().TrimEnd());
            return Task.FromResult(result);
        }
    }
}
