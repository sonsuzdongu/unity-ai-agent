# TODO

The plugin's open work. Newest decisions first in each section; tick items off here as they land.

## Decided, not done

- [ ] **API keys in the OS keychain** (decided 2026-12-12: later). Today the Anthropic, fal.ai and ElevenLabs keys and
  the MCP servers' environment values sit in plain text in Unity's EditorPrefs (per computer, never in the project).
  Move them to macOS Keychain (`security` add/find-generic-password), Windows Credential Manager (CredWrite/CredRead)
  and libsecret on Linux, read only when a request needs them; keep EditorPrefs as the fallback where no keychain is
  available, and move existing keys over once.

## Built, not yet tried for real

These compile and some were checked with mock servers or read-only runs, but none has had a real run yet.

- [ ] `play_test` and `measure_performance` in Play mode on a real scene (Input System injection, Game view focus
  settings, ProfilerRecorder counters in the editor).
- [ ] `generate_image`: texture (Patina maps → material), skybox (Nano Banana 3, 21:9 because 2:1 is not offered:
  check the seam), icon (transparent PNG → Sprite), image edits with references.
- [ ] `generate_3d_model` with `views` (Tripo multiview) and with `role` budgets (face_limit, texture quality per device).
- [ ] `rig_character` against the real Meshy endpoint (only a mock answered so far), with and without `animations`;
  `add_character_animations` with a controller; loop/in-place settings on Meshy's clips.
- [ ] ElevenLabs credit counting (`/v1/user/subscription` delta or `character-cost` header) and the $ per 1,000 credits
  estimate; speech through Eleven v4 (Text to Dialogue) with several voices.
- [ ] `build_game` for Android (AAB, keystore passwords) and iOS (Xcode project); `release_check` on a project with
  ads/IAP/login SDKs.
- [ ] Localization skill recipes against the Unity Localization package (not installed in the test project).
- [ ] `get_asset_store_package` download and import of a real package (ownership check was verified read-only).
- [ ] The reload-lock fix: after a run that enters Play mode, script edits must still reload.
- [ ] Cloudflare against the real services (only a mock answered): Workers AI chat with tool calling, its model catalog
  (`/ai/models/search` fields), Claude through an authenticated AI Gateway, stored keys / Unified Billing without a key.
- [ ] fal.ai's ElevenLabs Music ($0.60 a started minute) and Eleven v4 speech with a voice id instead of a premade name
  (sound effects, a PCM loop and a named voice worked on 2026-12-12).
- [ ] Tripo Studio from an image and from several views (upload grants), FBX export without glTFast, OAuth refresh after
  the access token runs out, upscale (views, retexture, rig and idle/walk presets worked on 2026-12-12).
- [ ] Per-entry effort with other services (`reasoning_effort` on OpenAI and others; dropped after a refusal).
- [ ] OpenAI-compatible services against the real ones (only a mock server answered so far): OpenAI (gpt models with
  `max_completion_tokens`), OpenRouter (model list with prices), Gemini's OpenAI endpoint, DeepSeek reasoning text,
  a local Ollama; a chat switching from another service back to Claude midway.

## Known gaps

- [ ] Blender: exports with several materials leave the textures for the user to assign; `blender__look` takes object
  names, not collections.
- [ ] Skyboxes from a general image model are not guaranteed seamless: look for a dedicated 360° panorama model.
- [ ] Meshy's animation list is a copy (Editor/Data/meshy_animations.tsv, December 2026): refresh it when Meshy adds presets.
- [ ] Unity on an external drive can miss file changes and the editor compiles only when focused: a "Reload the
  plugin" button or a clearer notice would help.
- [ ] 60+ tool definitions go with every request: consider loading rarely used tools on demand.
- [ ] Only one chat runs at a time in an editor.

## Ideas

- [ ] Git checkpoints: a commit (or stash) before each request, and "undo this request" that also restores files.
- [ ] Spending limits per project, day or group, with a warning at 80%.
- [ ] Night queue: run the groups' tasks one after another while the user is away, with a budget and safe permissions.
- [ ] Store APIs: upload builds and store texts (App Store Connect, Google Play, SteamCMD).
- [ ] Subtitles and lip sync from ElevenLabs timestamps.
- [ ] Task trackers (GitHub, Linear, Jira) for the studio groups' tickets; Discord webhooks for build and test results.
- [ ] More fal.ai models (Hunyuan3D, Trellis, Meshy retexture) behind `generate_3d_model`; animations from the rig's
  basic walk/run clips.
- [ ] Tripo Studio: motions from text (`tripo_text_to_motion`) next to the presets; quadruped and other skeletons
  (`rig_character` rigs bipeds); Meshy's own API (3D and animation) as another service; Tripo Studio's remaining credits.
- [ ] Pass MCP servers' `instructions` (from initialize) to the model.
- [ ] Other services: `reasoning_effort` from the effort setting where a model takes it; Claude through Amazon Bedrock,
  Google Vertex AI and Microsoft Foundry; Gemini's and OpenAI's own APIs where they add something the compatible
  endpoint lacks (caching, built-in search).
- [ ] Context management for very long chats (clearing old tool results and screenshots).
