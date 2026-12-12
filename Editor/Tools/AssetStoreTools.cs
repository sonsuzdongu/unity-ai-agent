using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>
    /// Talks to the Package Manager's own Asset Store services (the code behind My Assets and its Download
    /// button) through reflection. They are internal to Unity, so every call is guarded: when something is
    /// missing in another Unity version the tools say so and the manual way still works.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class AssetStoreBridge
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        static readonly Assembly Editor = typeof(UnityEditor.Editor).Assembly;

        static Type T(string name) => Editor.GetType("UnityEditor.PackageManager.UI.Internal." + name);

        static object Resolve(string name)
        {
            var container = T("ServicesContainer");
            var instance = typeof(ScriptableSingleton<>).MakeGenericType(container).GetProperty("instance", All)?.GetValue(null);
            return container.GetMethod("Resolve", All).MakeGenericMethod(T(name)).Invoke(instance, null);
        }

        static object Call(string service, string method, params object[] args)
        {
            var target = Resolve(service);
            var m = T(service).GetMethod(method, All) ?? target.GetType().GetMethod(method, All);
            return m.Invoke(target, args);
        }

        static object Field(object o, string name) => o?.GetType().GetField(name, All)?.GetValue(o) ?? o?.GetType().GetProperty(name, All)?.GetValue(o);

        public static bool Available(out string why)
        {
            why = null;
            try
            {
                if (Resolve("IAssetStoreDownloadManager") == null || Resolve("IAssetStoreCache") == null || Resolve("IAssetStoreClient") == null)
                    why = "this Unity version's Package Manager does not expose its Asset Store services";
            }
            catch (Exception e)
            {
                why = "the Package Manager's Asset Store services could not be reached (" + (e.InnerException ?? e).Message + ")";
            }
            return why == null;
        }

        public static bool LoggedIn()
        {
            try { return (bool)T("IUnityConnectProxy").GetProperty("isUserLoggedIn").GetValue(Resolve("IUnityConnectProxy")); }
            catch (Exception) { return false; }
        }

        public static void ShowLogin()
        {
            try { Call("IUnityConnectProxy", "ShowLogin"); }
            catch (Exception) { /* the user signs in from the account menu */ }
        }

        public static string LocalPackagePath(long id)
        {
            try
            {
                var path = Field(Call("IAssetStoreCache", "GetLocalInfo", (long?)id), "packagePath") as string;
                return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
            }
            catch (Exception) { return null; }
        }

        public static string Title(long id)
        {
            try
            {
                return Field(Call("IAssetStoreCache", "GetLocalInfo", (long?)id), "title") as string
                       ?? Field(Call("IAssetStoreCache", "GetPurchaseInfo", (long?)id), "displayName") as string
                       ?? Field(Call("IAssetStoreCache", "GetProductInfo", (long?)id), "displayName") as string;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Whether the product is in the user's My Assets (asks the Asset Store, as the Package Manager does).</summary>
        public static async Task<bool> Owned(long id, CancellationToken token)
        {
            var done = new TaskCompletionSource<bool>();
            Call("IAssetStoreClient", "FetchPurchaseInfos", new List<long> { id }, (Action)(() => done.TrySetResult(true)));
            await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20), token));
            token.ThrowIfCancellationRequested();
            return Call("IAssetStoreCache", "GetPurchaseInfo", (long?)id) != null;
        }

        /// <summary>Downloads an owned product into the Asset Store cache, like My Assets' Download button. Returns the .unitypackage path.</summary>
        public static async Task<string> Download(long id, Action<string> progress, CancellationToken token)
        {
            var started = (bool)Call("IAssetStoreDownloadManager", "Download", new List<long> { id });
            if (!started && LocalPackagePath(id) == null) throw new Exception("the Package Manager did not start the download");
            var begin = DateTime.UtcNow;
            try
            {
                while (true)
                {
                    await Task.Delay(500, token);
                    var operation = Call("IAssetStoreDownloadManager", "GetDownloadOperation", (long?)id);
                    var state = Field(operation, "state")?.ToString() ?? "None";
                    if (state == "Error" || state == "Aborted")
                        throw new Exception((Field(operation, "errorMessage") as string) ?? "the download failed");
                    if (state == "Completed" || operation == null && (DateTime.UtcNow - begin).TotalSeconds > 3)
                    {
                        // The local info appears a moment after the file lands.
                        for (int i = 0; i < 60; i++)
                        {
                            var path = LocalPackagePath(id);
                            if (path != null) return path;
                            if (i == 10) { try { Call("IAssetStoreClient", "RefreshLocal"); } catch (Exception) { } }
                            await Task.Delay(500, token);
                        }
                        throw new Exception("the download finished but the package file was not found");
                    }
                    var percent = Field(operation, "progressPercentage");
                    progress?.Invoke(percent is float p && p > 0 ? $"Downloading from My Assets, {p * 100f:0}%" : "Downloading from My Assets");
                    if ((DateTime.UtcNow - begin).TotalMinutes > 45) throw new Exception("the download did not finish in 45 minutes");
                }
            }
            catch (OperationCanceledException)
            {
                try { Call("IAssetStoreDownloadManager", "AbortDownload", (long?)id); } catch (Exception) { }
                throw;
            }
        }

        public static long? ProductId(string urlOrId)
        {
            if (string.IsNullOrWhiteSpace(urlOrId)) return null;
            var text = urlOrId.Trim();
            if (long.TryParse(text, out var direct)) return direct;
            var match = Regex.Match(text.Split('?', '#')[0].TrimEnd('/'), @"(\d{3,})$");
            return match.Success && long.TryParse(match.Groups[1].Value, out var id) ? id : (long?)null;
        }
    }

    static class PackageImport
    {
        /// <summary>Imports a .unitypackage without the selection dialog and waits for Unity to finish.</summary>
        public static async Task<string> Run(string path, Action<string> progress, CancellationToken token)
        {
            var done = new TaskCompletionSource<string>();
            AssetDatabase.ImportPackageCallback completed = _ => done.TrySetResult(null);
            AssetDatabase.ImportPackageFailedCallback failed = (_, message) => done.TrySetResult(message ?? "failed");
            AssetDatabase.ImportPackageCallback cancelled = _ => done.TrySetResult("cancelled");
            AssetDatabase.importPackageCompleted += completed;
            AssetDatabase.importPackageFailed += failed;
            AssetDatabase.importPackageCancelled += cancelled;
            try
            {
                progress?.Invoke("Importing " + Path.GetFileNameWithoutExtension(path));
                UnityCompat.ImportPackage(path);
                var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(15), token));
                if (finished != done.Task) return "the import did not finish in time";
                return done.Task.Result;
            }
            finally
            {
                AssetDatabase.importPackageCompleted -= completed;
                AssetDatabase.importPackageFailed -= failed;
                AssetDatabase.importPackageCancelled -= cancelled;
            }
        }
    }

    public sealed class GetAssetStorePackageTool : AgentTool
    {
        public override string Name => "get_asset_store_package";
        public override string Description =>
            "Gets an Asset Store package into the project with as little work for the user as possible: if it is not in their My Assets " +
            "yet, it opens the store page and shows them a button to press after they click 'Add to My Assets' there (their only step; " +
            "paid assets are bought by the user on that page, never by you); then it downloads the package the way Package Manager › " +
            "My Assets does and imports it. Use it after the user agreed to a package you suggested. Pass the assetstore.unity.com link.";
        public override JObject InputSchema => Schema(
            ("url", Str("The package's https://assetstore.unity.com/packages/… link (its number at the end is the product id)."), true),
            ("name", Str("Package name to show the user."), false),
            ("import", Bool("Import it after downloading. Default true."), false));
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override string ApproveLabel => "Get it";
        public override string Summarize(JObject input) => input.Value<string>("name") ?? input.Value<string>("url");

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var url = input.Value<string>("url")?.Trim() ?? "";
            var id = AssetStoreBridge.ProductId(url);
            if (id == null) return ToolResult.Error("Could not find the product number in the link; pass the assetstore.unity.com page link.");
            if (!url.StartsWith("https://assetstore.unity.com/", StringComparison.OrdinalIgnoreCase))
                return ToolResult.Error("Only https://assetstore.unity.com/ links are accepted.");
            var name = input.Value<string>("name") ?? AssetStoreBridge.Title(id.Value) ?? "the package";
            bool import = input.Value<bool?>("import") ?? true;
            if (EditorApplication.isPlaying) return ToolResult.Error("Exit play mode first.");

            if (!AssetStoreBridge.Available(out var why))
            {
                Application.OpenURL(url);
                return ToolResult.Error($"Automatic download is not available: {why}. I opened the page; the user adds it to My Assets and downloads it in Package Manager › My Assets, then import_my_asset can import it.");
            }

            try
            {
                var path = AssetStoreBridge.LocalPackagePath(id.Value);
                if (path == null)
                {
                    while (!AssetStoreBridge.LoggedIn())
                    {
                        AssetStoreBridge.ShowLogin();
                        var signIn = await AgentRunner.AskUser(new List<QuestionItem> { new QuestionItem
                        {
                            Question = "Sign in to your Unity account in the editor (top-right account menu), then press the button.",
                            Options = { ("I'm signed in", null), ("Cancel", null) },
                        } }, context.Cancellation);
                        if (signIn == null || signIn.Contains("Cancel")) return ToolResult.Ok("The user cancelled before signing in to Unity.");
                    }

                    context.Report("Checking My Assets");
                    if (!await AssetStoreBridge.Owned(id.Value, context.Cancellation))
                    {
                        Application.OpenURL(url);
                        var question = $"I opened {name} in your browser. Click \"Add to My Assets\" there (that is the only step for you), then press the button below: I'll download and import it.";
                        for (int attempt = 0; ; attempt++)
                        {
                            var answer = await AgentRunner.AskUser(new List<QuestionItem> { new QuestionItem
                            {
                                Question = question,
                                Options = { ("I added it to My Assets", "Downloads and imports it now"), ("Open the page again", null), ("Cancel", null) },
                            } }, context.Cancellation);
                            if (answer == null || answer.Contains("Cancel")) return ToolResult.Ok($"The user cancelled; {name} was not added.");
                            if (answer.Contains("Open the page again")) { Application.OpenURL(url); continue; }
                            context.Report("Checking My Assets");
                            if (await AssetStoreBridge.Owned(id.Value, context.Cancellation)) break;
                            question = $"{name} is not in your My Assets yet (it can take a few seconds after you click). Check that \"Add to My Assets\" went through on the page, then press the button again.";
                            if (attempt >= 5) return ToolResult.Error($"{name} still is not in the user's My Assets after several tries.");
                        }
                    }

                    path = await AssetStoreBridge.Download(id.Value, context.Progress, context.Cancellation);
                }

                var size = new FileInfo(path).Length / 1048576.0;
                if (!import)
                    return ToolResult.Ok($"{name} is in My Assets and downloaded ({size:0.#} MB, {path}). Import it with import_my_asset when needed.");

                var error = await PackageImport.Run(path, context.Progress, context.Cancellation);
                if (error != null) return ToolResult.Error($"Downloaded {name} ({size:0.#} MB) but the import {error}.");
                var text = $"Got {name} from My Assets ({size:0.#} MB) and imported it. Use find_assets to see what it added.";
                if (!context.Defer(DeferKind.Compile)) return ToolResult.Ok(text);
                return new ToolResult { Text = text, Deferred = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                return ToolResult.Error($"The automatic download failed ({inner.Message}). The manual way still works: Package Manager › My Assets › Download, then import_my_asset.");
            }
        }
    }
}
