using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Sonsuzdongu.AIAgent.PlayTest
{
    /// <summary>
    /// A QA bot: plays the running game with keyboard and mouse input sent through the Input System, step by step,
    /// while it watches a character and the Console. Lives in its own assembly, which only exists with the Input System.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class PlayTestTool : AgentTool
    {
        static readonly string[] Actions = { "move", "look", "press", "hold", "click", "wait", "capture" };

        public override string Name => "play_test";
        public override string Description =>
            "Plays the running game like a tester, with keyboard and mouse sent through the Input System: a list of steps (move in a " +
            "direction for some seconds, look by moving the mouse, press or hold keys such as space or e or shift, click, wait, capture " +
            "a Game view picture). It watches a character (default: the Player tag or the first CharacterController) and reports per " +
            "step where it went, whether it got stuck or fell, plus every error or exception in the Console, and up to 4 pictures. " +
            "Needs Play mode (play_mode enter first) and the Input System. Use it to check that a change really plays, and for QA " +
            "test paths ('walk to the door, open it with e, jump the gap').";
        public override JObject InputSchema => Schema(
            ("steps", Arr(new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["do"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Actions) },
                    ["direction"] = new JObject { ["type"] = "string", ["description"] = "move: forward, back, left, right, forward-left, forward-right, back-left, back-right." },
                    ["keys"] = new JObject { ["type"] = "string", ["description"] = "press/hold, and extra keys while moving: key names joined by +, e.g. 'space', 'e', 'leftShift', 'leftShift+space'." },
                    ["seconds"] = new JObject { ["type"] = "number", ["description"] = "How long (move, look, hold, wait). Default 1." },
                    ["dx"] = new JObject { ["type"] = "number", ["description"] = "look: mouse pixels per second to the right (negative: left)." },
                    ["dy"] = new JObject { ["type"] = "number", ["description"] = "look: mouse pixels per second up (negative: down)." },
                    ["note"] = new JObject { ["type"] = "string", ["description"] = "What this step should achieve, for the report." },
                },
                ["required"] = new JArray("do"),
            }, "The test path, in order (at most 40 steps, 120 s in all)."), true),
            ("watch", Str("Object to follow (path or #id). Default: the Player tag, else the first CharacterController."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;
        public override string Summarize(JObject input)
        {
            var steps = (input["steps"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            return $"{steps.Count} steps: " + Short(string.Join(", ", steps.Select(s => s.Value<string>("do") + (s["direction"] != null ? " " + s.Value<string>("direction") : s["keys"] != null ? " " + s.Value<string>("keys") : ""))), 80);
        }

        static readonly Dictionary<string, Key> Aliases = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase)
        {
            ["shift"] = Key.LeftShift, ["ctrl"] = Key.LeftCtrl, ["control"] = Key.LeftCtrl, ["alt"] = Key.LeftAlt, ["esc"] = Key.Escape,
            ["return"] = Key.Enter, ["up"] = Key.UpArrow, ["down"] = Key.DownArrow, ["left"] = Key.LeftArrow, ["right"] = Key.RightArrow,
            ["cmd"] = Key.LeftCommand, ["command"] = Key.LeftCommand,
        };

        static bool TryKeys(string text, List<Key> keys, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            foreach (var part in text.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (Aliases.TryGetValue(part, out var alias)) keys.Add(alias);
                else if (part.Length == 1 && char.IsDigit(part[0]) && Enum.TryParse("Digit" + part, out Key digit)) keys.Add(digit);
                else if (Enum.TryParse(part, true, out Key key) && key != Key.None) keys.Add(key);
                else { error = $"Unknown key '{part}' (use Input System key names: space, e, leftShift, enter, digit1, f1…)."; return false; }
            }
            return true;
        }

        static IEnumerable<Key> MoveKeys(string direction)
        {
            var d = (direction ?? "forward").ToLowerInvariant();
            if (d.Contains("forward") || d == "up") yield return Key.W;
            if (d.Contains("back") || d == "down") yield return Key.S;
            if (d.Contains("left")) yield return Key.A;
            if (d.Contains("right")) yield return Key.D;
        }

        static GameObject FindWatched(string target, out string error)
        {
            error = null;
            if (!string.IsNullOrWhiteSpace(target)) return ObjectResolver.Find(target, out error);
            GameObject go = null;
            try { go = GameObject.FindWithTag("Player"); } catch (UnityException) { }
            if (go == null) go = UnityEngine.Object.FindAnyObjectByType<CharacterController>()?.gameObject;
            if (go == null) error = "No character to watch (no Player tag or CharacterController); give watch.";
            return go;
        }

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            if (!EditorApplication.isPlaying) return ToolResult.Error("Not in Play mode. Enter it first (play_mode enter), then call play_test.");
            var steps = (input["steps"] as JArray)?.OfType<JObject>().Take(40).ToList() ?? new List<JObject>();
            if (steps.Count == 0) return ToolResult.Error("Give steps.");
            if (steps.Sum(s => s.Value<double?>("seconds") ?? 1) > 120) return ToolResult.Error("At most 120 seconds in all; split the test.");
            foreach (var step in steps)
            {
                if (!Actions.Contains(step.Value<string>("do"))) return ToolResult.Error($"Unknown step '{step.Value<string>("do")}'.");
                if (!TryKeys(step.Value<string>("keys"), new List<Key>(), out var keyError)) return ToolResult.Error(keyError);
            }
            var watched = FindWatched(input.Value<string>("watch"), out var watchError);

            // Use the devices the game already paired (no new device to pair); add virtual ones only when there are none.
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            var added = new List<InputDevice>();
            if (keyboard == null) { keyboard = InputSystem.AddDevice<Keyboard>("AI Agent Keyboard"); added.Add(keyboard); }
            if (mouse == null) { mouse = InputSystem.AddDevice<Mouse>("AI Agent Mouse"); added.Add(mouse); }

            // Input reaches the game even while the Game view has no focus, and the game keeps running in the background.
            var settings = InputSystem.settings;
            var oldEditorBehavior = settings.editorInputBehaviorInPlayMode;
            var oldBackground = settings.backgroundBehavior;
            var oldRunInBackground = Application.runInBackground;
            settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            Application.runInBackground = true;

            var errors = new List<string>();
            int errorCount = 0;
            void OnLog(string message, string stack, LogType type)
            {
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
                lock (errors)
                {
                    errorCount++;
                    var line = (message ?? "").Split('\n')[0];
                    if (errors.Count < 8 && !errors.Contains(line)) errors.Add(line);
                }
            }
            Application.logMessageReceivedThreaded += OnLog;

            var report = new StringBuilder();
            var issues = new List<string>();
            int pictures = 0;
            var result = ToolResult.Ok("");
            var center = new Vector2(Screen.width / 2f, Screen.height / 2f);
            try
            {
                var startY = watched != null ? watched.transform.position.y : 0f;
                report.AppendLine(watched != null ? $"Watching {ObjectResolver.Describe(watched)} from {ValueParser.Format(watched.transform.position)}." : $"Not watching a character: {watchError}");
                for (int i = 0; i < steps.Count; i++)
                {
                    if (!EditorApplication.isPlaying) { issues.Add("Play mode ended during the test."); break; }
                    var step = steps[i];
                    var action = step.Value<string>("do");
                    var seconds = Math.Max(0.05, Math.Min(30, step.Value<double?>("seconds") ?? 1));
                    var keys = new List<Key>();
                    TryKeys(step.Value<string>("keys"), keys, out _);
                    if (action == "move") keys.AddRange(MoveKeys(step.Value<string>("direction")));
                    var note = step.Value<string>("note");
                    var before = watched != null ? watched.transform.position : Vector3.zero;
                    var beforeForward = watched != null ? watched.transform.forward : Vector3.forward;
                    float lowest = before.y;
                    int errorsBefore = errorCount;
                    context.Report($"Play test {i + 1}/{steps.Count}: {action}");

                    switch (action)
                    {
                        case "move":
                        case "hold":
                            await EditorFrames.Run(seconds, () =>
                            {
                                InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys.ToArray()));
                                if (watched != null) lowest = Mathf.Min(lowest, watched.transform.position.y);
                            }, context.Cancellation);
                            break;
                        case "press":
                            InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys.ToArray()));
                            await EditorFrames.Run(0.12, null, context.Cancellation);
                            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                            await EditorFrames.Run(Math.Max(0.3, seconds), () => { if (watched != null) lowest = Mathf.Min(lowest, watched.transform.position.y); }, context.Cancellation);
                            break;
                        case "look":
                        {
                            var dx = step.Value<float?>("dx") ?? 300f;
                            var dy = step.Value<float?>("dy") ?? 0f;
                            await EditorFrames.Run(seconds, () =>
                            {
                                var dt = Mathf.Max(Time.unscaledDeltaTime, 0.001f);
                                InputSystem.QueueStateEvent(mouse, new MouseState { position = center, delta = new Vector2(dx * dt, dy * dt) });
                            }, context.Cancellation);
                            InputSystem.QueueStateEvent(mouse, new MouseState { position = center });
                            break;
                        }
                        case "click":
                            InputSystem.QueueStateEvent(mouse, new MouseState { position = center }.WithButton(MouseButton.Left));
                            await EditorFrames.Run(0.1, null, context.Cancellation);
                            InputSystem.QueueStateEvent(mouse, new MouseState { position = center });
                            await EditorFrames.Run(Math.Max(0.2, seconds), null, context.Cancellation);
                            break;
                        case "wait":
                            await EditorFrames.Run(seconds, () => { if (watched != null) lowest = Mathf.Min(lowest, watched.transform.position.y); }, context.Cancellation);
                            break;
                        case "capture":
                            await EditorFrames.Next();
                            if (pictures < 4 && Camera.main != null)
                            {
                                var data = CaptureViewTool.Render(Camera.main, null, 960, 540);
                                result.Images.Add(("image/jpeg", Convert.ToBase64String(data)));
                                pictures++;
                            }
                            break;
                    }
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState());

                    var line = new StringBuilder($"{i + 1}. {action}");
                    if (action == "move") line.Append(' ').Append(step.Value<string>("direction") ?? "forward");
                    if (keys.Count > 0 && action != "move") line.Append(' ').Append(string.Join("+", keys));
                    if (action != "capture" && action != "press" && action != "click") line.Append($" {seconds:0.#} s");
                    if (!string.IsNullOrEmpty(note)) line.Append($" — {note}");
                    if (watched != null && action != "capture")
                    {
                        var after = watched.transform.position;
                        var flat = new Vector2(after.x - before.x, after.z - before.z).magnitude;
                        var turned = Vector3.SignedAngle(beforeForward, watched.transform.forward, Vector3.up);
                        line.Append($": moved {flat:0.0} m, height {after.y - before.y:+0.0;-0.0;0} m");
                        if (Mathf.Abs(turned) > 5) line.Append($", turned {turned:0}°");
                        line.Append($", now at {ValueParser.Format(after)}");
                        if (action == "move" && flat < 0.15 * seconds)
                        {
                            line.Append("  ⚠ did not move");
                            issues.Add($"Step {i + 1}: the character did not move (blocked, stuck, or the input is not read).");
                        }
                        if (lowest < startY - 10f)
                        {
                            line.Append("  ✗ fell");
                            issues.Add($"Step {i + 1}: the character fell to y {lowest:0.0} (through the floor or off the level).");
                        }
                    }
                    if (action == "capture") line.Append(pictures <= 4 && Camera.main != null ? $": picture {pictures}" : ": no picture (no Main Camera, or already 4)");
                    if (errorCount > errorsBefore) line.Append($"  ✗ {errorCount - errorsBefore} Console error(s)");
                    report.AppendLine(line.ToString());
                }
            }
            catch (OperationCanceledException) { throw; }
            finally
            {
                if (keyboard.added) InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                if (mouse.added) InputSystem.QueueStateEvent(mouse, new MouseState { position = center });
                Application.logMessageReceivedThreaded -= OnLog;
                settings.editorInputBehaviorInPlayMode = oldEditorBehavior;
                settings.backgroundBehavior = oldBackground;
                Application.runInBackground = oldRunInBackground;
                foreach (var device in added) if (device.added) InputSystem.RemoveDevice(device);
            }

            if (errorCount > 0) issues.Add($"{errorCount} Console error(s) during the test: " + string.Join(" | ", errors));
            report.AppendLine();
            report.AppendLine(issues.Count == 0 ? "No problems seen." : "Problems:\n- " + string.Join("\n- ", issues));
            if (issues.Any(x => x.Contains("did not move")))
                report.AppendLine("If nothing moved at all, the game may read input another way (old Input Manager, a gamepad-only scheme, a UI that has focus): read the input code.");
            result.Text = report.ToString().TrimEnd();
            return result;
        }
    }
}
