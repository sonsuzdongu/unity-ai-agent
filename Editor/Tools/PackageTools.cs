using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Sonsuzdongu.AIAgent.Tools
{
    static class PackageRequests
    {
        public static async Task<T> Wait<T>(T request, CancellationToken token, int timeoutSeconds = 300) where T : Request
        {
            var started = DateTime.UtcNow;
            while (!request.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                if ((DateTime.UtcNow - started).TotalSeconds > timeoutSeconds) throw new TimeoutException("Package Manager did not answer in time.");
                await Task.Delay(100);
            }
            if (request.Status == StatusCode.Failure) throw new Exception(request.Error?.message ?? "Package Manager request failed.");
            return request;
        }

        public static bool Matches(PackageInfo p, string[] words)
        {
            var hay = $"{p.name} {p.displayName} {p.description} {string.Join(" ", p.keywords ?? new string[0])}".ToLowerInvariant();
            return words.All(w => hay.Contains(w));
        }
    }

    public sealed class ListPackagesTool : AgentTool
    {
        public override string Name => "list_packages";
        public override string Description =>
            "Without search: the packages installed in the project. With search: Unity registry packages matching the words " +
            "(e.g. 'probuilder', 'terrain', 'spline', 'animation rigging'), marking the ones already installed. Install with add_package.";
        public override JObject InputSchema => Schema(("search", Str("Words to look for in Unity's package registry."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var installed = (await PackageRequests.Wait(Client.List(true, false), context.Cancellation)).Result.ToList();
            var search = input.Value<string>("search");
            var sb = new StringBuilder();
            if (string.IsNullOrWhiteSpace(search))
            {
                sb.AppendLine($"{installed.Count} packages installed directly:");
                foreach (var p in installed.Where(p => !p.name.StartsWith("com.unity.modules.")).OrderBy(p => p.name))
                    sb.AppendLine($"  {p.name}@{p.version} — {p.displayName} ({p.source})");
                return ToolResult.Ok(sb.ToString());
            }

            context.Report("Searching Unity's package registry");
            var all = (await PackageRequests.Wait(Client.SearchAll(false), context.Cancellation)).Result;
            var words = search.ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            var found = all.Where(p => PackageRequests.Matches(p, words)).Take(20).ToList();
            if (found.Count == 0) return ToolResult.Ok($"No Unity registry package matches '{search}'.");
            foreach (var p in found)
            {
                var have = installed.FirstOrDefault(i => i.name == p.name);
                var description = (p.description ?? "").Replace("\n", " ");
                if (description.Length > 160) description = description.Substring(0, 160) + "…";
                sb.AppendLine($"{p.name}@{p.versions.recommended ?? p.versions.latestCompatible ?? p.version} — {p.displayName}{(have != null ? $" [installed {have.version}]" : "")}: {description}");
            }
            return ToolResult.Ok(sb.ToString());
        }
    }

    public sealed class AddPackageTool : AgentTool
    {
        public override string Name => "add_package";
        public override string Description =>
            "Installs a Unity package by name (e.g. 'com.unity.probuilder', or 'com.unity.probuilder@6.0.4'). The user is always asked first " +
            "with an Install button. Unity then resolves and compiles; the result arrives after that. Ask with ask_user before calling it " +
            "if the user has not asked for the package.";
        public override JObject InputSchema => Schema(
            ("package", Str("Package name, optionally @version."), true),
            ("reason", Str("One line shown to the user: why it is needed."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabel => "Install";
        public override bool AlwaysAsk(JObject input) => true;
        public override string Summarize(JObject input) =>
            input.Value<string>("package") + (input["reason"] != null ? " — " + input.Value<string>("reason") : "");

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var id = input.Value<string>("package").Trim();
            if (AgentSettings.Sandbox && (id.Contains(":") || id.Contains("/") || id.Contains("\\")))
                return ToolResult.Error("The sandbox only installs packages from Unity's registry by name, not from git URLs or folders.");
            if (EditorApplication.isPlaying) return ToolResult.Error("Exit play mode first.");
            context.Report("Installing " + id);
            AddRequest request;
            try { request = await PackageRequests.Wait(Client.Add(id), context.Cancellation, 900); }
            catch (Exception e) { return ToolResult.Error($"Could not install {id}: {e.Message}"); }
            var info = request.Result;
            var text = $"Installed {info.name}@{info.version} ({info.displayName}).";
            if (!context.Defer(DeferKind.Compile)) return ToolResult.Ok(text + " Unity compiles it after the pending play-mode change.");
            return new ToolResult { Text = text, Deferred = true };
        }
    }

    public sealed class SearchMyAssetsTool : AgentTool
    {
        public override string Name => "search_my_assets";
        public override string Description =>
            "Searches the user's Asset Store library on this computer: the packages from My Assets they have already downloaded " +
            "(Unity's Asset Store cache). Packages they own but never downloaded are not listed; they can download them in " +
            "Package Manager › My Assets. Import one with import_my_asset.";
        public override JObject InputSchema => Schema(("search", Str("Words to look for in the package, publisher or category name. Empty lists all."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public static string CacheRoot()
        {
            var env = Environment.GetEnvironmentVariable("ASSETSTORE_CACHE_PATH");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) return env;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            string path;
            if (Application.platform == RuntimePlatform.OSXEditor) path = Path.Combine(home, "Library", "Unity", "Asset Store-5.x");
            else if (Application.platform == RuntimePlatform.WindowsEditor)
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Unity", "Asset Store-5.x");
            else path = Path.Combine(home, ".local", "share", "unity3d", "Asset Store-5.x");
            return path;
        }

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var root = CacheRoot();
            if (!Directory.Exists(root))
                return Task.FromResult(ToolResult.Ok("No downloaded Asset Store packages on this computer (cache folder not found). The user can download owned packages in Package Manager › My Assets."));
            var words = (input.Value<string>("search") ?? "").ToLowerInvariant().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            var packages = Directory.GetFiles(root, "*.unitypackage", SearchOption.AllDirectories)
                .Select(f => (full: f, relative: f.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar).Replace('\\', '/')))
                .Where(p => words.All(w => p.relative.ToLowerInvariant().Contains(w)))
                .OrderBy(p => p.relative)
                .ToList();
            if (packages.Count == 0)
                return Task.FromResult(ToolResult.Ok(words.Length == 0 ? "The Asset Store cache is empty." : "No downloaded Asset Store package matches. The user may own more in Package Manager › My Assets (not downloaded yet)."));
            var sb = new StringBuilder($"{packages.Count} downloaded package(s) (publisher/category/name):\n");
            foreach (var p in packages.Take(60))
                sb.AppendLine($"  {p.relative}  ({new FileInfo(p.full).Length / 1048576.0:0.#} MB)");
            if (packages.Count > 60) sb.AppendLine($"  … {packages.Count - 60} more; narrow the search");
            return Task.FromResult(ToolResult.Ok(sb.ToString()));
        }
    }

    public sealed class ImportMyAssetTool : AgentTool
    {
        public override string Name => "import_my_asset";
        public override string Description =>
            "Imports a downloaded Asset Store package (a path as listed by search_my_assets) into the project. The user is always asked first. " +
            "Everything in the package is imported; the result arrives after Unity has compiled any scripts in it.";
        public override JObject InputSchema => Schema(("package", Str("Path as listed by search_my_assets, e.g. 'Publisher/3D ModelsProps/Some Pack.unitypackage'."), true));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabel => "Import";
        public override bool AlwaysAsk(JObject input) => true;
        public override string Summarize(JObject input) => input.Value<string>("package");

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var root = Path.GetFullPath(SearchMyAssetsTool.CacheRoot());
            var relative = input.Value<string>("package").Replace('\\', '/').TrimStart('/');
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar) || !full.EndsWith(".unitypackage") || !File.Exists(full))
                return ToolResult.Error("No such package in the Asset Store cache; use a path from search_my_assets.");
            if (EditorApplication.isPlaying) return ToolResult.Error("Exit play mode first.");

            var done = new TaskCompletionSource<string>();
            AssetDatabase.ImportPackageCallback completed = name => done.TrySetResult(null);
            AssetDatabase.ImportPackageFailedCallback failed = (name, message) => done.TrySetResult(message ?? "failed");
            AssetDatabase.ImportPackageCallback cancelled = name => done.TrySetResult("cancelled");
            AssetDatabase.importPackageCompleted += completed;
            AssetDatabase.importPackageFailed += failed;
            AssetDatabase.importPackageCancelled += cancelled;
            try
            {
                context.Report("Importing " + Path.GetFileNameWithoutExtension(full));
                UnityCompat.ImportPackage(full);
                var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(15), context.Cancellation));
                if (finished != done.Task) return ToolResult.Error("The import did not finish in time.");
                if (done.Task.Result != null) return ToolResult.Error("Import " + done.Task.Result);
            }
            finally
            {
                AssetDatabase.importPackageCompleted -= completed;
                AssetDatabase.importPackageFailed -= failed;
                AssetDatabase.importPackageCancelled -= cancelled;
            }
            var text = $"Imported {Path.GetFileNameWithoutExtension(full)}. Use find_assets to see what it added.";
            if (!context.Defer(DeferKind.Compile)) return ToolResult.Ok(text);
            return new ToolResult { Text = text, Deferred = true };
        }
    }

    public sealed class OpenAssetStorePageTool : AgentTool
    {
        public override string Name => "open_asset_store_page";
        public override string Description =>
            "Opens an Asset Store page (https://assetstore.unity.com/…) in the user's browser just to look at it, or Unity's Package " +
            "Manager window (url empty). To get a package into the project use get_asset_store_package instead.";
        public override JObject InputSchema => Schema(("url", Str("An https://assetstore.unity.com/ link, or empty for the Package Manager window."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var url = input.Value<string>("url");
            if (string.IsNullOrWhiteSpace(url))
            {
                UnityEditor.PackageManager.UI.Window.Open("");
                return Task.FromResult(ToolResult.Ok("Opened the Package Manager; My Assets is in its left column."));
            }
            if (!url.StartsWith("https://assetstore.unity.com/", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(ToolResult.Error("Only https://assetstore.unity.com/ links can be opened."));
            Application.OpenURL(url);
            return Task.FromResult(ToolResult.Ok("Opened the page in the user's browser."));
        }
    }
}
