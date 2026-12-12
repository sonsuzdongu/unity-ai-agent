using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Providers.ElevenLabs;
using Sonsuzdongu.AIAgent.Providers.Fal;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.Tools
{
    public enum AudioUse { Effect, Speech, Music }

    public static class AudioFiles
    {
        /// <summary>A WAV file around 16-bit little-endian PCM.</summary>
        public static byte[] Wav(byte[] pcm, int sampleRate, int channels)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                int blockAlign = channels * 2;
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + pcm.Length);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)channels);
                w.Write(sampleRate);
                w.Write(sampleRate * blockAlign);
                w.Write((short)blockAlign);
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(pcm.Length);
                w.Write(pcm);
                return stream.ToArray();
            }
        }

        /// <summary>
        /// ElevenLabs PCM carries no header: sound effects and music come back as interleaved stereo, speech as mono.
        /// With a known length the channel count follows from the byte count.
        /// </summary>
        public static int GuessChannels(int byteCount, int sampleRate, double? expectedSeconds, int fallback)
        {
            if (expectedSeconds == null || expectedSeconds <= 0) return fallback;
            double monoSeconds = byteCount / 2.0 / sampleRate;
            return monoSeconds / expectedSeconds.Value > 1.5 ? 2 : 1;
        }

        /// <summary>Import settings by use: short effects decompress on load, voice is mono, music streams.</summary>
        public static void ConfigureImport(string path, AudioUse use)
        {
            if (!(AssetImporter.GetAtPath(path) is AudioImporter importer)) return;
            var settings = importer.defaultSampleSettings;
            switch (use)
            {
                case AudioUse.Effect:
                    settings.loadType = AudioClipLoadType.DecompressOnLoad;
                    settings.compressionFormat = AudioCompressionFormat.Vorbis;
                    settings.quality = 0.7f;
                    break;
                case AudioUse.Speech:
                    settings.loadType = AudioClipLoadType.CompressedInMemory;
                    settings.compressionFormat = AudioCompressionFormat.Vorbis;
                    settings.quality = 0.6f;
                    importer.forceToMono = true;
                    break;
                case AudioUse.Music:
                    settings.loadType = AudioClipLoadType.Streaming;
                    settings.compressionFormat = AudioCompressionFormat.Vorbis;
                    settings.quality = 0.7f;
                    importer.loadInBackground = true;
                    break;
            }
            importer.defaultSampleSettings = settings;
            importer.SaveAndReimport();
        }
    }

    /// <summary>Plays clips in the editor through Unity's internal AudioUtil (guarded: it is not a public API).</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class AudioPreview
    {
        static readonly Type Util = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.AudioUtil");
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        public static void Play(AudioClip clip)
        {
            if (clip == null || Util == null) return;
            Stop();
            try
            {
                var method = Util.GetMethod("PlayPreviewClip", Static, null, new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
                method?.Invoke(null, new object[] { clip, 0, false });
            }
            catch (Exception) { /* no preview on this version */ }
        }

        public static void Stop()
        {
            try { Util?.GetMethod("StopAllPreviewClips", Static)?.Invoke(null, null); }
            catch (Exception) { /* nothing to stop */ }
        }
    }

    /// <summary>Shared parts of the ElevenLabs tools: key, saving, importing and attaching the clip.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public abstract class AudioGenerationTool : AgentTool
    {
        public override ToolRisk Risk => ToolRisk.Dangerous;
        public override bool AlwaysAsk(JObject input) => true;

        protected static JObject AttachSchema => Str("Optional object (path or #id) to give an AudioSource with this clip.");

        protected static bool TryKey(out string key, out ToolResult error)
        {
            key = AgentSettings.GetApiKey(AgentSettings.ElevenLabsProvider);
            error = string.IsNullOrEmpty(key)
                ? ToolResult.Error("No ElevenLabs key. The user can add one in Preferences › AI Agent (or set ELEVENLABS_API_KEY); get it at elevenlabs.io › Developers › API keys.")
                : null;
            return error == null;
        }

        /// <summary>
        /// Requests PCM (clean loops, exact length) and falls back to MP3 when the plan does not allow that rate. The credits
        /// come from ElevenLabs' cost header or the account's usage before and after; null when neither is available.
        /// </summary>
        protected static async Task<(byte[] data, string extension, string note, int? credits)> Fetch(string path, JObject body, int pcmRate, double? seconds, int pcmChannels, bool preferPcm, CancellationToken token)
        {
            var key = AgentSettings.GetApiKey(AgentSettings.ElevenLabsProvider);
            var host = AgentSettings.ElevenLabsBaseUrl;
            var before = await ElevenLabsClient.UsedCredits(host, key, token);
            byte[] data;
            string extension, note = null;
            int? cost;
            if (preferPcm)
            {
                try
                {
                    var pcm = await ElevenLabsClient.PostAudio(host, key, path, $"pcm_{pcmRate}", body, token);
                    var channels = AudioFiles.GuessChannels(pcm.Bytes.Length, pcmRate, seconds, pcmChannels);
                    (data, extension, cost) = (AudioFiles.Wav(pcm.Bytes, pcmRate, channels), ".wav", pcm.Cost);
                }
                catch (ElevenLabsException e) when (e.Status == 403 || e.Status == 422 && e.Message.Contains("output_format"))
                {
                    var mp3 = await ElevenLabsClient.PostAudio(host, key, path, "mp3_44100_128", body, token);
                    (data, extension, cost) = (mp3.Bytes, ".mp3", mp3.Cost);
                    note = "The plan does not allow raw PCM at this rate, so it is an MP3 (a loop may click at the seam). ";
                }
            }
            else
            {
                var mp3 = await ElevenLabsClient.PostAudio(host, key, path, "mp3_44100_128", body, token);
                (data, extension, cost) = (mp3.Bytes, ".mp3", mp3.Cost);
            }
            if (cost == null && before != null)
            {
                var after = await ElevenLabsClient.UsedCredits(host, key, token);
                if (after != null && after.Value >= before.Value && after.Value - before.Value < 10_000_000) cost = (int)(after.Value - before.Value);
            }
            return (data, extension, note, cost);
        }

        /// <summary>Which service makes this sound (Preferences › Which service for what); error when none is set up.</summary>
        protected static bool OnFal(ServiceRoutes.Job job, out ToolResult error)
        {
            var route = ServiceRoutes.Resolve(job);
            error = route == null ? ToolResult.Error(ServiceRoutes.Missing(job)) : null;
            return route?.Id == ServiceRoutes.Fal;
        }

        protected static string Service(ServiceRoutes.Job job) => ServiceRoutes.Resolve(job)?.Id == ServiceRoutes.Fal ? "fal.ai" : "ElevenLabs";

        /// <summary>
        /// ElevenLabs' models through fal.ai (billed by fal). PCM comes back raw or as WAV: raw samples get a WAV header.
        /// </summary>
        protected static async Task<(byte[] data, string extension)> FalAudio(string endpoint, JObject body, int pcmRate, double? seconds, int pcmChannels, ToolContext context)
        {
            var key = AgentSettings.GetApiKey(AgentSettings.FalProvider);
            var (output, _) = await FalClient.Run(AgentSettings.FalBaseUrl, key, endpoint, body, context.Progress, context.Cancellation);
            var url = output["audio"]?.Value<string>("url") ?? throw new FalException("fal.ai finished but sent no audio.");
            var bytes = await FalClient.Download(url, context.Cancellation);
            bool wav = bytes.Length > 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F';
            bool mp3 = bytes.Length > 3 && (bytes[0] == 'I' && bytes[1] == 'D' && bytes[2] == '3' || bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0);
            if (wav) return (bytes, ".wav");
            if (mp3) return (bytes, ".mp3");
            if ((body.Value<string>("output_format") ?? "").StartsWith("pcm_"))
                return (AudioFiles.Wav(bytes, pcmRate, AudioFiles.GuessChannels(bytes.Length, pcmRate, seconds, pcmChannels)), ".wav");
            return (bytes, Path.GetExtension(url.Split('?')[0]).ToLowerInvariant() is string ext && ext.Length > 1 ? ext : ".mp3");
        }

        protected static ToolResult Save(JObject input, string name, string prompt, string kind, AudioUse use, byte[] data, string extension, string note, bool loop, string about, int? exactCredits, int? estimatedCredits, double? falUsd = null)
        {
            var credits = falUsd.HasValue ? null : exactCredits ?? estimatedCredits;
            var usd = falUsd ?? (credits.HasValue ? credits.Value * AgentSettings.ElevenLabsUsdPer1kCredits / 1000.0 : 0);
            var creditText = falUsd.HasValue ? $"fal.ai: ≈ ${falUsd.Value:0.000} (list price)."
                : credits.HasValue
                ? $"ElevenLabs: {(exactCredits.HasValue ? "" : "≈ ")}{credits:N0} credits (≈ ${usd:0.00} at your plan's rate{(exactCredits.HasValue ? "" : "; an estimate")})."
                : "ElevenLabs credits: not known (give the key the user_read permission to count them).";
            var folder = GeneratedAssets.NewFolder(name);
            var path = $"{folder}/{FileName(name)}{extension}";
            File.WriteAllBytes(path, data);
            File.WriteAllText($"{folder}/info.json", new JObject
            {
                ["name"] = name,
                ["kind"] = kind,
                ["prompt"] = prompt,
                ["credits"] = credits,
                ["credits_exact"] = exactCredits.HasValue,
                ["loop"] = loop,
                ["created"] = DateTime.Now.ToString("s"),
            }.ToString());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            AudioFiles.ConfigureImport(path, use);
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            if (clip == null)
            {
                var failed = ToolResult.Error($"{(falUsd.HasValue ? "fal.ai" : "ElevenLabs")} returned audio but Unity could not import it ({path}); very short sounds sometimes come back silent. Try a longer duration. {creditText}");
                failed.ElevenLabsCredits = credits ?? 0;
                failed.CostUsd = usd;
                return failed;
            }

            var text = new StringBuilder();
            text.AppendLine($"Audio asset: {path}");
            text.AppendLine($"Length {clip.length:0.0} s, {clip.channels} channel(s), {clip.frequency} Hz{(loop ? ", made to loop" : "")}. {about}");
            text.AppendLine(creditText);
            if (note != null) text.AppendLine(note);

            var target = input.Value<string>("attach_to");
            if (!string.IsNullOrEmpty(target))
            {
                var go = ObjectResolver.Find(target, out var error);
                if (go == null) text.AppendLine("Not attached: " + error);
                else
                {
                    var source = Undo.AddComponent<AudioSource>(go);
                    source.clip = clip;
                    source.loop = loop;
                    source.playOnAwake = loop || use == AudioUse.Music;
                    source.spatialBlend = input.Value<bool?>("spatial") == true ? 1f : 0f;
                    if (input["volume"] != null) source.volume = Mathf.Clamp01(input.Value<float>("volume"));
                    SceneDirty.Mark(go);
                    text.AppendLine($"Added an AudioSource with it to {ObjectResolver.Describe(go)} (loop {source.loop}, play on awake {source.playOnAwake}, {(source.spatialBlend > 0 ? "3D" : "2D")}).");
                }
            }
            else text.AppendLine("Not attached to an object. The user can drag it from the chat onto an object, or you can attach it (attach_to, or add_component AudioSource and set_properties m_audioClip).");
            var result = ToolResult.Ok(text.ToString().TrimEnd());
            result.ElevenLabsCredits = credits ?? 0;
            result.CostUsd = usd;
            return result;
        }

        protected static string FileName(string name)
        {
            var clean = new string((name ?? "").Where(c => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_').ToArray()).Trim();
            return clean.Length == 0 ? "Sound" : clean.Length > 48 ? clean.Substring(0, 48).Trim() : clean;
        }

        protected static ToolResult Failed(Exception e) =>
            ToolResult.Error((e is ElevenLabsException || e is FalException ? "" : e.GetType().Name + ": ") + e.Message);
    }

    public sealed class GenerateSoundEffectTool : AudioGenerationTool
    {
        public override string Name => "generate_sound_effect";
        public override string Description =>
            "Makes a sound effect or an ambience loop with ElevenLabs' Sound Effects v3, on ElevenLabs or fal.ai as the user chose in Preferences " +
            "(paid; the user is always asked) and imports it " +
            "under Assets/AIAgent/Generated. Describe the sound in English: source, action, material, space and mood, e.g. 'heavy wooden " +
            "door creaks open slowly in a stone hall'. Use loop for ambience and engines (needs a duration). Check the project for an " +
            "existing sound first.";
        public override JObject InputSchema => Schema(
            ("prompt", Str("The sound, in English."), true),
            ("name", Str("Asset name, e.g. 'Door Creak'."), false),
            ("duration", Num("Seconds, 0.5–30. Leave out for one-shots to let the model choose; loops default to 5."), false),
            ("loop", Bool("Seamless loop (ambience, engines, rain). Default false."), false),
            ("prompt_influence", Num("0–1, how literally to follow the prompt. Default 0.3."), false),
            ("attach_to", AttachSchema, false),
            ("spatial", Bool("3D sound on the attached object (fades with distance). Default false (2D)."), false),
            ("volume", Num("0–1 on the attached AudioSource."), false));

        static double? Seconds(JObject input)
        {
            var seconds = input.Value<double?>("duration");
            if (seconds == null && input.Value<bool?>("loop") == true) seconds = 5;
            return seconds == null ? (double?)null : Math.Max(0.5, Math.Min(30, seconds.Value));
        }

        // 40 credits per second with a set duration (ElevenLabs docs); about 5 s when the model picks the length.
        static int Estimate(JObject input)
        {
            var seconds = Seconds(input);
            return seconds == null ? 200 : (int)Math.Ceiling(seconds.Value * 40);
        }

        static string Credits(JObject input) => ServiceRoutes.Uses(ServiceRoutes.Job.SoundEffect, ServiceRoutes.Fal)
            ? $"≈ ${FalPrice(input):0.000} on fal.ai" : $"≈ {Estimate(input)} credits";

        // fal.ai: $0.002 a second; about 5 s when the model picks the length.
        static double FalPrice(JObject input) => (Seconds(input) ?? 5) * 0.002;

        public override string ApproveLabelFor(JObject input) => $"Generate ({Credits(input)})";
        public override string Summarize(JObject input) =>
            $"“{Short(input.Value<string>("prompt"), 60)}”{(input.Value<bool?>("loop") == true ? " · loop" : "")} · {Credits(input)}";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            bool fal = OnFal(ServiceRoutes.Job.SoundEffect, out var routeError);
            if (routeError != null) return routeError;
            var prompt = input.Value<string>("prompt").Trim();
            bool loop = input.Value<bool?>("loop") ?? false;
            var seconds = Seconds(input);
            if (fal)
            {
                var falBody = new JObject { ["text"] = prompt, ["loop"] = loop, ["output_format"] = loop ? "pcm_44100" : "mp3_44100_128" };
                if (seconds != null) falBody["duration_seconds"] = seconds.Value;
                if (input["prompt_influence"] != null) falBody["prompt_influence"] = Mathf.Clamp01(input.Value<float>("prompt_influence"));
                try
                {
                    context.Report("Generating the sound on fal.ai (ElevenLabs Sound Effects v3)");
                    var (falData, falExtension) = await FalAudio("elevenlabs/sound-effects/v3", falBody, 44100, seconds, 2, context);
                    return Save(input, input.Value<string>("name") ?? Title(prompt), prompt, "sound effect", AudioUse.Effect, falData, falExtension, null, loop, "", null, null, FalPrice(input));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { return Failed(e); }
            }
            if (!TryKey(out _, out var keyError)) return keyError;
            // eleven_text_to_sound_v3: the current model (v2 is deprecated, removed 2027-03-01).
            var body = new JObject { ["text"] = prompt, ["model_id"] = "eleven_text_to_sound_v3", ["loop"] = loop };
            if (seconds != null) body["duration_seconds"] = seconds.Value;
            if (input["prompt_influence"] != null) body["prompt_influence"] = Mathf.Clamp01(input.Value<float>("prompt_influence"));
            try
            {
                context.Report("Generating the sound with ElevenLabs");
                // Loops need sample-exact audio (MP3 adds silence at the start); one-shots are fine as MP3.
                var (data, extension, note, credits) = await Fetch("/v1/sound-generation", body, 44100, seconds, 2, loop, context.Cancellation);
                return Save(input, input.Value<string>("name") ?? Title(prompt), prompt, "sound effect", AudioUse.Effect, data, extension, note, loop, "", credits, Estimate(input));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { return Failed(e); }
        }

        static string Title(string prompt) =>
            string.Join(" ", prompt.Split(new[] { ' ', ',', '.' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).Take(3)
                .Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
    }

    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class Voices
    {
        // ElevenLabs' long-standing premade voices, used when the key may not list voices.
        public static readonly (string name, string id, string about)[] Premade =
        {
            ("Rachel", "21m00Tcm4TlvDq8ikWAM", "female, calm, American"),
            ("Adam", "pNInz6obpgDQGcFmaJgB", "male, deep, American"),
            ("Antoni", "ErXwobaYiN019PkySvjV", "male, well-rounded, American"),
            ("Josh", "TxGEqnHWrfWFTfGW9XjX", "male, young, American"),
            ("Arnold", "VR6AewLTigWG4xSOukaG", "male, crisp, American"),
            ("Domi", "AZnzlk1XvdvUeBnXmlld", "female, strong, American"),
            ("Elli", "MF3mGyEYCl7XYWbV9V6O", "female, young, emotional, American"),
            ("Sam", "yoZ06aMxZJJ28mfd3POQ", "male, raspy, American"),
        };

        static readonly Regex VoiceId = new Regex("^[A-Za-z0-9]{20}$");

        public static async Task<(string id, string name, string error)> Resolve(string voice, CancellationToken token)
        {
            voice = (voice ?? "").Trim();
            if (VoiceId.IsMatch(voice)) return (voice, voice, null);
            try
            {
                var key = AgentSettings.GetApiKey(AgentSettings.ElevenLabsProvider);
                var found = await ElevenLabsClient.GetJson(AgentSettings.ElevenLabsBaseUrl, key, "/v2/voices?page_size=30&search=" + Uri.EscapeDataString(voice), token);
                var list = (found["voices"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
                var match = list.FirstOrDefault(v => string.Equals(v.Value<string>("name"), voice, StringComparison.OrdinalIgnoreCase))
                            ?? list.FirstOrDefault(v => (v.Value<string>("name") ?? "").StartsWith(voice, StringComparison.OrdinalIgnoreCase))
                            ?? list.FirstOrDefault();
                if (match != null) return (match.Value<string>("voice_id"), match.Value<string>("name"), null);
            }
            catch (ElevenLabsException e) when (e.Status == 401) { /* no voices_read: try the premade names */ }
            var premade = Premade.FirstOrDefault(p => string.Equals(p.name, voice, StringComparison.OrdinalIgnoreCase));
            if (premade.id != null) return (premade.id, premade.name, null);
            return (null, null, $"No voice named '{voice}'. Call list_voices, or pass a voice id.");
        }
    }

    public sealed class ListVoicesTool : AgentTool
    {
        public override string Name => "list_voices";
        public override string Description => "Lists the ElevenLabs voices of the user's account (name, id, gender, age, accent, language, use), optionally filtered, for generate_speech.";
        public override JObject InputSchema => Schema(("search", Str("Filter, e.g. 'turkish', 'female', 'old', 'narrator'."), false));
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var key = AgentSettings.GetApiKey(AgentSettings.ElevenLabsProvider);
            if (string.IsNullOrEmpty(key)) return ToolResult.Error("No ElevenLabs key; the user can add one in Preferences › AI Agent.");
            var search = input.Value<string>("search");
            try
            {
                var json = await ElevenLabsClient.GetJson(AgentSettings.ElevenLabsBaseUrl, key,
                    "/v2/voices?page_size=100" + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search)), context.Cancellation);
                var voices = (json["voices"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
                if (voices.Count == 0) return ToolResult.Ok("No voices match. Try another word, or use a premade voice: " + string.Join(", ", Voices.Premade.Select(p => p.name)));
                var sb = new StringBuilder($"{voices.Count} voices:\n");
                foreach (var v in voices.Take(100))
                {
                    var labels = v["labels"] as JObject;
                    var about = labels == null ? "" : string.Join(", ", labels.Properties().Select(p => p.Value.ToString()).Where(s => s.Length > 0));
                    sb.AppendLine($"- {v.Value<string>("name")} — {v.Value<string>("voice_id")} — {v.Value<string>("category")}{(about.Length > 0 ? " — " + about : "")}");
                }
                return ToolResult.Ok(sb.ToString());
            }
            catch (ElevenLabsException e) when (e.Status == 401)
            {
                return ToolResult.Ok("The key cannot list voices (" + e.Message + ") Premade voices that work on every account:\n" +
                                     string.Join("\n", Voices.Premade.Select(p => $"- {p.name} — {p.id} — {p.about}")));
            }
            catch (Exception e) { return ToolResult.Error(e.Message); }
        }
    }

    public sealed class GenerateSpeechTool : AudioGenerationTool
    {
        public override string Name => "generate_speech";
        public override string Description =>
            "Voices game dialogue with ElevenLabs (about 1 credit per character; the user is always asked) and imports it. When the user " +
            "chose fal.ai for voices in Preferences, it runs Eleven v4 there instead: one voice per clip (no dialogue), voice by premade " +
            "name (e.g. Rachel, Aria, Roger, Sarah, George, Charlotte) or id, $0.08 per 1,000 characters. Default model " +
            "'v4' (Eleven v4, the most expressive, 90+ languages) through the Text to Dialogue API: one line with text + voice, or a whole " +
            "exchange between characters as one clip with dialogue (up to 10 voices, ≤ 2000 characters in total). Other models: " +
            "'multilingual' (Eleven Multilingual v2, very stable) and 'fast' (Flash v2.5, half the credits). Pick voices with list_voices " +
            "to fit each character; write the text exactly as spoken, in the line's language, with the emotion in the wording and punctuation. " +
            "Keep one voice per character across the whole project: use the voice cast in the project memory's decisions " +
            "('Voice: <character> = <voice name> (<voice id>), <model>, <language>'); when you choose a voice for a new character, " +
            "add that decision (project_memory add_decision) so every chat uses the same voice.";
        public override JObject InputSchema => Schema(
            ("text", Str("What is said (one speaker). Not needed with dialogue."), false),
            ("voice", Str("Voice name or id for text (list_voices)."), false),
            ("dialogue", Arr(new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["voice"] = new JObject { ["type"] = "string", ["description"] = "Voice name or id." },
                    ["text"] = new JObject { ["type"] = "string" },
                },
                ["required"] = new JArray("voice", "text"),
            }, "Several speakers in order, as one clip (v4 only)."), false),
            ("model", OneOf("Voice model. Default v4.", "v4", "multilingual", "fast"), false),
            ("language", Str("ISO 639-1 code, e.g. 'tr', 'en' (v4 and fast)."), false),
            ("stability", Num("0–1: lower is more emotional, higher more even. Default 0.5."), false),
            ("speed", Num("0.7–1.2 (multilingual and fast). Default 1."), false),
            ("name", Str("Asset name, e.g. 'Guard - Halt'."), false),
            ("attach_to", AttachSchema, false),
            ("spatial", Bool("3D sound on the attached object. Default false."), false),
            ("volume", Num("0–1 on the attached AudioSource."), false));

        static List<(string voice, string text)> Lines(JObject input)
        {
            if (input["dialogue"] is JArray list && list.Count > 0)
                return list.OfType<JObject>().Select(l => (l.Value<string>("voice") ?? "", l.Value<string>("text") ?? "")).Where(l => l.Item2.Trim().Length > 0).ToList();
            return new List<(string, string)> { (input.Value<string>("voice") ?? "", input.Value<string>("text") ?? "") };
        }

        static string Model(JObject input) => input.Value<string>("model") ?? "v4";

        static int Credits(JObject input)
        {
            var length = Lines(input).Sum(l => l.text.Length);
            return Model(input) == "fast" ? (int)Math.Ceiling(length / 2.0) : length;
        }

        static bool OnFalNow => ServiceRoutes.Uses(ServiceRoutes.Job.Speech, ServiceRoutes.Fal);

        static double FalPrice(JObject input) => Lines(input).Sum(l => l.text.Length) * 0.08 / 1000.0;

        public override string ApproveLabelFor(JObject input) => OnFalNow ? $"Generate (≈ ${FalPrice(input):0.000} on fal.ai)" : $"Generate (≈ {Credits(input)} credits)";

        public override string Summarize(JObject input)
        {
            var lines = Lines(input);
            var who = string.Join(", ", lines.Select(l => l.voice).Distinct());
            var cost = OnFalNow ? $"fal.ai ≈ ${FalPrice(input):0.000}" : $"≈ {Credits(input)} credits";
            return $"{who}: “{Short(lines.FirstOrDefault().text, 50)}”{(lines.Count > 1 ? $" (+{lines.Count - 1} lines)" : "")} · {Model(input)} · {cost}";
        }

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            bool fal = OnFal(ServiceRoutes.Job.Speech, out var routeError);
            if (routeError != null) return routeError;
            if (fal) return await RunOnFal(input, context);
            if (!TryKey(out _, out var keyError)) return keyError;
            var lines = Lines(input);
            var model = Model(input);
            if (lines.Count == 0 || lines.Any(l => l.voice.Trim().Length == 0 || l.text.Trim().Length == 0))
                return ToolResult.Error("Give text and voice, or dialogue with a voice and text on every line.");
            if (lines.Count > 1 && model != "v4") return ToolResult.Error("dialogue needs the v4 model.");
            var total = lines.Sum(l => l.text.Length);
            if (model == "v4" && total > 2000) return ToolResult.Error($"Too long for one v4 request ({total} characters; keep it at 2000 or less): split it.");
            if (model != "v4" && total > 5000) return ToolResult.Error("At most 5000 characters per line: split it.");
            try
            {
                context.Report("Finding the voices");
                var resolved = new Dictionary<string, (string id, string name)>(StringComparer.OrdinalIgnoreCase);
                foreach (var voice in lines.Select(l => l.voice.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var (id, voiceName, error) = await Voices.Resolve(voice, context.Cancellation);
                    if (id == null) return ToolResult.Error(error);
                    resolved[voice] = (id, voiceName);
                }
                if (resolved.Count > 10) return ToolResult.Error("At most 10 different voices in one dialogue.");

                var language = input.Value<string>("language")?.Trim().ToLowerInvariant();
                string path, modelId;
                JObject body;
                if (model == "v4")
                {
                    // Eleven v4 is served by the Text to Dialogue API, for a single line as well as a conversation.
                    modelId = "eleven_v4";
                    path = "/v1/text-to-dialogue";
                    body = new JObject
                    {
                        ["model_id"] = modelId,
                        ["inputs"] = new JArray(lines.Select(l => new JObject { ["text"] = l.text.Trim(), ["voice_id"] = resolved[l.voice.Trim()].id })),
                    };
                    if (input["stability"] != null) body["settings"] = new JObject { ["stability"] = Mathf.Clamp01(input.Value<float>("stability")) };
                }
                else
                {
                    modelId = model == "fast" ? "eleven_flash_v2_5" : "eleven_multilingual_v2";
                    path = $"/v1/text-to-speech/{resolved[lines[0].voice.Trim()].id}";
                    body = new JObject { ["text"] = lines[0].text.Trim(), ["model_id"] = modelId };
                    var settings = new JObject();
                    if (input["stability"] != null) settings["stability"] = Mathf.Clamp01(input.Value<float>("stability"));
                    if (input["speed"] != null) settings["speed"] = Mathf.Clamp(input.Value<float>("speed"), 0.7f, 1.2f);
                    if (settings.Count > 0) body["voice_settings"] = settings;
                }
                if (!string.IsNullOrEmpty(language) && modelId != "eleven_multilingual_v2") body["language_code"] = language;

                var voices = string.Join(", ", resolved.Values.Select(v => v.name).Distinct());
                context.Report($"Voicing with {voices} ({modelId})");
                var (data, extension, note, credits) = await Fetch(path, body, 24000, null, 1, false, context.Cancellation);
                var first = lines[0].text.Trim();
                var name = input.Value<string>("name") ?? (lines.Count > 1 ? "Dialogue - " : resolved[lines[0].voice.Trim()].name + " - ") + string.Join(" ", first.Split(' ').Take(4));
                var said = string.Join("\n", lines.Select(l => $"{resolved[l.voice.Trim()].name}: {l.text.Trim()}"));
                return Save(input, name, said, lines.Count > 1 ? "dialogue" : "speech", AudioUse.Speech, data, extension, note, false,
                    $"Voices {voices}, model {modelId}.", credits, Credits(input));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { return Failed(e); }
        }

        /// <summary>Eleven v4 on fal.ai: one voice a clip; the voice by premade name or id.</summary>
        async Task<ToolResult> RunOnFal(JObject input, ToolContext context)
        {
            var lines = Lines(input);
            if (lines.Count != 1 || lines[0].voice.Trim().Length == 0 || lines[0].text.Trim().Length == 0)
                return ToolResult.Error("On fal.ai each clip has one voice: give text and voice (several speakers: one call per line).");
            var text = lines[0].text.Trim();
            if (text.Length > 5000) return ToolResult.Error("At most 5000 characters per clip on fal.ai: split it.");
            var voice = lines[0].voice.Trim();
            var body = new JObject { ["text"] = text, ["voice"] = voice, ["output_format"] = "mp3_44100_128" };
            if (input["stability"] != null) body["stability"] = Mathf.Clamp01(input.Value<float>("stability"));
            var language = input.Value<string>("language")?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(language)) body["language_code"] = language;
            try
            {
                context.Report($"Voicing with {voice} on fal.ai (Eleven v4)");
                var (data, extension) = await FalAudio("elevenlabs/tts/eleven-v4", body, 24000, null, 1, context);
                var name = input.Value<string>("name") ?? voice + " - " + string.Join(" ", text.Split(' ').Take(4));
                return Save(input, name, $"{voice}: {text}", "speech", AudioUse.Speech, data, extension, null, false,
                    $"Voice {voice}, Eleven v4 on fal.ai.", null, null, FalPrice(input));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { return Failed(e); }
        }
    }

    public sealed class GenerateMusicTool : AudioGenerationTool
    {
        public override string Name => "generate_music";
        public override string Description =>
            "Composes music with ElevenLabs (Eleven Music; on ElevenLabs or fal.ai as the user chose in Preferences; paid, the user is always asked) and imports it. Describe genre, " +
            "mood, tempo (BPM), instruments and structure in English; never name artists or songs (they are refused). Instrumental by " +
            "default. The first time in a project, tell the user once that ElevenLabs' self-serve music terms exclude 'Studio Games' (only " +
            "indie games, roughly under $500k revenue, are covered) so they can decide.";
        public override JObject InputSchema => Schema(
            ("prompt", Str("The music, in English, e.g. 'calm village theme, 90 BPM, acoustic guitar and flute, warm, loopable'."), true),
            ("duration", Num("Seconds, 3–300. Default 60."), false),
            ("instrumental", Bool("No vocals. Default true."), false),
            ("name", Str("Asset name, e.g. 'Village Theme'."), false),
            ("loop", Bool("Set the attached AudioSource to loop. Default true for music."), false),
            ("attach_to", AttachSchema, false),
            ("volume", Num("0–1 on the attached AudioSource."), false));

        static double Seconds(JObject input) => Math.Max(3, Math.Min(300, input.Value<double?>("duration") ?? 60));

        // fal.ai: $0.60 for every started minute.
        static double FalPrice(JObject input) => Math.Ceiling(Seconds(input) / 60.0) * 0.6;

        public override string ApproveLabelFor(JObject input) => ServiceRoutes.Uses(ServiceRoutes.Job.Music, ServiceRoutes.Fal)
            ? $"Compose ({Seconds(input):0} s, ≈ ${FalPrice(input):0.00} on fal.ai)" : $"Compose ({Seconds(input):0} s of music)";
        public override string Summarize(JObject input) => $"“{Short(input.Value<string>("prompt"), 60)}” · {Seconds(input):0} s";

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            bool fal = OnFal(ServiceRoutes.Job.Music, out var routeError);
            if (routeError != null) return routeError;
            var prompt = input.Value<string>("prompt").Trim();
            var seconds = Seconds(input);
            if (fal)
            {
                var falBody = new JObject
                {
                    ["prompt"] = prompt,
                    ["music_length_ms"] = (int)(seconds * 1000),
                    ["force_instrumental"] = input.Value<bool?>("instrumental") ?? true,
                    ["output_format"] = "pcm_48000",
                };
                try
                {
                    context.Report($"Composing {seconds:0} s of music on fal.ai (ElevenLabs Music; this takes a while)");
                    var (falData, falExtension) = await FalAudio("fal-ai/elevenlabs/music", falBody, 48000, seconds, 2, context);
                    return Save(input, input.Value<string>("name") ?? "Music", prompt, "music", AudioUse.Music, falData, falExtension, null,
                        input.Value<bool?>("loop") ?? true, $"{seconds:0} s of ElevenLabs Music on fal.ai.", null, null, FalPrice(input));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { return Failed(e); }
            }
            if (!TryKey(out _, out var keyError)) return keyError;
            var body = new JObject
            {
                ["prompt"] = prompt,
                ["music_length_ms"] = (int)(seconds * 1000),
                ["model_id"] = "music_v2_5",
                ["force_instrumental"] = input.Value<bool?>("instrumental") ?? true,
            };
            try
            {
                context.Report($"Composing {seconds:0} s of music with ElevenLabs (this takes a while)");
                var (data, extension, note, credits) = await Fetch("/v1/music", body, 48000, seconds, 2, true, context.Cancellation);
                return Save(input, input.Value<string>("name") ?? "Music", prompt, "music", AudioUse.Music, data, extension, note,
                    input.Value<bool?>("loop") ?? true, $"{seconds:0} s of Eleven Music v2.5.", credits, null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { return Failed(e); }
        }
    }
}
