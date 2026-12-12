using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    /// <summary>Awaits editor frames (in Play mode, one per game frame) on the main thread.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class EditorFrames
    {
        static readonly List<TaskCompletionSource<bool>> Waiting = new List<TaskCompletionSource<bool>>();
        static bool hooked;

        public static Task Next()
        {
            var tcs = new TaskCompletionSource<bool>();
            lock (Waiting) Waiting.Add(tcs);
            if (!hooked) { EditorApplication.update += Tick; hooked = true; }
            return tcs.Task;
        }

        static void Tick()
        {
            List<TaskCompletionSource<bool>> ready;
            lock (Waiting)
            {
                if (Waiting.Count == 0) return;
                ready = Waiting.ToList();
                Waiting.Clear();
            }
            foreach (var tcs in ready) tcs.TrySetResult(true);
        }

        /// <summary>Waits real seconds frame by frame, calling perFrame each frame; stops early when Play mode ends or on cancel.</summary>
        public static async Task Run(double seconds, Action perFrame, CancellationToken token, bool needsPlayMode = true)
        {
            var end = EditorApplication.timeSinceStartup + seconds;
            while (EditorApplication.timeSinceStartup < end)
            {
                token.ThrowIfCancellationRequested();
                if (needsPlayMode && !EditorApplication.isPlaying) return;
                perFrame?.Invoke();
                await Next();
            }
        }
    }

    /// <summary>Frame-time and rendering budgets per weakest device (the kickoff's table).</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class PerformanceBudgets
    {
        public sealed class Budget
        {
            public string Label;
            public double FrameMs;
            public long DrawCalls, Triangles, MemoryMb;
        }

        public static readonly Dictionary<string, Budget> All = new Dictionary<string, Budget>
        {
            ["low_phone"] = new Budget { Label = "low-end phone, 30 fps", FrameMs = 33.3, DrawCalls = 150, Triangles = 150_000, MemoryMb = 700 },
            ["mid_phone"] = new Budget { Label = "mid-range phone, 30 fps", FrameMs = 33.3, DrawCalls = 250, Triangles = 300_000, MemoryMb = 1000 },
            ["flagship_phone"] = new Budget { Label = "flagship phone, 60 fps", FrameMs = 16.7, DrawCalls = 400, Triangles = 600_000, MemoryMb = 1500 },
            ["pc_low"] = new Budget { Label = "iGPU laptop / Steam Deck, 60 fps", FrameMs = 16.7, DrawCalls = 1500, Triangles = 1_500_000, MemoryMb = 4000 },
            ["pc"] = new Budget { Label = "gaming PC, 60 fps", FrameMs = 16.7, DrawCalls = 3000, Triangles = 5_000_000, MemoryMb = 8000 },
        };

        public static string Default()
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            return target == BuildTarget.Android || target == BuildTarget.iOS ? "mid_phone" : "pc_low";
        }
    }

    public sealed class MeasurePerformanceTool : AgentTool
    {
        public override string Name => "measure_performance";
        public override string Description =>
            "Measures the running game in Play mode for a few seconds, like a quick profiler pass: frame time (average, 95th " +
            "percentile, worst), main-thread time, draw calls, batches, SetPass calls, triangles, GC allocation per frame and memory, " +
            "and compares them with the budget for the weakest device (the project memory's budget table wins if it has one). Needs " +
            "Play mode (play_mode enter). Editor numbers include editor overhead and run on this computer: use them to compare before " +
            "and after a change and to find what is clearly over budget; confirm on the device with a development build.";
        public override JObject InputSchema => Schema(
            ("seconds", Num("How long to sample, 1–30. Default 5."), false),
            ("budget", OneOf("Budget to compare with. Default: mid_phone for Android/iOS, pc_low otherwise.", PerformanceBudgets.All.Keys.ToArray()), false),
            ("label", Str("What is on screen, for the report (e.g. 'market square, 20 NPCs')."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;
        public override string Summarize(JObject input) => $"{input.Value<double?>("seconds") ?? 5:0} s{(input["label"] != null ? " · " + input.Value<string>("label") : "")}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (!EditorApplication.isPlaying) return ToolResult.Error("Not in Play mode. Enter it first (play_mode enter), get to the place to measure, then call this.");
            var seconds = Mathf.Clamp(input.Value<float?>("seconds") ?? 5f, 1f, 30f);
            var budgetKey = input.Value<string>("budget") ?? PerformanceBudgets.Default();
            if (!PerformanceBudgets.All.TryGetValue(budgetKey, out var budget)) budget = PerformanceBudgets.All["mid_phone"];

            var specs = new (string key, ProfilerCategory category, string stat)[]
            {
                ("main", ProfilerCategory.Internal, "Main Thread"),
                ("draws", ProfilerCategory.Render, "Draw Calls Count"),
                ("batches", ProfilerCategory.Render, "Batches Count"),
                ("setpass", ProfilerCategory.Render, "SetPass Calls Count"),
                ("tris", ProfilerCategory.Render, "Triangles Count"),
                ("gc", ProfilerCategory.Memory, "GC Allocated In Frame"),
                ("used", ProfilerCategory.Memory, "Total Used Memory"),
                ("system", ProfilerCategory.Memory, "System Used Memory"),
            };
            var recorders = new Dictionary<string, ProfilerRecorder>();
            var samples = specs.ToDictionary(s => s.key, s => new List<double>());
            var frames = new List<double>();
            foreach (var (key, category, stat) in specs)
            {
                try { recorders[key] = ProfilerRecorder.StartNew(category, stat, 1); }
                catch (Exception) { /* not available here */ }
            }
            context.Report($"Measuring for {seconds:0} s");
            try
            {
                bool first = true;
                await EditorFrames.Run(seconds, () =>
                {
                    if (first) { first = false; return; } // the first frame still holds the previous state
                    frames.Add(Time.unscaledDeltaTime * 1000.0);
                    foreach (var pair in recorders)
                        if (pair.Value.Valid && pair.Value.Count > 0) samples[pair.Key].Add(pair.Value.LastValue);
                }, context.Cancellation);
            }
            finally
            {
                foreach (var r in recorders.Values) r.Dispose();
            }
            if (frames.Count < 5) return ToolResult.Error("Too few frames were measured (Play mode ended or the editor was paused).");

            double P95(List<double> v) { var s = v.OrderBy(x => x).ToList(); return s[(int)Math.Min(s.Count - 1, Math.Round(s.Count * 0.95))]; }
            double Avg(string key) => samples[key].Count > 0 ? samples[key].Average() : double.NaN;
            double Max(string key) => samples[key].Count > 0 ? samples[key].Max() : double.NaN;
            string Mark(bool ok) => ok ? "✓" : "✗ over budget";

            var sb = new StringBuilder();
            var label = input.Value<string>("label");
            sb.AppendLine($"Performance over {frames.Count} frames ({seconds:0} s){(string.IsNullOrEmpty(label) ? "" : " — " + label)}, budget: {budget.Label}.");
            var avgFrame = frames.Average();
            var p95 = P95(frames);
            sb.AppendLine($"- Frame time: average {avgFrame:0.0} ms ({1000 / avgFrame:0} fps), 95% {p95:0.0} ms, worst {frames.Max():0.0} ms — {Mark(p95 <= budget.FrameMs * 1.1)} (budget {budget.FrameMs:0.0} ms; in the editor this includes editor overhead)");
            if (samples["main"].Count > 0)
                sb.AppendLine($"- Main thread (game code, physics, animation, rendering setup): average {Avg("main") / 1e6:0.0} ms, worst {Max("main") / 1e6:0.0} ms");
            if (samples["draws"].Count > 0)
                sb.AppendLine($"- Draw calls: average {Avg("draws"):0}, worst {Max("draws"):0} — {Mark(Max("draws") <= budget.DrawCalls)} (budget {budget.DrawCalls})");
            if (samples["batches"].Count > 0) sb.AppendLine($"- Batches: average {Avg("batches"):0}; SetPass calls: average {Avg("setpass"):0}");
            if (samples["tris"].Count > 0)
                sb.AppendLine($"- Triangles on screen: average {Avg("tris"):N0}, worst {Max("tris"):N0} — {Mark(Max("tris") <= budget.Triangles)} (budget {budget.Triangles:N0})");
            if (samples["gc"].Count > 0)
            {
                var gc = samples["gc"];
                var allocating = gc.Count(v => v > 0);
                sb.AppendLine($"- GC allocation: average {gc.Average() / 1024:0.0} KB per frame, {allocating} of {gc.Count} frames allocate, worst {gc.Max() / 1024:0.0} KB" +
                              (gc.Average() > 1024 ? " — ✗ steady garbage makes GC spikes (find the per-frame allocations in the Profiler)" : allocating == 0 ? " ✓" : ""));
            }
            if (samples["used"].Count > 0)
            {
                var usedMb = samples["used"].Last() / 1048576.0;
                sb.AppendLine($"- Memory used by Unity: {usedMb:0} MB (editor process included: the device number is lower; budget {budget.MemoryMb} MB on device)");
            }
            var spikes = frames.Count(f => f > budget.FrameMs * 2);
            if (spikes > 0) sb.AppendLine($"- {spikes} frame spikes over {budget.FrameMs * 2:0} ms (hitches the player feels)");
            sb.AppendLine("For where the time goes, open Window › Analysis › Profiler (CPU module, Hierarchy view, sort by Self ms). " +
                          "Usual suspects: too many realtime lights and shadows, no batching (many materials), big transparent overdraw, " +
                          "per-frame allocations in Update (strings, LINQ, new lists), physics with many mesh colliders.");
            return ToolResult.Ok(sb.ToString().TrimEnd());
        }
    }
}
