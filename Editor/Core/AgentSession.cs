using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent
{
    public static class RunState
    {
        public const string Idle = "idle";
        public const string Running = "running";
        /// <summary>Tool results are held back until Unity compiles or changes play mode (survives domain reloads).</summary>
        public const string Waiting = "waiting";
        /// <summary>A domain reload cut a run short; the user can continue it.</summary>
        public const string Interrupted = "interrupted";
    }

    public sealed class Notice
    {
        public int AfterMessage;
        public string Kind; // info, error, refusal
        public string Text;
    }

    public sealed class PendingWait
    {
        public string Kind;
        public JArray ToolResults = new JArray();
        public List<string> DeferredIds = new List<string>();
        public List<string> Paths = new List<string>();
        public string DomainId;
        public long StartedUtcTicks;
    }

    public sealed class ChatInfo
    {
        public string Id;
        public string Title;
        public string Group;
        public DateTime CreatedUtc;
        public DateTime UpdatedUtc;
    }

    /// <summary>
    /// One conversation. Messages are kept exactly as the API returned them (thinking blocks and their
    /// signatures included) and the history is only appended to. Chats are saved inside the project, in
    /// AIAgent/Chats next to Assets (Unity does not import that folder, version control keeps it), so
    /// whoever gets the project can carry on the conversation. Run-time fields (waits, undo group,
    /// "always allow" answers) only count on the machine that saved them.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public sealed class AgentSession
    {
        // Metadata first: listing chats reads only up to "Messages".
        public string Id = Guid.NewGuid().ToString("N");
        public string Title;
        public string Group;
        /// <summary>The model service and model this chat talks to (ModelProviders); empty means the defaults.</summary>
        public string Provider;
        public string Model;
        public DateTime CreatedUtc = DateTime.UtcNow;
        public DateTime UpdatedUtc = DateTime.UtcNow;
        public string Machine;
        /// <summary>Text put into the input box when the chat is opened (a task brief from another chat).</summary>
        public string Draft;
        public List<JObject> Messages = new List<JObject>();
        public List<Notice> Notices = new List<Notice>();
        public string State = RunState.Idle;
        public PendingWait Pending;
        public int UndoGroup = -1;
        public List<string> AlwaysAllowedTools = new List<string>();
        public double CostUsd;
        public long InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens;

        // The request being worked on now (for the per-request summary line).
        public double RunStartCost;
        public long RunStartInput, RunStartOutput, RunStartCacheRead, RunStartCacheWrite;
        public int RunCalls;
        /// <summary>Money spent by paid tools (fal.ai, …), on top of model tokens.</summary>
        public double ToolCostUsd, RunStartToolCost;
        /// <summary>ElevenLabs credits used in this chat and their dollar estimate (also counted in ToolCostUsd).</summary>
        public long ElevenLabsCredits;
        public double ElevenLabsCostUsd;
        /// <summary>Tripo Studio credits (the user's plan, reference rates).</summary>
        public long TripoCredits;
        /// <summary>The group an archived chat came from (its Group is then ArchivedGroup).</summary>
        public string ArchivedFrom;
        public const string ArchivedGroup = "Archived";
        public long RunStartedUtcTicks;
        public List<string> RunTools = new List<string>();

        public const string ChatsFolder = "AIAgent/Chats";
        static string LocalFolder => Path.Combine("Library", "AIAgent");
        static string ActiveFile => Path.Combine(LocalFolder, "active-chat.txt");
        string FilePath => Path.Combine(ChatsFolder, Id + ".json");

        static string thisMachine;
        static string ThisMachine
        {
            get
            {
                if (thisMachine != null) return thisMachine;
                var raw = UnityEngine.SystemInfo.deviceUniqueIdentifier + "|" + Environment.UserName;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    thisMachine = BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(raw)), 0, 6).Replace("-", "").ToLowerInvariant();
                return thisMachine;
            }
        }

        /// <summary>The chat this user had open last, or the newest one, or a new one.</summary>
        public static AgentSession LoadActive()
        {
            MigrateOldSession();
            string id = null;
            try { if (File.Exists(ActiveFile)) id = File.ReadAllText(ActiveFile).Trim(); }
            catch (IOException) { /* none */ }
            var session = !string.IsNullOrEmpty(id) ? Load(id) : null;
            if (session == null)
            {
                var newest = List().FirstOrDefault();
                if (newest != null) session = Load(newest.Id);
            }
            return session ?? new AgentSession();
        }

        public static AgentSession Load(string id)
        {
            var path = Path.Combine(ChatsFolder, id + ".json");
            if (!File.Exists(path)) return null;
            try
            {
                var session = JsonConvert.DeserializeObject<AgentSession>(File.ReadAllText(path));
                if (session == null) return null;
                if (session.Machine != ThisMachine) session.ResetLocalState();
                return session;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[AI Agent] Could not read chat {path}: {e.Message}");
                return null;
            }
        }

        /// <summary>A chat saved on another machine: its waits, undo group and approvals do not apply here.</summary>
        void ResetLocalState()
        {
            if (State == RunState.Running || State == RunState.Waiting)
            {
                State = Pending != null || LastMessage?.Value<string>("role") == "user" ? RunState.Interrupted : RunState.Idle;
                if (Pending != null)
                {
                    // Close the held-back tool calls so the history stays valid.
                    foreach (var result in Pending.ToolResults.OfType<JObject>())
                        if (Pending.DeferredIds.Contains(result.Value<string>("tool_use_id")))
                            result["content"] = (result["content"]?.ToString() ?? "") + "\nThe result was not confirmed: the chat moved to another computer.";
                    Messages.Add(new JObject { ["role"] = "user", ["content"] = Pending.ToolResults });
                }
            }
            Pending = null;
            UndoGroup = -1;
            AlwaysAllowedTools = new List<string>();
            RunCalls = 0;
        }

        static readonly object SaveLock = new object();

        /// <summary>
        /// Writes a new file next to the old one and swaps it in; the old file is never deleted first and the
        /// previous version stays as .bak, so a failed or overlapping save cannot lose the chat.
        /// </summary>
        public void Save()
        {
            lock (SaveLock)
            {
                UpdatedUtc = DateTime.UtcNow;
                Machine = ThisMachine;
                Directory.CreateDirectory(ChatsFolder);
                var json = JsonConvert.SerializeObject(this, Formatting.Indented);
                var temp = $"{FilePath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temp, json);
                try
                {
                    var backups = Path.Combine(LocalFolder, "ChatBackups");
                    Directory.CreateDirectory(backups);
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, Path.Combine(backups, Id + ".json.bak"), true);
                    else File.Move(temp, FilePath);
                }
                catch (Exception)
                {
                    // Fall back to overwriting in place; the old file is still there if this fails too.
                    File.Copy(temp, FilePath, true);
                    File.Delete(temp);
                }
                MarkActive();
            }
        }

        public void MarkActive()
        {
            Directory.CreateDirectory(LocalFolder);
            File.WriteAllText(ActiveFile, Id);
        }

        /// <summary>Moves the chat to Library/AIAgent/DeletedChats on this computer, where it can still be recovered by hand.</summary>
        public void Delete()
        {
            lock (SaveLock)
            {
                if (!File.Exists(FilePath)) return;
                var trash = Path.Combine(LocalFolder, "DeletedChats");
                Directory.CreateDirectory(trash);
                File.Copy(FilePath, Path.Combine(trash, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Id}.json"), true);
                File.Delete(FilePath);
            }
        }

        /// <summary>All chats of the project, newest first. Reads each file only up to its messages.</summary>
        public static List<ChatInfo> List()
        {
            var list = new List<ChatInfo>();
            if (!Directory.Exists(ChatsFolder)) return list;
            foreach (var file in Directory.GetFiles(ChatsFolder, "*.json"))
            {
                try
                {
                    var info = new ChatInfo { Id = Path.GetFileNameWithoutExtension(file) };
                    using (var reader = new JsonTextReader(new StreamReader(file)))
                    {
                        while (reader.Read())
                        {
                            if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                            var name = (string)reader.Value;
                            if (name == "Messages") break;
                            reader.Read();
                            switch (name)
                            {
                                case "Title": info.Title = reader.Value as string; break;
                                case "Group": info.Group = reader.Value as string; break;
                                case "CreatedUtc": if (reader.Value is DateTime c) info.CreatedUtc = c; break;
                                case "UpdatedUtc": if (reader.Value is DateTime u) info.UpdatedUtc = u; break;
                            }
                        }
                    }
                    list.Add(info);
                }
                catch (Exception) { /* a broken file is skipped */ }
            }
            return list.OrderByDescending(c => c.UpdatedUtc).ToList();
        }

        /// <summary>The first version kept one chat in Library/AIAgent/session.json.</summary>
        static void MigrateOldSession()
        {
            var old = Path.Combine(LocalFolder, "session.json");
            if (!File.Exists(old)) return;
            try
            {
                var session = JsonConvert.DeserializeObject<AgentSession>(File.ReadAllText(old));
                if (session != null && session.Messages.Count > 0) session.Save();
                File.Delete(old);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[AI Agent] Could not move the old chat into the project: " + e.Message);
            }
        }

        public void AddNotice(string kind, string text) =>
            Notices.Add(new Notice { AfterMessage = Messages.Count, Kind = kind, Text = text });

        [JsonIgnore]
        public JObject LastMessage => Messages.Count == 0 ? null : Messages[Messages.Count - 1];
    }
}
