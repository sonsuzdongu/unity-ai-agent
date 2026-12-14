using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.Anthropic;
using Sonsuzdongu.AIAgent.Tools;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using EditorSessionState = UnityEditor.SessionState;

namespace Sonsuzdongu.AIAgent
{
    public enum ApprovalDecision { Allow, AllowAlways, Deny }

    public sealed class QuestionItem
    {
        public string Header;
        public string Question;
        public bool MultiSelect;
        public List<(string label, string description)> Options = new List<(string, string)>();
    }

    public sealed class QuestionRequest
    {
        public List<QuestionItem> Questions = new List<QuestionItem>();
        /// <summary>One single-choice question: a click answers at once. Otherwise the card is a form with a Submit button.</summary>
        public bool IsForm => Questions.Count > 1 || Questions.Count == 1 && Questions[0].MultiSelect;
        internal TaskCompletionSource<string> Completion;
    }

    public sealed class ApprovalRequest
    {
        public string ApproveLabel = "Allow";
        public bool CanAlwaysAllow = true;
        /// <summary>Spends money or installs code; "always allow" gets a warning.</summary>
        public bool Paid;
        public string ToolName;
        public string Summary;
        public string Detail;
        internal TaskCompletionSource<ApprovalDecision> Completion;
    }

    public sealed class LiveBlock
    {
        public string Type;
        public string ToolName;
        public readonly StringBuilder Text = new StringBuilder();
    }

    public sealed class ImageAttachment
    {
        public string Name;
        public string MediaType;
        public string Base64;
    }

    /// <summary>
    /// The agent loop: sends the conversation to the model, runs the tools it asks for on the main
    /// thread, and repeats until the model is done. Compiles and play-mode changes reload the scripting
    /// domain, so a run can pause in a saved "waiting" state and pick up again in the new domain.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    [InitializeOnLoad]
    public static class AgentRunner
    {
        public static AgentSession Session { get; private set; }
        /// <summary>Messages, state or approval changed.</summary>
        public static event Action Changed;
        /// <summary>Streaming text arrived.</summary>
        public static event Action LiveChanged;
        public static string Status { get; private set; } = "";
        /// <summary>Blocks of the response that is streaming now, by index; null when nothing streams.</summary>
        public static SortedDictionary<int, LiveBlock> Live { get; private set; }
        public static ApprovalRequest PendingApproval { get; private set; }
        public static QuestionRequest PendingQuestion { get; private set; }
        /// <summary>Results of tools that ran in the current turn, before they are sent.</summary>
        public static readonly Dictionary<string, JObject> ResultsInProgress = new Dictionary<string, JObject>();

        public static bool IsBusy => Session.State == RunState.Running || Session.State == RunState.Waiting;

        static readonly string DomainId = Guid.NewGuid().ToString("N");
        static int mainThreadId;
        static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();
        static CancellationTokenSource cancel;
        static bool reloadLocked;
        // Optional request features this account or model turned down (400); left out from then on.
        static bool noBlockBinding, noWebSearch;
        static bool refreshAfterRun;

        const string KeyCompileStarted = "Sonsuzdongu.AIAgent.CompileStarted";
        const string KeyReloadLocked = "Sonsuzdongu.AIAgent.ReloadLocked";
        const string KeyQueue = "Sonsuzdongu.AIAgent.Queue";
        const string KeyQueuePaused = "Sonsuzdongu.AIAgent.QueuePaused";
        const string KeyNoticesAtRunStart = "Sonsuzdongu.AIAgent.NoticesAtRunStart";

        // ── Message queue: what the user sends while the agent works ─────────────────────
        // Kept in SessionState, so a script reload during the run does not lose it.

        public sealed class QueuedMessage
        {
            public string ChatId;
            public string Text;
            public List<ImageAttachment> Images = new List<ImageAttachment>();
        }

        static List<QueuedMessage> queue;

        public static List<QueuedMessage> Queue
        {
            get
            {
                if (queue != null) return queue;
                try { queue = JsonConvert.DeserializeObject<List<QueuedMessage>>(EditorSessionState.GetString(KeyQueue, "[]")); }
                catch (JsonException) { queue = null; }
                return queue ?? (queue = new List<QueuedMessage>());
            }
        }

        /// <summary>The queued messages of the open chat, in the order they will go.</summary>
        public static List<QueuedMessage> QueuedHere => Queue.Where(q => q.ChatId == Session.Id).ToList();

        /// <summary>True after a stop or an error: queued messages then wait for the user's "Send next".</summary>
        public static bool QueuePaused
        {
            get => EditorSessionState.GetBool(KeyQueuePaused, false);
            private set => EditorSessionState.SetBool(KeyQueuePaused, value);
        }

        static void SaveQueue() => EditorSessionState.SetString(KeyQueue, JsonConvert.SerializeObject(Queue));

        public static void Enqueue(string text, IList<ImageAttachment> images)
        {
            if (string.IsNullOrWhiteSpace(text) && (images == null || images.Count == 0)) return;
            Queue.Add(new QueuedMessage { ChatId = Session.Id, Text = text ?? "", Images = images?.ToList() ?? new List<ImageAttachment>() });
            SaveQueue();
            Changed?.Invoke();
        }

        public static void RemoveQueued(QueuedMessage message)
        {
            Queue.Remove(message);
            SaveQueue();
            Changed?.Invoke();
        }

        /// <summary>Takes a queued message back out (to edit it), or null.</summary>
        public static QueuedMessage TakeQueued(QueuedMessage message)
        {
            if (!Queue.Remove(message)) return null;
            SaveQueue();
            Changed?.Invoke();
            return message;
        }

        public static void ResumeQueue()
        {
            QueuePaused = false;
            Changed?.Invoke();
        }

        /// <summary>Sends the next queued message of the open chat once the agent is idle and nothing waits on the user.</summary>
        static void PumpQueue()
        {
            if (QueuePaused || Session.State != RunState.Idle || PendingApproval != null || PendingQuestion != null) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isPlaying) return;
            var next = Queue.FirstOrDefault(q => q.ChatId == Session.Id);
            if (next == null) return;
            Queue.Remove(next);
            SaveQueue();
            Send(next.Text, next.Images);
        }
        const string KeyCompileFinished = "Sonsuzdongu.AIAgent.CompileFinished";
        const string KeyCompileErrors = "Sonsuzdongu.AIAgent.CompileErrors";
        const int MaxToolRounds = 60;

        static AgentRunner()
        {
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
            Session = AgentSession.LoadActive();
            // Entering Play mode reloads scripts even while reloads are locked, and Unity keeps the lock count: take over a
            // lock from before the reload, and release it unless a run is waiting to resume (it releases it when it ends).
            if (EditorSessionState.GetBool(KeyReloadLocked, false))
            {
                reloadLocked = true;
                if (Session.State != RunState.Waiting) EditorApplication.delayCall += UnlockReload;
            }
            if (Session.State == RunState.Running)
            {
                Session.State = RunState.Interrupted;
                Session.AddNotice("info", "Unity reloaded scripts while the agent was working. Press Continue to let it finish.");
                Session.Save();
            }
            EditorApplication.update += Update;
            CompilationPipeline.compilationStarted += _ => EditorSessionState.SetBool(KeyCompileStarted, true);
            CompilationPipeline.compilationFinished += _ => EditorSessionState.SetBool(KeyCompileFinished, true);
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
            AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                try { Session?.Save(); }
                catch (Exception) { /* nothing to do while unloading */ }
            };
        }

        // ── Public API (main thread) ────────────────────────────────────────────────────

        public static void Send(string text, IList<ImageAttachment> images, string skillHint = null)
        {
            if (IsBusy) return;
            text = text?.Trim() ?? "";
            if (text.Length == 0 && (images == null || images.Count == 0)) return;

            var blocks = new JArray { TextBlock(EditorContext()) };
            if (Session.Messages.Count == 0)
            {
                var memory = ProjectMemory.ForPrompt();
                if (memory != null) blocks.Add(TextBlock("<project_memory>\n" + memory + "\n</project_memory>"));
                var chatInfo = ChatInfoForPrompt();
                if (chatInfo != null) blocks.Add(TextBlock(chatInfo));
            }
            if (images != null && images.Count > 0)
            {
                foreach (var image in images)
                    blocks.Add(new JObject
                    {
                        ["type"] = "image",
                        ["source"] = new JObject { ["type"] = "base64", ["media_type"] = image.MediaType, ["data"] = image.Base64 },
                    });
                // Tools name chat images newest first ('chat' = 'chat:1'); say which is which, in the order the user added them.
                var names = images.Select((image, i) => $"#{i + 1} {image.Name} = chat:{images.Count - i}");
                blocks.Add(TextBlock("<attachments>Images in this message, in the order the user added them: " + string.Join(", ", names) +
                                     ". Several views of one object usually come as front, left, back, right.</attachments>"));
            }
            if (text.Length > 0) blocks.Add(TextBlock(text));
            if (!string.IsNullOrEmpty(skillHint))
                blocks.Add(TextBlock($"<skill_hint>Load the {skillHint} skill with load_skill and follow it.</skill_hint>"));

            var openResults = CloseOpenToolUses("Not run: the run ended before this tool ran.");
            var last = Session.LastMessage;
            if (openResults == null && last != null && last.Value<string>("role") == "user")
            {
                // After a stop or an error the last turn can still be the user's: add to it.
                if (last["content"].Type == JTokenType.String) last["content"] = new JArray { TextBlock(last["content"].ToString()) };
                foreach (var block in blocks) ((JArray)last["content"]).Add(block);
            }
            else if (openResults != null)
            {
                foreach (var block in blocks) openResults.Add(block);
                Session.Messages.Add(new JObject { ["role"] = "user", ["content"] = openResults });
            }
            else
            {
                Session.Messages.Add(new JObject { ["role"] = "user", ["content"] = blocks });
            }

            if (string.IsNullOrEmpty(Session.Title)) Session.Title = Clip(text.Length > 0 ? text : "Image", 60);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("AI Agent: " + Clip(text, 40));
            Session.UndoGroup = Undo.GetCurrentGroup();
            BeginRunAccounting();
            Session.Save();
            Changed?.Invoke();
            RunLoop();
        }

        /// <summary>Sends the conversation again after an error left the user's turn unanswered.</summary>
        public static void Retry()
        {
            if (IsBusy || Session.LastMessage?.Value<string>("role") != "user") return;
            BeginRunAccounting();
            RunLoop();
        }

        public static bool CanRetry =>
            !IsBusy && Session.State == RunState.Idle && Session.LastMessage?.Value<string>("role") == "user"
            && Session.Notices.Count > 0 && Session.Notices[Session.Notices.Count - 1].Kind == "error";

        /// <summary>Cost of the request being worked on (model tokens plus paid tools such as fal.ai).</summary>
        public static double RunCost => Session.CostUsd - Session.RunStartCost + Session.ToolCostUsd - Session.RunStartToolCost;

        public static TimeSpan RunElapsed =>
            Session.RunStartedUtcTicks == 0 ? TimeSpan.Zero : DateTime.UtcNow - new DateTime(Session.RunStartedUtcTicks, DateTimeKind.Utc);

        static void BeginRunAccounting()
        {
            Session.RunStartCost = Session.CostUsd;
            Session.RunStartToolCost = Session.ToolCostUsd;
            Session.RunStartInput = Session.InputTokens;
            Session.RunStartOutput = Session.OutputTokens;
            Session.RunStartCacheRead = Session.CacheReadTokens;
            Session.RunStartCacheWrite = Session.CacheWriteTokens;
            Session.RunCalls = 0;
            Session.RunStartedUtcTicks = DateTime.UtcNow.Ticks;
            Session.RunTools = new List<string>();
        }

        /// <summary>A request that changed the project but did not write to the work log gets a short automatic line.</summary>
        static void LogWorkIfForgotten()
        {
            var tools = Session.RunTools ?? new List<string>();
            if (tools.Contains("project_memory")) return;
            var changed = tools.Where(t => ToolRegistry.Get(t) is AgentTool tool && tool.Risk != ToolRisk.ReadOnly && t != "ask_user").Distinct().ToList();
            if (changed.Count == 0) return;
            var reply = Session.Messages.LastOrDefault(m => m.Value<string>("role") == "assistant")?["content"] as JArray;
            var text = reply?.OfType<JObject>().Where(b => b.Value<string>("type") == "text").Select(b => b.Value<string>("text")).LastOrDefault() ?? "";
            var sentence = text.Split(new[] { ". ", ".\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            if (sentence.Length > 160) sentence = sentence.Substring(0, 160) + "…";
            try { ProjectMemory.Log(Session.Title, (sentence.Length > 0 ? sentence + " " : "") + $"(tools: {string.Join(", ", changed)})"); }
            catch (Exception e) { Debug.LogWarning("[AI Agent] Could not write the project memory: " + e.Message); }
        }

        /// <summary>Creates a chat for a piece of work, with its brief ready in the input box. It does not run.</summary>
        public static AgentSession CreateTaskChat(string title, string group, string brief)
        {
            var chat = new AgentSession
            {
                Title = title,
                Group = string.IsNullOrWhiteSpace(group) ? Session.Group : group.Replace("/", "-"),
                Draft = brief,
            };
            chat.AddNotice("info", $"Task created from the chat \"{Session.Title ?? "New chat"}\". The brief is in the input box: edit it if you like, then send.");
            chat.Save();
            Session.MarkActive();
            Changed?.Invoke();
            return chat;
        }

        static string RunSummary()
        {
            string K(long n) => n >= 1000 ? (n / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "k" : n.ToString();
            long cacheRead = Session.CacheReadTokens - Session.RunStartCacheRead;
            long input = Session.InputTokens - Session.RunStartInput + cacheRead + Session.CacheWriteTokens - Session.RunStartCacheWrite;
            long output = Session.OutputTokens - Session.RunStartOutput;
            double model = Session.CostUsd - Session.RunStartCost;
            double tools = Session.ToolCostUsd - Session.RunStartToolCost;
            var seconds = RunElapsed.TotalSeconds;
            var time = seconds >= 90 ? $"{(int)seconds / 60} min {(int)seconds % 60} s" : $"{seconds:0} s";
            var text = $"{time}  ·  ≈ ${model + tools:0.000}  ·  {Session.RunCalls} call{(Session.RunCalls == 1 ? "" : "s")}  ·  {K(input)} in ({K(cacheRead)} cached)  ·  {K(output)} out";
            if (tools > 0) text += $"  ·  tools ${tools:0.00}";
            return text;
        }

        public static void Stop()
        {
            if (QueuedHere.Count > 0) QueuePaused = true; // after a stop, queued messages wait for "Send next"
            if (Session.State == RunState.Waiting && Session.Pending != null)
            {
                CompleteWait("The user stopped the agent while Unity was busy.", true, false);
                Session.AddNotice("info", "Stopped.");
                FinishRun();
                return;
            }
            if (Session.State == RunState.Interrupted)
            {
                Session.State = RunState.Idle;
                Session.Save();
                Changed?.Invoke();
                return;
            }
            cancel?.Cancel();
            if (PendingApproval != null) Resolve(ApprovalDecision.Deny);
            if (PendingQuestion != null) Answer(null);
        }

        /// <summary>Resumes a run that a domain reload cut short.</summary>
        public static void Continue()
        {
            if (Session.State != RunState.Interrupted) return;
            var results = CloseOpenToolUses("Not run: Unity reloaded scripts before this tool ran. Call it again if it is still needed.");
            if (results != null) Session.Messages.Add(new JObject { ["role"] = "user", ["content"] = results });
            if (Session.LastMessage?.Value<string>("role") != "user")
            {
                Session.State = RunState.Idle;
                Session.Save();
                Changed?.Invoke();
                return;
            }
            BeginRunAccounting();
            RunLoop();
        }

        /// <summary>Opens a new chat in the given group (null: at the top level, outside any group).</summary>
        public static void NewChat(string group)
        {
            if (IsBusy) return;
            group = string.IsNullOrWhiteSpace(group) ? null : group.Trim().Replace("/", "-");
            if (Session.Messages.Count == 0 && Session.Notices.Count == 0)
            {
                // Already a fresh chat: just put it where the user asked.
                Session.Group = group;
                Changed?.Invoke();
                return;
            }
            // A new chat starts on the default model (Preferences); it can change it in the window's header.
            Session = new AgentSession { Group = group };
            Session.MarkActive();
            ResultsInProgress.Clear();
            Changed?.Invoke();
        }

        public static void SwitchChat(string id)
        {
            if (IsBusy || id == Session.Id) return;
            var session = AgentSession.Load(id);
            if (session == null) return;
            Session = session;
            Session.MarkActive();
            ResultsInProgress.Clear();
            Changed?.Invoke();
        }

        public static void RenameChat(string title)
        {
            Session.Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
            Session.Save();
            Changed?.Invoke();
        }

        /// <summary>The model service and model this chat uses from the next request on.</summary>
        public static void SetChatModel(string providerId, string modelId)
        {
            if (IsBusy) return;
            Session.Provider = providerId;
            Session.Model = modelId;
            if (Session.Messages.Count > 0 || Session.Notices.Count > 0) Session.Save();
            Changed?.Invoke();
        }

        public static void SetChatGroup(string group)
        {
            Session.Group = string.IsNullOrWhiteSpace(group) ? null : group.Trim().Replace("/", "-");
            Session.Save();
            Changed?.Invoke();
        }

        /// <summary>Moves the open chat to the Archived group (kept in the project, costs still counted) and opens the newest other one.</summary>
        public static void ArchiveChat()
        {
            if (IsBusy || Session.Group == AgentSession.ArchivedGroup) return;
            Session.ArchivedFrom = Session.Group;
            Session.Group = AgentSession.ArchivedGroup;
            Session.Save();
            var archived = Session.Id;
            var next = AgentSession.List().FirstOrDefault(c => c.Id != archived && c.Group != AgentSession.ArchivedGroup);
            Session = (next != null ? AgentSession.Load(next.Id) : null) ?? new AgentSession();
            Session.MarkActive();
            ResultsInProgress.Clear();
            Changed?.Invoke();
        }

        /// <summary>Puts an archived chat back in the group it came from.</summary>
        public static void RestoreChat()
        {
            if (IsBusy || Session.Group != AgentSession.ArchivedGroup) return;
            Session.Group = Session.ArchivedFrom;
            Session.ArchivedFrom = null;
            Session.Save();
            Changed?.Invoke();
        }

        /// <summary>Deletes the open chat's file and opens the newest remaining one.</summary>
        public static void DeleteChat()
        {
            if (IsBusy) return;
            Session.Delete();
            var next = AgentSession.List().FirstOrDefault(c => c.Group != AgentSession.ArchivedGroup);
            Session = (next != null ? AgentSession.Load(next.Id) : null) ?? new AgentSession();
            Session.MarkActive();
            ResultsInProgress.Clear();
            Changed?.Invoke();
        }

        public static void Resolve(ApprovalDecision decision)
        {
            var request = PendingApproval;
            if (request == null) return;
            PendingApproval = null;
            if (decision == ApprovalDecision.AllowAlways) ToolPermissions.Set(request.ToolName, ToolPermission.AlwaysAllow);
            request.Completion.TrySetResult(decision);
            Changed?.Invoke();
        }

        /// <summary>Shows a question with buttons and waits for the user's pick (null if they stopped the agent).</summary>
        public static Task<string> AskUser(List<QuestionItem> questions, CancellationToken token)
        {
            var request = new QuestionRequest { Questions = questions, Completion = new TaskCompletionSource<string>() };
            PendingQuestion = request;
            SetStatus("Waiting for your answer");
            token.Register(() => MainThread.Enqueue(() =>
            {
                if (PendingQuestion == request) Answer(null);
            }));
            Changed?.Invoke();
            return request.Completion.Task;
        }

        public static void Answer(string answer)
        {
            var request = PendingQuestion;
            if (request == null) return;
            PendingQuestion = null;
            request.Completion.TrySetResult(answer);
            Changed?.Invoke();
        }

        // ── The loop ────────────────────────────────────────────────────────────────────

        static async void RunLoop()
        {
            EditorSessionState.SetInt(KeyNoticesAtRunStart, Session.Notices.Count);
            var (provider, poolModel) = ModelProviders.Resolve(Session.Provider, Session.Model);
            // A chat keeps the model it first ran on, even if the default changes later.
            if (string.IsNullOrEmpty(Session.Provider)) { Session.Provider = provider.Id; Session.Model = poolModel.Key; }
            var apiKey = ModelProviders.KeyFor(provider);
            var notReady = ModelProviders.NotReadyReason(provider);
            if (notReady != null)
            {
                Session.AddNotice("error", notReady);
                Session.State = RunState.Idle;
                Session.Save();
                Changed?.Invoke();
                return;
            }

            Session.State = RunState.Running;
            Session.Save();
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            LockReload();
            bool handedOff = false;
            int cutOffToolTurns = 0;

            try
            {
                if (Providers.Mcp.McpHub.HasEnabled)
                {
                    SetStatus("Starting MCP servers…");
                    await Providers.Mcp.McpHub.EnsureStarted(token);
                    await EnsureMainThread();
                }
                for (int round = 0; ; round++)
                {
                    if (round >= MaxToolRounds)
                    {
                        Session.AddNotice("info", $"Paused after {MaxToolRounds} tool rounds. Send a message to let it go on.");
                        break;
                    }

                    SetStatus("Thinking…");
                    var live = new SortedDictionary<int, LiveBlock>();
                    Live = live;
                    Changed?.Invoke();

                    AnthropicResponse response;
                    if (provider.Kind == ProviderKind.OpenAI)
                        response = await StreamOpenAI(provider, poolModel, apiKey, live, token);
                    else
                    {
                        try
                        {
                            var body = BuildRequest(poolModel.Id, out var betas, poolModel.Effort);
                            response = await AnthropicClient.StreamAsync(AgentSettings.AnthropicBaseUrl, apiKey, body, betas, new Listener(live), token, ModelProviders.ExtraHeaders(provider));
                        }
                        catch (AnthropicException e) when (e.Status == 400 && DropUnsupportedFeature(e.Message))
                        {
                            var body = BuildRequest(poolModel.Id, out var betas, poolModel.Effort);
                            response = await AnthropicClient.StreamAsync(AgentSettings.AnthropicBaseUrl, apiKey, body, betas, new Listener(live), token, ModelProviders.ExtraHeaders(provider));
                        }
                    }
                    Live = null;
                    CountUsage(response, provider, poolModel);

                    if (response.StopReason == "refusal")
                    {
                        HandleRefusal(response);
                        break;
                    }

                    await EnsureMainThread();
                    var content = ForHistory(response.Content, out var toolUses);
                    if (content.Count > 0) Session.Messages.Add(new JObject { ["role"] = "assistant", ["content"] = content });
                    Session.Save();
                    Changed?.Invoke();

                    if (toolUses.Count > 0 && (response.StopReason == "tool_use" || response.StopReason == "max_tokens"))
                    {
                        JArray results;
                        var context = new ToolContext
                        {
                            Progress = text => MainThread.Enqueue(() => SetStatus(text)),
                            Cancellation = token,
                        };
                        var deferredIds = new List<string>();
                        if (response.StopReason == "max_tokens")
                        {
                            cutOffToolTurns++;
                            results = new JArray(toolUses.Select(t => ErrorBlock(t.Value<string>("id"),
                                "Not run: the response hit the output limit, so this input may be cut off. Do the work in smaller pieces.")));
                        }
                        else
                        {
                            results = await ExecuteTools(toolUses, response, context, token, deferredIds);
                            await EnsureMainThread();
                        }

                        if (context.DeferKind != null && deferredIds.Count > 0)
                        {
                            if (!token.IsCancellationRequested)
                            {
                                BeginWait(context.DeferKind, results, deferredIds, context.PathsToImport);
                                handedOff = true;
                                return;
                            }
                            if (context.DeferKind == DeferKind.Compile) refreshAfterRun = true;
                        }

                        Session.Messages.Add(new JObject { ["role"] = "user", ["content"] = results });
                        ResultsInProgress.Clear();
                        Session.Save();
                        Changed?.Invoke();
                        if (token.IsCancellationRequested) { Session.AddNotice("info", "Stopped."); break; }
                        if (cutOffToolTurns > 2) { Session.AddNotice("error", "The model kept hitting the output limit. Try a smaller request."); break; }
                        continue;
                    }

                    if (response.StopReason == "pause_turn") continue;
                    if (response.StopReason == "max_tokens") Session.AddNotice("info", "The reply hit the output limit and was cut off.");
                    else if (response.StopReason == "model_context_window_exceeded")
                        Session.AddNotice("error", "The conversation no longer fits the model's context. Start a new chat.");
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                Session.AddNotice("info", "Stopped.");
            }
            catch (AnthropicException e)
            {
                Session.AddNotice("error", e.Message);
            }
            catch (Providers.OpenAI.OpenAIException e)
            {
                Session.AddNotice("error", e.Message);
            }
            catch (Exception e)
            {
                Session.AddNotice("error", $"{e.GetType().Name}: {e.Message}");
                Debug.LogException(e);
            }
            finally
            {
                Live = null;
                if (!handedOff) FinishRun();
            }
        }

        /// <summary>
        /// Continues on the main thread. Awaits normally come back there through Unity's synchronization context;
        /// if one ever does not, this hops back, so Unity APIs and chat saves never run on a worker thread.
        /// </summary>
        static Task EnsureMainThread()
        {
            if (Thread.CurrentThread.ManagedThreadId == mainThreadId) return Task.CompletedTask;
            var hop = new TaskCompletionSource<bool>();
            MainThread.Enqueue(() => hop.TrySetResult(true));
            return hop.Task;
        }

        static void FinishRun()
        {
            // A run that ended in an error or a refusal holds the queue: the user decides whether the rest still makes sense.
            var since = Math.Min(EditorSessionState.GetInt(KeyNoticesAtRunStart, Session.Notices.Count), Session.Notices.Count);
            if (Session.Notices.Skip(since).Any(n => n.Kind == "error" || n.Kind == "refusal") && QueuedHere.Count > 0) QueuePaused = true;
            Session.State = RunState.Idle;
            ResultsInProgress.Clear();
            if (Session.UndoGroup >= 0) Undo.CollapseUndoOperations(Session.UndoGroup);
            SetStatus("");
            UnlockReload();
            if (Session.RunCalls > 0)
            {
                Session.AddNotice("usage", RunSummary());
                Session.RunCalls = 0;
                LogWorkIfForgotten();
            }
            Session.Save();
            Changed?.Invoke();
            if (refreshAfterRun)
            {
                refreshAfterRun = false;
                AssetDatabase.Refresh();
            }
        }

        static async Task<JArray> ExecuteTools(List<JObject> toolUses, AnthropicResponse response, ToolContext context,
            CancellationToken token, List<string> deferredIds)
        {
            var results = new JArray();
            ResultsInProgress.Clear();
            foreach (var use in toolUses)
            {
                var id = use.Value<string>("id");
                var name = use.Value<string>("name");
                var input = use["input"] as JObject ?? new JObject();
                JObject block;

                var tool = ToolRegistry.Get(name);
                if (token.IsCancellationRequested)
                    block = ErrorBlock(id, "Not run: the user stopped the agent.");
                else if (response.InvalidToolInput.TryGetValue(id, out var raw))
                    block = ErrorBlock(id, "INVALID_JSON: the input was not valid JSON, so the tool did not run. Send the call again with valid JSON. Received: " + Clip(raw, 1500));
                else if (tool == null)
                    block = ErrorBlock(id, $"There is no tool named '{name}'.");
                else if (!SchemaCheck.Validate(tool.InputSchema, input, out var problem))
                    block = ErrorBlock(id, $"Invalid input for {name}: {problem}. The tool did not run.");
                else
                {
                    var allowed = true;
                    if (ToolPermissions.ShouldAsk(tool, input))
                    {
                        SetStatus($"Waiting for your approval: {name}");
                        allowed = await AskApproval(tool, input, token) != ApprovalDecision.Deny;
                        await EnsureMainThread();
                    }
                    if (!allowed)
                        block = ErrorBlock(id, token.IsCancellationRequested ? "Not run: the user stopped the agent." : "The user declined this action.");
                    else
                    {
                        SetStatus($"Running {name}…");
                        Session.RunTools.Add(name);
                        ToolResult result;
                        // The agent's own placements are checked whatever tool made them (project setting scene-own).
                        var sceneBefore = tool.Risk != ToolRisk.ReadOnly && name != "check_scene" ? SceneChangeTracker.Take() : null;
                        try
                        {
                            result = await tool.Run(input, context) ?? ToolResult.Error("The tool returned nothing.");
                            await EnsureMainThread();
                            if (sceneBefore != null && !result.IsError && !result.Deferred) result.Text = (result.Text ?? "") + SceneChangeTracker.Report(sceneBefore);
                        }
                        catch (Exception e)
                        {
                            result = ToolResult.Error($"{e.GetType().Name}: {e.Message}");
                            Debug.LogException(e);
                        }
                        if (result.Deferred) deferredIds.Add(id);
                        if (result.CostUsd > 0) Session.ToolCostUsd += result.CostUsd;
                        if (result.TripoCredits > 0) Session.TripoCredits += result.TripoCredits;
                        if (result.ElevenLabsCredits > 0)
                        {
                            Session.ElevenLabsCredits += result.ElevenLabsCredits;
                            Session.ElevenLabsCostUsd += result.CostUsd;
                        }
                        block = result.ToBlock(id);
                    }
                }
                results.Add(block);
                ResultsInProgress[id] = block;
                Changed?.Invoke();
            }
            return results;
        }

        static Task<ApprovalDecision> AskApproval(AgentTool tool, JObject input, CancellationToken token)
        {
            var request = new ApprovalRequest
            {
                ApproveLabel = tool.ApproveLabelFor(input),
                CanAlwaysAllow = true,
                Paid = tool.AlwaysAsk(input),
                ToolName = tool.Name,
                Summary = tool.Summarize(input),
                Detail = ApprovalDetail(tool, input),
                Completion = new TaskCompletionSource<ApprovalDecision>(),
            };
            PendingApproval = request;
            token.Register(() => MainThread.Enqueue(() =>
            {
                if (PendingApproval == request) Resolve(ApprovalDecision.Deny);
            }));
            Changed?.Invoke();
            return request.Completion.Task;
        }

        static string ApprovalDetail(AgentTool tool, JObject input)
        {
            switch (tool.Name)
            {
                case "execute_csharp":
                    return input.Value<string>("code") + (input["extra_code"] != null ? "\n\n" + input.Value<string>("extra_code") : "");
                case "write_file":
                    return input.Value<string>("path") + "\n\n" + Clip(input.Value<string>("content"), 6000);
                case "edit_file":
                    return input.Value<string>("path") + "\n\n- " + Clip(input.Value<string>("old_text"), 3000) + "\n\n+ " + Clip(input.Value<string>("new_text"), 3000);
                default:
                    return Clip(input.ToString(Newtonsoft.Json.Formatting.Indented), 6000);
            }
        }

        // ── Waiting for compiles and play mode ──────────────────────────────────────────

        static void BeginWait(string kind, JArray results, List<string> deferredIds, List<string> paths)
        {
            Session.Pending = new PendingWait
            {
                Kind = kind,
                ToolResults = results,
                DeferredIds = deferredIds,
                Paths = paths.ToList(),
                DomainId = DomainId,
                StartedUtcTicks = DateTime.UtcNow.Ticks,
            };
            Session.State = RunState.Waiting;
            EditorSessionState.SetBool(KeyCompileStarted, false);
            EditorSessionState.SetBool(KeyCompileFinished, false);
            EditorSessionState.SetString(KeyCompileErrors, "");
            Session.Save();
            SetStatus(kind == DeferKind.Compile ? "Waiting for Unity to compile…"
                : kind == DeferKind.EnterPlayMode ? "Entering play mode…" : "Exiting play mode…");
            Changed?.Invoke();
            UnlockReload();

            switch (kind)
            {
                case DeferKind.Compile:
                    foreach (var path in paths) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    AssetDatabase.Refresh();
                    break;
                case DeferKind.EnterPlayMode:
                    EditorApplication.EnterPlaymode();
                    break;
                case DeferKind.ExitPlayMode:
                    EditorApplication.ExitPlaymode();
                    break;
            }
        }

        static void PollWait()
        {
            var pending = Session.Pending;
            var elapsed = (DateTime.UtcNow - new DateTime(pending.StartedUtcTicks, DateTimeKind.Utc)).TotalSeconds;
            bool busy = EditorApplication.isCompiling || EditorApplication.isUpdating;
            bool reloaded = pending.DomainId != DomainId;
            string status = null;
            bool failed = false;

            switch (pending.Kind)
            {
                case DeferKind.Compile:
                {
                    if (busy) break;
                    bool started = EditorSessionState.GetBool(KeyCompileStarted, false);
                    bool finished = EditorSessionState.GetBool(KeyCompileFinished, false);
                    var errors = EditorSessionState.GetString(KeyCompileErrors, "");
                    if (errors.Length > 0 && (finished || reloaded)) { status = "Compilation failed:\n" + errors; failed = true; }
                    else if (reloaded) status = "Compiled without errors.";
                    else if (!started && elapsed > 5) status = "Saved; Unity had nothing to recompile.";
                    else if (finished && elapsed > 60) status = "Compiled without errors (scripts not reloaded yet).";
                    else if (elapsed > 600) { status = "Gave up waiting for compilation after 10 minutes; check read_console."; failed = true; }
                    break;
                }
                case DeferKind.EnterPlayMode:
                {
                    bool expectReload = !(EditorSettings.enterPlayModeOptionsEnabled &&
                                          (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) != 0);
                    if (EditorApplication.isPlaying && !busy && (expectReload ? reloaded : elapsed > 1)) status = "Play mode is running.";
                    else if (!EditorApplication.isPlayingOrWillChangePlaymode && elapsed > 5)
                    {
                        status = "Unity did not enter play mode (usually compile errors; check read_console).";
                        failed = true;
                    }
                    else if (elapsed > 180) { status = "Gave up waiting for play mode."; failed = true; }
                    break;
                }
                case DeferKind.ExitPlayMode:
                {
                    if (!EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode && !busy)
                        status = "Play mode stopped; the scene is back to its edit-mode state.";
                    else if (elapsed > 120) { status = "Gave up waiting for play mode to stop."; failed = true; }
                    break;
                }
                default:
                    status = "Unknown wait.";
                    failed = true;
                    break;
            }

            if (status != null) CompleteWait(status, failed, true);
        }

        static void CompleteWait(string status, bool failed, bool resume)
        {
            var pending = Session.Pending;
            Session.Pending = null;
            foreach (var result in pending.ToolResults.OfType<JObject>())
            {
                if (!pending.DeferredIds.Contains(result.Value<string>("tool_use_id"))) continue;
                if (result["content"] is JArray parts)
                {
                    var first = parts.OfType<JObject>().FirstOrDefault(p => p.Value<string>("type") == "text");
                    if (first != null) first["text"] = first.Value<string>("text") + "\n" + status;
                    else parts.Insert(0, TextBlock(status));
                }
                else result["content"] = (result.Value<string>("content") ?? "") + "\n" + status;
                if (failed) result["is_error"] = true;
            }
            Session.Messages.Add(new JObject { ["role"] = "user", ["content"] = pending.ToolResults });
            ResultsInProgress.Clear();
            Session.State = resume ? RunState.Running : RunState.Idle;
            Session.Save();
            Changed?.Invoke();
            if (resume) RunLoop();
        }

        static void OnAssemblyCompiled(string assemblyPath, CompilerMessage[] messages)
        {
            var errors = messages.Where(m => m.type == CompilerMessageType.Error).Select(m => m.message).ToList();
            if (errors.Count == 0) return;
            var existing = EditorSessionState.GetString(KeyCompileErrors, "");
            var lines = existing.Length == 0 ? new List<string>() : existing.Split('\n').ToList();
            foreach (var e in errors)
                if (lines.Count < 40 && !lines.Contains(e)) lines.Add(e);
            EditorSessionState.SetString(KeyCompileErrors, string.Join("\n", lines));
        }

        /// <summary>Runs an action on the editor's main thread (now if already there), e.g. an EditorPrefs write from a worker.</summary>
        public static void OnMainThread(Action action)
        {
            if (Thread.CurrentThread.ManagedThreadId == mainThreadId) action();
            else MainThread.Enqueue(action);
        }

        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == mainThreadId;

        static void Update()
        {
            while (MainThread.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception e) { Debug.LogException(e); }
            }
            if (Session.State == RunState.Waiting && Session.Pending != null) PollWait();
            if (queue != null && queue.Count > 0 || EditorSessionState.GetString(KeyQueue, "[]").Length > 2) PumpQueue();
        }

        // ── Request and history ─────────────────────────────────────────────────────────

        static bool DropUnsupportedFeature(string message)
        {
            message = message ?? "";
            if (!noBlockBinding && (message.Contains("block_binding") || message.Contains("thinking-binding")))
            {
                noBlockBinding = true;
                Debug.LogWarning("[AI Agent] The API refused thinking.block_binding; sending requests without it. " + message);
                return true;
            }
            if (!noWebSearch && message.Contains("web_search"))
            {
                noWebSearch = true;
                Debug.LogWarning("[AI Agent] The API refused the web search tool; continuing without it. " + message);
                return true;
            }
            return false;
        }

        static JObject BuildRequest(string model, out List<string> betas, string effort = null)
        {
            var info = ModelCatalog.Find(model);
            // A mislabelled image anywhere in the history fails every later request; fix it in the chat itself.
            if (ImageData.Repair(Session.Messages) > 0) Session.Save();
            var messages = new JArray();
            foreach (var message in Session.Messages)
            {
                var copy = (JObject)message.DeepClone();
                // Reasoning text from another service has no signature, which Claude would reject: it stays on screen only.
                if (copy["content"] is JArray blocks)
                    foreach (var unsigned in blocks.OfType<JObject>().Where(b => b.Value<string>("type") == "thinking" && b["signature"] == null).ToList())
                        unsigned.Remove();
                if (copy["content"] is JArray left && left.Count == 0) continue;
                messages.Add(copy);
            }

            var body = new JObject
            {
                ["model"] = model,
                ["max_tokens"] = AgentSettings.MaxOutputTokens,
                ["stream"] = true,
                ["system"] = SystemPrompt.Blocks(),
                ["tools"] = ToolRegistry.ApiDefinitions(AgentSettings.WebSearch && !noWebSearch),
                ["messages"] = messages,
                // drop_block: thinking blocks the API cannot verify (a chat continued on another account, or a
                // message taken out after a refusal) are dropped instead of failing the request.
                ["thinking"] = new JObject
                {
                    ["type"] = "adaptive",
                    ["display"] = "summarized",
                    ["block_binding"] = new JObject { ["prefix_mismatch_behavior"] = "drop_block" },
                },
                ["output_config"] = new JObject { ["effort"] = AgentSettings.EffortLevels.Contains(effort) ? effort : AgentSettings.Effort },
                // Caches the system prompt, the tools and the history up to the last block.
                ["cache_control"] = new JObject { ["type"] = "ephemeral" },
            };
            betas = new List<string>();
            if (noBlockBinding) ((JObject)body["thinking"]).Remove("block_binding");
            else betas.Add("thinking-binding-controls-2026-08-01");
            if (info.ServerFallback)
            {
                // If a safety classifier declines, the API retries on a suitable fallback model in the same call.
                body["fallbacks"] = "default";
                betas.Add("server-side-fallback-2026-07-01");
            }
            return body;
        }

        /// <summary>
        /// Blocks to keep in the history, and the tool calls to run. After a mid-response fallback, thinking
        /// and tool_use blocks before the last fallback block belong to the declined attempt and are dropped.
        /// </summary>
        static JArray ForHistory(JArray content, out List<JObject> toolUses)
        {
            int lastFallback = -1;
            for (int i = 0; i < content.Count; i++)
                if (content[i].Value<string>("type") == "fallback") lastFallback = i;

            var kept = new JArray();
            toolUses = new List<JObject>();
            for (int i = 0; i < content.Count; i++)
            {
                var block = (JObject)content[i];
                var type = block.Value<string>("type");
                if (i < lastFallback && type != "text" && type != "fallback") continue;
                if (type == "text" && string.IsNullOrEmpty(block.Value<string>("text"))) continue;
                kept.Add(block);
                if (type == "tool_use" && i > lastFallback) toolUses.Add(block);
            }
            return kept;
        }

        static void HandleRefusal(AnthropicResponse response)
        {
            var category = response.StopDetails?.Value<string>("category");
            var explanation = response.StopDetails?.Value<string>("explanation");
            var text = "The model declined this request" + (string.IsNullOrEmpty(category) ? "." : $" ({category}).");
            if (!string.IsNullOrEmpty(explanation)) text += " " + explanation.TrimEnd() + (explanation.TrimEnd().EndsWith(".") ? "" : ".");

            var last = Session.LastMessage;
            if (last != null && last.Value<string>("role") == "user" && !HasToolResults(last))
            {
                var typed = (last["content"] as JArray)?.OfType<JObject>()
                    .Where(b => b.Value<string>("type") == "text" && !(b.Value<string>("text") ?? "").StartsWith("<editor_context>"))
                    .Select(b => b.Value<string>("text"));
                Session.Messages.RemoveAt(Session.Messages.Count - 1);
                text += " Your message was taken out of the conversation; rephrase it and send again."
                        + (typed != null ? "\nIt was: " + Clip(string.Join(" ", typed), 400) : "");
            }
            Session.AddNotice("refusal", text);
        }

        static bool HasToolResults(JObject message) =>
            message["content"] is JArray blocks && blocks.OfType<JObject>().Any(b => b.Value<string>("type") == "tool_result");

        /// <summary>If the last assistant turn has tool calls without results, returns error results for them.</summary>
        static JArray CloseOpenToolUses(string reason)
        {
            var last = Session.LastMessage;
            if (last == null || last.Value<string>("role") != "assistant" || !(last["content"] is JArray blocks)) return null;
            var ids = blocks.OfType<JObject>().Where(b => b.Value<string>("type") == "tool_use").Select(b => b.Value<string>("id")).ToList();
            if (ids.Count == 0) return null;
            return new JArray(ids.Select(id => ErrorBlock(id, reason)));
        }

        // ── OpenAI-compatible services ──────────────────────────────────────────────────
        // Services differ in small ways: some refuse stream_options, OpenAI's newer models want max_completion_tokens,
        // some cap the output lower. Each refusal flips one switch and the request goes again (remembered per service).
        static readonly Dictionary<string, (bool usage, int tokens)> openAIQuirks = new Dictionary<string, (bool, int)>();
        // Models that refused reasoning_effort (provider/model): sent without it from then on.
        static readonly HashSet<string> noReasoningEffort = new HashSet<string>();

        static async Task<AnthropicResponse> StreamOpenAI(ProviderConfig provider, PoolModel model, string apiKey, SortedDictionary<int, LiveBlock> live, CancellationToken token)
        {
            var system = string.Join("\n\n", SystemPrompt.Blocks().OfType<JObject>().Select(b => b.Value<string>("text")).Where(t => !string.IsNullOrEmpty(t)));
            var tools = ToolRegistry.ApiDefinitions(false);
            if (!openAIQuirks.TryGetValue(provider.Id, out var quirks))
                quirks = (true, provider.BaseUrl != null && provider.BaseUrl.Contains("api.openai.com") ? 2 : 1); // tokens: 0 none, 1 max_tokens, 2 max_completion_tokens
            for (int attempt = 0; ; attempt++)
            {
                var body = Providers.OpenAI.OpenAIClient.BuildRequest(model.Id, system, Session.Messages, tools,
                    Math.Min(AgentSettings.MaxOutputTokens, 16384), quirks.usage, quirks.tokens == 2);
                if (quirks.tokens == 0) { body.Remove("max_tokens"); body.Remove("max_completion_tokens"); }
                if (!string.IsNullOrEmpty(model.Effort) && !noReasoningEffort.Contains(provider.Id + "/" + model.Id))
                    body["reasoning_effort"] = model.Effort == "xhigh" || model.Effort == "max" ? "high" : model.Effort;
                try
                {
                    var response = await Providers.OpenAI.OpenAIClient.StreamAsync(provider.BaseUrl, apiKey, body, new Listener(live), token, ModelProviders.ExtraHeaders(provider));
                    openAIQuirks[provider.Id] = quirks;
                    return response;
                }
                catch (Providers.OpenAI.OpenAIException e) when (e.Status == 400 && attempt < 3)
                {
                    var message = e.Message.ToLowerInvariant();
                    if (body["reasoning_effort"] != null && (message.Contains("reasoning_effort") || message.Contains("reasoning"))) noReasoningEffort.Add(provider.Id + "/" + model.Id);
                    else if (quirks.usage && message.Contains("stream_options")) quirks.usage = false;
                    else if (message.Contains("max_completion_tokens") && quirks.tokens == 1) quirks.tokens = 2;
                    else if ((message.Contains("max_tokens") || message.Contains("max_completion_tokens") || message.Contains("maximum")) && quirks.tokens != 0) quirks.tokens = quirks.tokens == 2 ? 1 : 0;
                    else throw;
                }
            }
        }

        static void CountUsage(AnthropicResponse response, ProviderConfig provider, PoolModel model)
        {
            var usage = response.Usage;
            if (usage == null) return;
            Session.RunCalls++;
            Session.InputTokens += usage.Value<long?>("input_tokens") ?? 0;
            Session.OutputTokens += usage.Value<long?>("output_tokens") ?? 0;
            Session.CacheReadTokens += usage.Value<long?>("cache_read_input_tokens") ?? 0;
            Session.CacheWriteTokens += usage.Value<long?>("cache_creation_input_tokens") ?? 0;
            Session.CostUsd += ModelProviders.Cost(provider, model, response.Model, usage);
        }

        /// <summary>For a chat in a group (a work area): its name and the other chats there, so the agent keeps to its area.</summary>
        static string ChatInfoForPrompt()
        {
            if (string.IsNullOrWhiteSpace(Session.Group)) return null;
            var chats = AgentSession.List();
            var mates = chats.Where(c => c.Group == Session.Group && c.Id != Session.Id).Select(c => "“" + c.Title + "”").Take(12).ToList();
            var groups = chats.Select(c => c.Group).Where(g => !string.IsNullOrWhiteSpace(g) && g != Session.Group && g != AgentSession.ArchivedGroup).Distinct().Take(12).ToList();
            var sb = new StringBuilder("<chat_info>\n");
            sb.AppendLine($"This chat: “{Session.Title}” in the group (work area) {Session.Group}.");
            if (mates.Count > 0) sb.AppendLine("Other chats in this group: " + string.Join(", ", mates) + ".");
            if (groups.Count > 0) sb.AppendLine("Other groups: " + string.Join(", ", groups) + ". Work for them goes to a chat in their group (create_task_chat).");
            sb.Append("</chat_info>");
            return sb.ToString();
        }

        static string EditorContext()
        {
            var sb = new StringBuilder("<editor_context>\n");
            sb.Append("Unity ").Append(Application.unityVersion).Append("; play mode ")
              .AppendLine(EditorApplication.isPlaying ? (EditorApplication.isPaused ? "on (paused)" : "on") : "off");
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                sb.Append("Scene: ").Append(scene.name).Append(" (").Append(string.IsNullOrEmpty(scene.path) ? "never saved" : scene.path).Append(')');
                if (scene == SceneManager.GetActiveScene()) sb.Append(" [active]");
                if (scene.isDirty) sb.Append(" [unsaved changes]");
                sb.AppendLine();
            }
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) sb.Append("Editing prefab: ").AppendLine(stage.assetPath);
            var selection = Selection.gameObjects;
            if (selection.Length > 0)
                sb.Append("Selected: ").AppendLine(string.Join(", ", selection.Take(8).Select(ObjectResolver.Describe)) + (selection.Length > 8 ? $" (+{selection.Length - 8})" : ""));
            else if (Selection.activeObject != null)
                sb.Append("Selected asset: ").AppendLine(AssetDatabase.GetAssetPath(Selection.activeObject));
            sb.Append("</editor_context>");
            return sb.ToString();
        }

        // ── Helpers ─────────────────────────────────────────────────────────────────────

        static JObject TextBlock(string text) => new JObject { ["type"] = "text", ["text"] = text };

        static JObject ErrorBlock(string id, string text) =>
            new JObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = text, ["is_error"] = true };

        static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        static void SetStatus(string status)
        {
            Status = status;
            LiveChanged?.Invoke();
        }

        static void LockReload()
        {
            if (reloadLocked) return;
            EditorApplication.LockReloadAssemblies();
            reloadLocked = true;
            EditorSessionState.SetBool(KeyReloadLocked, true);
        }

        static void UnlockReload()
        {
            if (!reloadLocked) return;
            EditorApplication.UnlockReloadAssemblies();
            reloadLocked = false;
            EditorSessionState.SetBool(KeyReloadLocked, false);
        }

        /// <summary>Hands streaming events from the worker thread to the main thread.</summary>
        sealed class Listener : IStreamListener
        {
            readonly SortedDictionary<int, LiveBlock> target;
            public Listener(SortedDictionary<int, LiveBlock> target) { this.target = target; }

            public void OnReset() => MainThread.Enqueue(() =>
            {
                target.Clear();
                LiveChanged?.Invoke();
            });

            public void OnBlockStart(int index, string type, string toolName) => MainThread.Enqueue(() =>
            {
                target[index] = new LiveBlock { Type = type, ToolName = toolName };
                LiveChanged?.Invoke();
            });

            public void OnDelta(int index, string kind, string text) => MainThread.Enqueue(() =>
            {
                if (target.TryGetValue(index, out var block)) block.Text.Append(text);
                LiveChanged?.Invoke();
            });

            public void OnRetry(int attempt, TimeSpan delay, string reason) => MainThread.Enqueue(() =>
                SetStatus($"Retrying in {delay.TotalSeconds:0} s ({Clip(reason, 80)})…"));
        }
    }
}
