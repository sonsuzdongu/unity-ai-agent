using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace Sonsuzdongu.AIAgent
{
    /// <summary>
    /// Which service does which job (Preferences › AI Agent › Which service for what): 3D models on fal.ai or Tripo Studio,
    /// sounds on ElevenLabs or fal.ai's ElevenLabs models, and so on. Only services with a key or a sign-in can be chosen;
    /// "automatic" takes the first one that is ready.
    /// </summary>
#if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
#endif
    public static class ServiceRoutes
    {
        public enum Job { Model3D, Image, Rigging, SoundEffect, Speech, Music }

        public sealed class Option
        {
            public string Id, Label, Needs;
            public Func<bool> Ready;
        }

        public const string Fal = "fal", ElevenLabs = "elevenlabs", TripoStudio = "tripo-studio", Auto = "auto";

        static bool FalReady() => !string.IsNullOrEmpty(AgentSettings.GetApiKey(AgentSettings.FalProvider));
        static bool ElevenLabsReady() => !string.IsNullOrEmpty(AgentSettings.GetApiKey(AgentSettings.ElevenLabsProvider));
        static bool TripoReady() => Providers.Tripo.TripoStudio.Ready;

        public static readonly Dictionary<Job, Option[]> Options = new Dictionary<Job, Option[]>
        {
            // A Tripo Studio sign-in says the user means to spend that plan's credits: it comes first.
            [Job.Model3D] = new[]
            {
                new Option { Id = TripoStudio, Label = "Tripo Studio · your plan's credits (≈ 30–60 a model)", Needs = "a Tripo Studio sign-in", Ready = TripoReady },
                new Option { Id = Fal, Label = "fal.ai · Tripo H3.5 (≈ $0.30–0.75 a model)", Needs = "a fal.ai key", Ready = FalReady },
            },
            // Pictures from text are fal.ai's alone; the choice decides who draws an object's views (Tripo Studio also upscales and retextures).
            [Job.Image] = new[]
            {
                new Option { Id = Fal, Label = "fal.ai · Nano Banana 3 (pictures, skyboxes, icons, object views), Patina (PBR textures)", Needs = "a fal.ai key", Ready = FalReady },
                new Option { Id = TripoStudio, Label = "Tripo Studio · object views from one picture (pictures from text stay on fal.ai)", Needs = "a Tripo Studio sign-in", Ready = TripoReady },
            },
            [Job.Rigging] = new[]
            {
                new Option { Id = TripoStudio, Label = "Tripo Studio · rigging (≈ 20 credits) and motion presets (≈ 10 each)", Needs = "a Tripo Studio sign-in", Ready = TripoReady },
                new Option { Id = Fal, Label = "fal.ai · Meshy rigging ($0.20) and its 677 animations ($0.12 each)", Needs = "a fal.ai key", Ready = FalReady },
            },
            [Job.SoundEffect] = new[]
            {
                new Option { Id = ElevenLabs, Label = "ElevenLabs · Sound Effects v3 (your plan's credits)", Needs = "an ElevenLabs key", Ready = ElevenLabsReady },
                new Option { Id = Fal, Label = "fal.ai · ElevenLabs Sound Effects v3 ($0.002 a second)", Needs = "a fal.ai key", Ready = FalReady },
            },
            [Job.Speech] = new[]
            {
                new Option { Id = ElevenLabs, Label = "ElevenLabs · Eleven v4, dialogues with several voices", Needs = "an ElevenLabs key", Ready = ElevenLabsReady },
                new Option { Id = Fal, Label = "fal.ai · Eleven v4, one voice a clip ($0.08 per 1,000 characters)", Needs = "a fal.ai key", Ready = FalReady },
            },
            [Job.Music] = new[]
            {
                new Option { Id = ElevenLabs, Label = "ElevenLabs · Eleven Music v2.5 (your plan's credits)", Needs = "an ElevenLabs key", Ready = ElevenLabsReady },
                new Option { Id = Fal, Label = "fal.ai · ElevenLabs Music ($0.60 a started minute)", Needs = "a fal.ai key", Ready = FalReady },
            },
        };

        public static string Title(Job job)
        {
            switch (job)
            {
                case Job.Model3D: return "3D models";
                case Job.Image: return "Images and textures";
                case Job.Rigging: return "Rigging and animation";
                case Job.SoundEffect: return "Sound effects";
                case Job.Speech: return "Voices (speech)";
                default: return "Music";
            }
        }

        static string Pref(Job job) => "Sonsuzdongu.AIAgent.Route." + job;

        /// <summary>What the user picked: an option id or "auto".</summary>
        public static string Chosen(Job job) => EditorPrefs.GetString(Pref(job), Auto);

        public static void Choose(Job job, string id) => EditorPrefs.SetString(Pref(job), id ?? Auto);

        /// <summary>The service to use now: the chosen one if it is ready, else the first ready one; null when none is.</summary>
        public static Option Resolve(Job job)
        {
            var options = Options[job];
            var chosen = Chosen(job);
            return options.FirstOrDefault(o => o.Id == chosen && o.Ready())
                   ?? options.FirstOrDefault(o => o.Ready());
        }

        public static bool Uses(Job job, string id) => Resolve(job)?.Id == id;

        /// <summary>For a tool's error when nothing is set up for the job.</summary>
        public static string Missing(Job job) =>
            $"No service is set up for {Title(job).ToLowerInvariant()}: the user can add " +
            string.Join(" or ", Options[job].Select(o => o.Needs).Distinct()) + " in Preferences › AI Agent.";
    }
}
