---
name: performance-profiling
description: Load when the game is slow, hitches, heats the phone, uses too much memory or build size, before a release, or when setting performance budgets, especially for mobile URP.
---

# Performance profiling (mobile URP first)

Rule zero: measure before optimising, on the weakest target device. Editor numbers are hints;
device numbers decide. A metric with no budget is NOT ASSESSED, never "OK". A scan that found
nothing because there was nothing to scan must say so.

## 1. Budgets
Read them from project_memory decisions. Missing → propose them from the weakest device (table in
game-kickoff) and save with set_decisions after the user agrees. Budget lines: frame time
(target fps), draw calls and SetPass calls, visible triangles, total memory, texture memory,
scene load time, build size. On phones plan to spend about 70% of the frame, so the device can
hold its clocks for 20+ minutes instead of throttling.

## 2. Measure
- First look in the editor: `project_doctor` (import settings, heavy models, shadow lights, unused
  assets) and `measure_performance` in Play mode at the heaviest spot, before and after each change.
  Then confirm on the device.
In the editor (quick, approximate; label results "editor estimate"):
- play_mode in the heaviest scene and view; execute_csharp sampling ProfilerRecorder counters
  over a few seconds ("Main Thread", "GC Allocated In Frame", "Draw Calls Count", "SetPass Calls
  Count", "Triangles Count", "Total Used Memory"); capture_view of the measured view.
- Static scans with execute_csharp, each reported as "scanned N, found M":
  - Renderers, unique materials and shaders, shaders that break the SRP Batcher, realtime lights
    and shadow casters, meshes over ~20k triangles without a LODGroup, MeshColliders on moving
    objects, particle systems with large max particles.
  - Textures: not compressed for Android/iOS, oversized (UI over 2048, props over 1024 on
    phones), mipmaps off on 3D textures or on for UI, Read/Write enabled, odd sizes that fall back
    to uncompressed RGBA32 (check the format the importer actually picked).
  - Meshes with Read/Write enabled; audio: long clips not Streaming, music not compressed, stereo
    SFX that could be mono.
  - Scripts: GetComponent / Find / FindObjectOfType / Camera.main inside Update; new List, LINQ or
    string building in per-frame code; empty Update methods; Instantiate/Destroy in gameplay loops
    without pooling.
On the device (the user runs it; give exact steps): Development Build + Autoconnect Profiler (or
attach over USB/Wi-Fi); Profiler CPU, Rendering and Memory modules; Frame Debugger for draw
calls; Memory Profiler package snapshots for leaks; a 10–20 minute session to see throttling and
memory growth; the lowest quality tier on the weakest device.
First decide CPU-bound or GPU-bound: if lowering render scale raises fps, the GPU (fill rate) is
the limit; if not, look at the main thread and render thread.

## 3. Usual mobile URP wins (verify each against the measurement)
GPU and rendering
- One URP asset per quality tier: render scale 0.75–0.9 on weak phones, HDR off unless effects
  need it, MSAA off or 2x (or FXAA), depth and opaque textures off unless a shader needs them.
- Shadows: one directional light, 1–2 cascades, short shadow distance, soft shadows off on the
  low tier; few or per-vertex additional lights; bake static lighting, light probes for movers.
- Post-processing: keep tonemapping and colour grading; skip SSAO, motion blur, depth of field
  and screen-space reflections on phones; bloom on mid and high tiers only.
- Draw calls: SRP Batcher on with compatible shaders; static batching for static scenery; GPU
  instancing for many identical meshes; LODGroups; occlusion culling for interiors and dense
  streets; fewer unique materials (atlases).
- Overdraw: large transparent quads, stacked particles, full-screen UI images. Check the Scene
  view Overdraw mode.
- Shaders: half precision on mobile, shader_feature over multi_compile, strip unused variants.
  Shuriken particles for small effects; VFX Graph needs compute support and suits stronger
  hardware.
- Textures: ASTC (about 6x6 general, 4x4 for UI and sharp detail, 8x8 for large backgrounds),
  per-platform max sizes, mipmaps on 3D textures.
CPU and scripts
- No per-frame allocations (GC spikes are hitches): cache components in Awake, pool objects
  (UnityEngine.Pool.ObjectPool), NonAlloc physics queries, no LINQ or string building in hot
  paths.
- Idle objects do no Update; prefer events to polling; spread expensive checks over frames.
- Physics: fixed timestep 0.02–0.033 s on phones, a trimmed layer collision matrix, primitive
  colliders on moving things, sleeping rigidbodies.
- Animation: Animator Culling Mode set to cull off-screen characters; fewer bones for crowds.
- UI: static and changing elements on separate canvases, Raycast Target off on non-interactive
  graphics, no layout groups rebuilding every frame.
- Set Application.targetFrameRate explicitly (30 or 60); a stable 30 beats an unstable 60.
Memory, loading, size
- Unload what the scene no longer needs; additive scenes or Addressables for large content, and
  release every handle.
- Load asynchronously behind a loading screen; pre-warm shaders and pools there.
- Build size: compressed textures, nothing unused in Resources, IL2CPP with managed code
  stripping, asset packs (Play Asset Delivery) for large content.

## 4. Report: `Assets/AIAgent/Docs/Performance/<YYYY-MM-DD>-<scope>.md`
- Budgets: metric | budget | measured (editor / device) | OK / WARNING / OVER / NOT ASSESSED.
- Hotspots: where (file:line or object path) | issue | estimated impact | effort S/M/L.
- Recommendations in priority order: title, expected gain, risk, approach. Quick wins (under an
  hour). Items that need device confirmation.
Keep NOT ASSESSED rows in the file; dated files let later runs be compared.

## 5. Decide and apply
For each medium or large item, ask_user: Fix now (Recommended when over budget on the main path)
/ Cut or simplify the feature (scope-control) / Defer to polish (open item) / Spike a different
approach. Apply fixes one at a time and re-measure after each; keep a change only if the number
moved. project_memory log the before and after numbers.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
