---
name: unity-engineering
description: Load when writing or reviewing C# gameplay code, project structure, packages, scenes and prefabs, shaders, asset loading or tests in the Unity project.
---

# Unity engineering practices

## Before writing code
- Know the setup: get_project_info (Unity version, render pipeline, build target, packages);
  execute_csharp only for what it lacks (active input handling, scripting backend); list_packages. Record them once in project_memory decisions.
- APIs move between versions. Unity 6 examples: Rigidbody.velocity → linearVelocity, drag →
  linearDamping; FindObjectOfType → FindFirstObjectByType / FindAnyObjectByType; URP custom passes
  use Render Graph (RecordRenderGraph). Unsure whether an API exists in this version → web_search
  docs.unity3d.com; still unsure → say it is unverified.
- Read the system doc; ask where data lives and how it talks to other systems; propose classes and
  data flow in a few lines before writing many files. Flag any departure from the doc.
- Look for an existing solution first: installed packages, owned assets (search_my_assets), Unity
  registry packages, permissive open source (MIT / BSD / Apache / zlib / CC0) recorded in the
  credits. Ask before add_package unless the user asked for that feature.

## Project structure
- One project root such as `Assets/_Project/` (or the existing one): Scripts/Runtime,
  Scripts/Editor, Scripts/Tests, Prefabs, Scenes, Art, Audio, Data (ScriptableObjects), Settings
  (URP assets, input actions). Third-party packs stay untouched in their own folders; customise
  copies.
- Assembly definitions: Game.Runtime, Game.Editor (Editor platform only), Game.Tests. Prototypes
  get their own asmdef that nothing references.
- A namespace per area; English identifiers; player-facing text through localization.

## Architecture
- Composition over deep MonoBehaviour inheritance: small components, one job each.
- ScriptableObjects hold data (items, abilities, enemy stats, tuning); MonoBehaviours read it.
  Gameplay numbers are never hardcoded, so they can be tuned in the Inspector.
- Interfaces for shared behaviour (IDamageable, IInteractable). C# events, UnityEvents or
  ScriptableObject event channels between systems; UI listens and never owns state.
- Rules and maths in plain C# classes (testable without scenes); MonoBehaviours as thin adapters.
- No static singletons holding game state; if services are needed, one explicit bootstrap.
  DontDestroyOnLoad sparingly.
- State machines with explicit states and transitions (the table lives in the system doc).
- Initialise yourself in Awake, connect to others in OnEnable/Start; no hidden order dependencies.

## C# in Unity
- `[SerializeField] private` fields, not public; `[Header]`, `[Tooltip]`, `[Range]` for
  designers; readonly and const where possible.
- Naming: PascalCase types, methods, properties; _camelCase private fields; camelCase locals.
- Cache GetComponent and Camera.main in Awake; no Find, FindObjectOfType or SendMessage in
  gameplay code.
- Time.deltaTime for anything time-based; physics in FixedUpdate; move rigidbodies with forces
  or MovePosition, not the transform.
- Destroyed objects: use `== null` on UnityEngine.Object, never `is null` or `?.`.
- Unsubscribe in OnDisable/OnDestroy; stop the coroutines you start; cancel async work on destroy.
- No allocations in per-frame code: pools (UnityEngine.Pool), NonAlloc physics queries,
  StringBuilder, no LINQ or boxing in hot paths.
- Input System with .inputactions assets and action callbacks; keyboard/mouse, gamepad and touch
  control schemes.
- Doc comments on public APIs.

## Assets and loading
- Small projects: direct references and scenes are fine. Large or streamed content, DLC or memory
  pressure: Addressables grouped by when things load (per level, shared, always loaded), not by
  type; always async; every load has a matching Release; check the handle status before use.
- Resources only for small, always-needed data: everything in it ships in the build.
- Per-platform import settings: texture compression and max size, Read/Write off unless code
  reads the data.

## Scenes, prefabs, editor work
- Change scenes, prefabs and assets through the editor tools (create_object, modify_object,
  set_properties, add_component, manage_scene). Never hand-edit .unity, .prefab or .asset YAML
  and never touch .meta files.
- Prefabs for anything placed more than once; variants for versions; nested prefabs for parts.
- Save the scene after changes (manage_scene) and confirm with get_scene_hierarchy or
  inspect_object.

## Rendering and shaders
- URP for new projects (HDRP only for high-end PC or console); never mix pipeline-specific
  shaders or volume components.
- Shader Graph first, HLSL only when needed; SRP Batcher compatible (UnityPerMaterial CBUFFER);
  half precision on mobile; shader_feature over multi_compile; few keywords.
- Shuriken for small or mobile effects, VFX Graph for large GPU effects on capable hardware; cap
  particle counts; pool effects.
- One global volume for the base look, local volumes per area; heavy effects per quality tier.

## Verify every change
1. After write_file or edit_file, fix every compile error before anything else.
2. play_mode the affected scene; read_console shows no new errors or warnings.
3. capture_view anything visible: visual and UI work is not done without a look.
4. Logic (formulas, state machines, AI decisions): EditMode tests with the Unity Test Framework;
   deterministic (seeded random, no wall-clock time), isolated, named Method_Condition_Expected.
5. Feel, visuals and whole sessions are not automated: that is playtesting.

## Source control
git_status before and after a task; commit coherent steps with Conventional Commits (feat:,
fix:, refactor:, chore:, docs:, test:) and the task or bug ID in the body. Never commit secrets
(keystore passwords, API keys); keep Library/, Temp/, Logs/ and Builds/ ignored.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
