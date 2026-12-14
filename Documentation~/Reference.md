# Reference

The details behind the [README](../README.md): settings, tools, the chat window, services, safety and how the
plugin works inside.

## Settings

The agent's settings are one window, opened with the chat window's Settings button (it is **Preferences › AI Agent**:
Unity › Settings on macOS, Edit › Preferences on Windows). The first tabs are yours on this computer:

- **Chat models**: the Anthropic API key from <https://console.anthropic.com/settings/keys> (or `ANTHROPIC_API_KEY`),
  an optional Cloudflare AI Gateway, and the model pool with other services.
- **Assets and sound**: which service does each job, and the keys for them: **fal.ai** (assets and sound, pay per
  use), **ElevenLabs** (sound only; the key needs `sound_generation`, `text_to_speech`, `music_generation` and, to
  list voices, `voices_read`) and **Tripo Studio** (3D on your plan's credits, signed in in the browser).
- **MCP servers**: Blender and Tripo Studio as one-click cards, any other server under Advanced.

The next ones belong to the open project and are saved with it (see *Project files*):

- **Project**: the project's settings (git commits, saving scenes, play-testing, reply language, …), free rules and the
  chats folder (`AIAgent/Instructions.md`).
- **Scene quality**: which scene checks run (z-fighting, floating, sunken, overlaps, scale, cameras, colliders),
  whether the agent checks and fixes its own placements (on by default), and what happens to problems in objects you
  made: report and ask before fixing (default), report only, fix the safe ones without asking, or don't check them.
  Findings you call intentional ("Leave it") are kept in `AIAgent/SceneChecks.json` and skipped from then on; Clear
  brings them back.
- **Memory**: the shared project memory (`AIAgent/Memory.md`).
- **Safety**: the sandbox and "ask before risky actions" (this computer), and the tool permissions of this project
  (this computer only, `UserSettings/AIAgentPermissions.json`).

Keys can also come from environment variables: `ANTHROPIC_API_KEY`, `FAL_KEY`, `ELEVENLABS_API_KEY`,
`OPENAI_API_KEY`, `OPENROUTER_API_KEY`, `GEMINI_API_KEY`, `DEEPSEEK_API_KEY`, `MISTRAL_API_KEY`, `XAI_API_KEY`.

## Tools

| Tool | What it does | Asks first* |
|---|---|---|
| `get_project_info`, `get_scene_hierarchy`, `inspect_object` | read the project, scenes and objects | |
| `create_object`, `modify_object`, `add_component`, `remove_component`, `set_properties` | change objects, components, materials, assets | |
| `delete_objects` | delete objects | yes |
| `create_material`, `find_assets`, `read_file` | materials and assets | |
| `write_file` / `edit_file` | write scripts; the result reports compile errors | yes |
| `execute_csharp` | compile and run editor C# (Unity's own Roslyn) | yes |
| `read_console`, `capture_view`, `select_objects` | see what happened | |
| `manage_scene`, `play_mode` | scenes and play-testing | when discarding |
| `ask_user` | a question with buttons in the chat ("Commit" / "Not now" / "Always commit") | |
| `remember_instruction`, `set_project_setting` | save a standing rule or change a project setting in `AIAgent/Instructions.md` | |
| `project_memory`, `create_task_chat` | shared project memory; split big goals into task chats | |
| `create_chat_groups` | one chat group per department area ("Art · Characters"), each with a lead chat and a brief | |
| `load_skill` | load one of the playbooks in *Skills* | |
| `git_status`, `git_commit` | local commits (never push) | |
| `list_packages`, `add_package` | Unity registry packages | always (Install) |
| `search_my_assets`, `import_my_asset` | your downloaded Asset Store packages | always (Import) |
| `open_asset_store_page`, web search | suggest Asset Store packages (assetstore.unity.com, docs.unity3d.com) | |
| `get_asset_store_package` | opens the store page, waits for your "I added it to My Assets" click, then downloads and imports | yes |
| `generate_3d_model` | Tripo H3.5 on Tripo Studio or fal.ai: from text, one image, or front/left/back/right views; textured; a `role` (prop, character, building…) sets the triangle limit and texture quality for the weakest target device; characters are made in a T-pose for rigging; imported, not placed | always (price or credits) |
| `retexture_model` | Tripo Studio paints new textures on an existing model from a text or a picture; mesh and UVs stay | always (credits) |
| `rig_character` | Mixamo-named skeleton for a humanoid model on Tripo Studio or fal.ai (Meshy Rigging), imported as a Humanoid FBX with its avatar; the model should come from a full-body front view, face toward the camera | always (price or credits) |
| `list_animations` / `add_character_animations` | Tripo Studio's motion presets or Meshy's 677 humanoid presets on fal.ai; clips imported as Humanoid, optional Animator Controller | add: always (price) |
| `swap_character_model` | puts a Humanoid model on an existing character: new mesh and skeleton under its Animator, avatar replaced, scaled to the old height; undoable | |
| `generate_image` | fal.ai: tiling PBR material, skybox, icon/sprite with transparency, any picture or edit of reference images; `views` (front/left/back/right from one picture) and `upscale` on Tripo Studio | always (price) |
| `generate_sound_effect` | ElevenLabs sound effects on ElevenLabs or fal.ai: one-shots (MP3) or seamless loops (WAV), 0.5–30 s | always (credits or price) |
| `generate_speech` | ElevenLabs voice lines: one line or a whole multi-voice exchange as one clip | always (credits or price) |
| `generate_music` | Eleven Music, 3 s–5 min, instrumental by default, WAV | always |
| `list_voices` | the account's voices (or the premade ones when the key cannot list voices) | |
| `search_polyhaven` / `get_polyhaven_asset` | Poly Haven (CC0, no key): HDRI → skybox and ambient, texture → PBR material, model → glTF; credits go to `Assets/AIAgent/Docs/CREDITS.md` | |
| `blender_open_model` / `blender_export_to_unity` | through the Blender MCP server: a project model into Blender; Blender objects back as GLB (static) or FBX (rigged) into `Assets/AIAgent/Blender` | yes |
| `<server>__<tool>` | tools of MCP servers added in Preferences; they run outside the sandbox, so they ask unless marked read-only | yes |
| `play_test` | QA bot in Play mode: move, look, press keys, click, wait, capture through the Input System; reports movement, stuck/fell, Console errors and pictures (needs `com.unity.inputsystem`) | |
| `measure_performance` | Play mode sample: frame time, main thread, draw calls, batches, triangles, GC, memory against the weakest-device budget | |
| `project_doctor` | missing scripts, broken references, mobile import settings, build settings, unused assets, scene checks; safe fixes on request | fixes ask |
| `check_scene` | scene checks of the open scenes or some objects: z-fighting, floating, sunken, overlaps, scale, cameras, colliders; fixes with Undo; "leave it" marks findings as intentional. The agent's own placements are checked after every tool | |
| `release_check` / `build_game` | store readiness per platform (ids, versions, icons, Android/iOS requirements, SDK duties, debug code, AI content disclosure, credits); builds into `Builds/<Platform>` with a size report | build: yes |
| `find_ui_texts` | every player-facing text and whether it is localized | |

\* By default. Every tool can be set to **Ask** or **Always allow** per project in the **AI Agent settings ›
Safety** tab, or from the approval card ("Always allow in this project"). These permissions are personal: they live
in `UserSettings/AIAgentPermissions.json`, so a shared project never lets someone else's agent run code without asking.

Before making something new the agent looks for what exists, in this order: the project and its packages, Unity's
registry, your Asset Store library, then the Asset Store. For a store package you only click "Add to My Assets" on the
page and one button in the chat. The download uses the Package Manager's internal Asset Store services; if a Unity
version changes them, the tool falls back to the manual way.

## Chat models and services

**Preferences › AI Agent › Chat models** holds the pool the chat's model menu offers. Each entry is a model with an
effort, shown as "Claude Opus 5.5 - High"; **+** lists the same model once more with another effort. Anthropic comes
with Claude Opus 5.5, Sonnet 5.5, Haiku 5.5 and Fable 5.2; the default for new chats is Claude Opus 5.5 - High. A chat
keeps the model it first ran on; the menu can make a chat's model the default for new chats.

**Add a service…** offers OpenAI, OpenRouter, Google Gemini, DeepSeek, Mistral, xAI, Ollama, LM Studio and Cloudflare
with their addresses filled in, or any other OpenAI-compatible address. For each service: its key, **Get the service's
models** to tick the ones the chat should offer (OpenRouter's list carries prices), or a model id typed by hand; each
model can have a display name, an effort (`reasoning_effort` for other services, dropped when a model refuses it) and
its $ per million input/output tokens for the cost line.

Other services go through the Chat Completions API (streamed): text, images, tool calls and reasoning text. Claude's
extras are not there (prompt caching, web search, adaptive thinking, refusal fallback), and small or local models can
struggle with this many tools, so treat them as experimental. A chat can switch services midway: the history is kept
in one format and converted for each request.

**Cloudflare.** *Workers AI* calls `api.cloudflare.com/client/v4/accounts/<account>/ai/v1` with a Cloudflare API token
(Account › Workers AI › Read): Workers AI models (`@cf/…`) and other providers' models billed through Cloudflare
credits; an optional gateway id is sent as `cf-aig-gateway-id`. *AI Gateway* sends another provider's own API through
`gateway.ai.cloudflare.com/v1/<account>/<gateway>/<provider path>`. Claude can go through a gateway too (Chat models ›
Through a Cloudflare AI Gateway). An authenticated gateway's token is sent as `cf-aig-authorization`; with stored keys
or Unified Billing in the gateway, the provider key can stay empty.

## Which service does each job

**Preferences › AI Agent › Assets and sound** picks the service per job: 3D models (Tripo Studio or fal.ai), images
and textures (pictures from text on fal.ai; object views on Tripo Studio or fal.ai), rigging and animation (Tripo
Studio's rig and motion presets, or Meshy on fal.ai), sound effects, voices and music (ElevenLabs or fal.ai's
ElevenLabs models). Only services with a key or a sign-in can be used; *Automatic* takes the first ready one (Tripo
Studio before fal.ai for 3D, ElevenLabs before fal.ai for sound). The approve button shows which service and what it
costs. Tripo Studio credits are counted per chat and project next to the dollar costs.

## MCP servers

**Preferences › AI Agent › MCP servers** shows ready-made cards: **Blender** (one click; it checks that `uv` is
installed and that Blender is open with the [Blender MCP add-on](https://github.com/ahujasid/blender-mcp) listening)
and **Tripo Studio** (**Sign in with Tripo** opens the browser; no key). Under *Advanced*: every server's raw settings,
and any other server, either a program on this computer (stdio) or a web service (Streamable HTTP, optionally with
OAuth sign-in).

OAuth follows the MCP authorization spec: the server's protected resource metadata names its authorization server,
the plugin registers itself there (Dynamic Client Registration), you sign in in the browser (authorization code with
PKCE, answered on a loopback port), and the tokens are kept in EditorPrefs and refreshed when they run out.

Servers start with the first request (a server waiting for a sign-in is skipped), stop before a domain reload and
start again when needed. Their tools appear to the model as `<server>__<tool>`.

## Chat window

- The header's first row has the chat menu (new chats, chats by group, Archived last), the chat's model, Undo and
  Settings; the second row shows **This chat** and **Project** costs and the **Assets** toggle. Hover a cost for
  the breakdown by provider and group. ElevenLabs credits are counted by ElevenLabs when the key has `user_read`,
  estimated otherwise.
- The answer is shown in the open; thinking, web searches and tool steps fold into one line ("Worked: thinking,
  6 web searches, 4 steps") that expands for the details.
- Questions come as cards with buttons or short forms (up to 4 questions, single or multiple choice, own answer).
- **+** next to the message box adds images (a file, or images selected in the Project); dragging them in works too.
  For a model from several views add front, left, back, right.
- Each request ends with a line: time, cost (model + paid tools), calls and tokens.
- Generated models come as cards with a preview, Place in scene and drag-and-drop; sounds with a waveform, Play/Stop
  and "Add to selected object". The Assets strip under the chat keeps them all.
- "Archive this chat" moves a chat to the Archived group (still counted); from there it can be restored or deleted.
- A new project opens with "What kind of game do you want to make?". Picking a kind starts the `game-kickoff` skill:
  an interview, kits worth getting, the plan in the project memory, then the game's studio: a Production chat and
  department groups named "<Department> · <Area>", each with a lead chat whose brief has its scope, gate, definition
  of done and first tasks. One chat runs at a time.

## Skills

Markdown playbooks with a `name`/`description` header. Built-in ones are in `Skills/` (adapted from
Claude-Code-Game-Studios, MIT); a project can add or override them in `AIAgent/Skills/`. The model sees the list and
loads one with `load_skill` when a request matches.

## Sandbox (on by default)

- Tools write only under `Assets/` and embedded packages (not this plugin, not `Packages/manifest.json`), no `..`,
  no links.
- C# the agent runs is compiled and its IL checked first: no `System.IO` files, network, processes, reflection,
  native calls, `EditorPrefs` (API keys), menu items, builds or package export. File work inside the project goes
  through `AgentFiles` (`Sonsuzdongu.AIAgent.Sandbox`).
- Scripts the agent writes are compiled and checked the same way before they are saved.
- This is a guard against mistakes and prompt injection, not a security boundary for code you install yourself.

## Project files

- `AIAgent/Chats/*.json`: the chats. Commit them and whoever opens the project can continue. Run-time state (waits,
  undo group, "always allow") only counts on the machine that saved it.
- `AIAgent/Memory.md`: shared project memory (overview, decisions, open items, a work log of every chat). Each new
  chat starts with it.
- `AIAgent/Instructions.md`: project settings (git commits, saving scenes, play-testing, reply language, scene
  quality, …) and free rules.
- `AIAgent/SceneChecks.json`: scene check findings marked as intentional.
- `Assets/AIAgent/Generated/<name>-<time>/`: generated models with `preview.png` and `info.json`.
- `Library/AIAgent/` (this computer only): active chat, file backups, deleted chats.

Memory and Instructions are edited as controls in the **AI Agent settings** (Project, Scene quality, Memory) and stay plain Markdown: settings
are `- [x] Label <!-- key -->` / `- Label: value <!-- key: value -->` lines, open items are `- [ ]` lines. Hand edits
are fine: anything that cannot be read as a setting, rule, decision or item is kept as it is, and a broken file never
stops the agent.

## How it works

- `Core/AgentRunner` runs the agent loop: it streams a Messages API response, runs the tool calls on the main thread,
  sends the results back, and repeats until the model stops.
- Writing a script or entering Play mode reloads the scripting domain. Before that the runner saves a *waiting* state
  with the tool results held back; after the reload it adds the outcome (compile errors, Play mode started) and
  carries on. While a request runs, assembly reloads are locked so a stray recompile cannot cut the stream; the lock
  is released for planned compiles.
- `Providers/Anthropic/AnthropicClient` talks to `POST /v1/messages` over plain `HttpClient` with server-sent events,
  on a worker thread (the official C# SDK's dependencies collide with other packages in Unity). Requests use adaptive
  thinking, the effort setting, prompt caching, and the server-side refusal fallback where the model offers it.
- `Providers/OpenAI/OpenAIClient` speaks the Chat Completions API for every other service; `Core/ModelProviders`
  keeps the services and model pools and resolves each chat's choice.
- `Providers/Mcp`: `McpClient` (stdio) and `McpHttpClient` (Streamable HTTP) behind one interface; `McpOAuth` signs in
  to remote servers; `McpHub` starts servers and turns their tools into agent tools. `Providers/Tripo/TripoStudio`
  chains Tripo Studio's MCP tools; `Core/ServiceRoutes` decides which service does each job.
- Unity 6.3 and 6.7 differ in a few APIs (instance ids became EntityIds, some calls were renamed). Those go through
  `Core/UnityCompat.cs`, switched by the `AIAGENT_UNITY_6_7` version define; types with static state carry
  `[NoAutoStaticsCleanup]` on 6.7 so the agent keeps its state when entering Play mode without a domain reload.
- Tools are classes deriving from `Tools/AgentTool`. Any such class in any assembly is picked up automatically, so
  another package can add tools without touching this one.

## Adding a tool

```csharp
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Sonsuzdongu.AIAgent.Tools;

public sealed class CountLightsTool : AgentTool
{
    public override string Name => "count_lights";
    public override string Description => "Counts the lights in the open scenes.";
    public override JObject InputSchema => Schema();
    public override ToolRisk Risk => ToolRisk.ReadOnly;

    public override Task<ToolResult> Run(JObject input, ToolContext context)
    {
        var lights = UnityEngine.Object.FindObjectsByType<UnityEngine.Light>(UnityEngine.FindObjectsSortMode.None);
        return Task.FromResult(ToolResult.Ok($"{lights.Length} lights"));
    }
}
```

`Risk` is `ReadOnly` (never asks), `Modifies` (changes through Undo, never asks) or `Dangerous` (asks first while
"Confirm risky tools" is on).

## Working on the plugin from a local folder

Install it with Package Manager › + › **Install package from disk…** and pick this folder's `package.json`, or use
`"com.sonsuzdongu.unityaiagent": "file:<path to this folder>"` in `Packages/manifest.json`. Keep the folder outside
the game's project: then the agent cannot change its own code and the game's commits never include it.
