using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Sonsuzdongu.AIAgent
{
    public sealed class CostTotals
    {
        public double Claude, Fal, ElevenLabsUsd;
        public long ElevenLabsCredits;
        public long TripoCredits;
        public int Chats, Archived, Deleted;
        public readonly Dictionary<string, double> ByGroup = new Dictionary<string, double>();
        public double Total => Claude + Fal + ElevenLabsUsd;
    }

    /// <summary>
    /// What the whole project has spent: every chat in AIAgent/Chats (archived ones too) and the chats deleted on this
    /// computer. Each file is read once per change (the cache keys on its write time), skipping the messages.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class ProjectCosts
    {
        struct Entry
        {
            public DateTime Stamp;
            public long Length;
            public double Model, Tools, ElevenLabs;
            public long Credits, Tripo;
            public string Group;
        }

        static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>();
        static readonly HashSet<string> Skip = new HashSet<string> { "Messages", "Notices", "Pending", "AlwaysAllowedTools", "RunTools" };

        public static CostTotals Compute(AgentSession live)
        {
            var totals = new CostTotals();
            var seen = new HashSet<string>();
            void Add(string group, double model, double tools, double eleven, long credits, long tripo)
            {
                totals.TripoCredits += tripo;
                var fal = Math.Max(0, tools - eleven);
                totals.Claude += model;
                totals.Fal += fal;
                totals.ElevenLabsUsd += eleven;
                totals.ElevenLabsCredits += credits;
                var key = string.IsNullOrEmpty(group) ? "(no group)" : group;
                totals.ByGroup[key] = (totals.ByGroup.TryGetValue(key, out var v) ? v : 0) + model + tools;
            }

            if (Directory.Exists(AgentSession.ChatsFolder))
                foreach (var file in Directory.GetFiles(AgentSession.ChatsFolder, "*.json"))
                {
                    var id = Path.GetFileNameWithoutExtension(file);
                    seen.Add(id);
                    if (live != null && id == live.Id) continue;
                    if (!TryRead(file, out var e)) continue;
                    totals.Chats++;
                    if (e.Group == AgentSession.ArchivedGroup) totals.Archived++;
                    Add(e.Group, e.Model, e.Tools, e.ElevenLabs, e.Credits, e.Tripo);
                }
            if (live != null && (live.CostUsd > 0 || live.ToolCostUsd > 0 || seen.Contains(live.Id)))
            {
                totals.Chats++;
                if (live.Group == AgentSession.ArchivedGroup) totals.Archived++;
                Add(live.Group, live.CostUsd, live.ToolCostUsd, live.ElevenLabsCostUsd, live.ElevenLabsCredits, live.TripoCredits);
            }

            var trash = Path.Combine("Library", "AIAgent", "DeletedChats");
            if (Directory.Exists(trash))
                foreach (var file in Directory.GetFiles(trash, "*.json"))
                {
                    // Deleted copies are named <time>-<id>.json; a chat restored to the project is counted there.
                    var name = Path.GetFileNameWithoutExtension(file);
                    var id = name.Length > 32 ? name.Substring(name.Length - 32) : name;
                    if (seen.Contains(id) || (live != null && id == live.Id) || !TryRead(file, out var e)) continue;
                    seen.Add(id);
                    totals.Deleted++;
                    Add("Deleted", e.Model, e.Tools, e.ElevenLabs, e.Credits, e.Tripo);
                }
            return totals;
        }

        static bool TryRead(string file, out Entry entry)
        {
            entry = default;
            try
            {
                var info = new FileInfo(file);
                if (Cache.TryGetValue(file, out var cached) && cached.Stamp == info.LastWriteTimeUtc && cached.Length == info.Length)
                {
                    entry = cached;
                    return true;
                }
                entry.Stamp = info.LastWriteTimeUtc;
                entry.Length = info.Length;
                using (var reader = new JsonTextReader(new StreamReader(file)))
                {
                    while (reader.Read())
                    {
                        if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                        var name = (string)reader.Value;
                        if (!reader.Read()) break;
                        if (Skip.Contains(name)) { reader.Skip(); continue; }
                        switch (name)
                        {
                            case "CostUsd": entry.Model = Number(reader.Value); break;
                            case "ToolCostUsd": entry.Tools = Number(reader.Value); break;
                            case "ElevenLabsCostUsd": entry.ElevenLabs = Number(reader.Value); break;
                            case "ElevenLabsCredits": entry.Credits = (long)Number(reader.Value); break;
                            case "TripoCredits": entry.Tripo = (long)Number(reader.Value); break;
                            case "Group": entry.Group = reader.Value as string; break;
                            default: if (reader.TokenType == JsonToken.StartObject || reader.TokenType == JsonToken.StartArray) reader.Skip(); break;
                        }
                    }
                }
                Cache[file] = entry;
                return true;
            }
            catch (Exception) { return false; }
        }

        static double Number(object value) => value is double d ? d : value is long l ? l : value is int i ? i : 0;

        public static string Money(double usd) => usd >= 100 ? $"${usd:0}" : usd >= 10 ? $"${usd:0.0}" : $"${usd:0.00}";
    }
}
