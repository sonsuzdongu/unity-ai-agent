---
name: level-design
description: Load when designing, greyboxing, reviewing or testing a level, area, arena, hub or mission space.
---

# Level design: intent, metrics, greybox, test

Order: purpose → metrics → paper layout → greybox → play → lock the layout → art, light, audio.
Never dress a layout nobody has played.

## 1. Purpose
Read GameBrief.md, the pillars and neighbouring level docs. Settle what is still open with one
ask_user form:
- Role: tutorial / combat / exploration / puzzle / hub / boss / mixed.
- Story beat, and the feeling entering, during and leaving.
- What it teaches or tests; what the player must already know.
- Target play time and difficulty (1–10, relative to its neighbours).
- Visual direction before layout: colour temperature, light mood, shape language, 1–3 landmarks.
  Layout works inside this direction, not the other way round.

## 2. Metrics first
Layouts fail when sizes are guessed. inspect_object the player (controller, collider, movement
component, camera rig) and note height, radius, walk and run speed, jump height and distance,
step height, slope limit, camera distance and FOV. Derive and write down:
- Corridor width (third-person cameras need about 3x the character width, or the camera clips),
  door size, cover height, stair steps.
- Jump gaps: comfortable under ~80% of the max jump, risky 90–100%, impossible above ~110%.
  Label which one each gap is meant to be.
- Phones: fewer, wider paths and larger interaction radii.
Build a "metrics gym" scene once (each measure as a labelled block) and reuse it. 1 unit = 1 m;
snap to a 0.5 m or 1 m grid.

## 3. Level doc: `Assets/AIAgent/Docs/Levels/<Level>.md`
- Quick reference: type, play time, difficulty, prerequisite, status (Concept / Layout /
  Greybox / Art pass / Polish / Final).
- Layout sketch (ASCII is fine): S start, E exit, C combat, P puzzle, R reward, ! story beat,
  ? secret, > one-way, B boss.
- Critical path step by step; optional paths (access, reward, discovery hint).
- Encounters: id, position, composition, difficulty, arena notes (cover, retreat, sightlines).
- Pacing chart: intensity over time, with peaks, valleys, a rest after each peak, the climax late.
- Landmarks and sightlines: what the player should see from each key spot.
- Audio per zone, lighting and palette, secrets, technical notes (object count, where to split
  loading, heavy views).

## 4. Layout principles
- The player always knows where to go next: show the goal before the path, then let them find
  the route.
- Lead with light, contrast, colour, motion, geometry lines and sound. A landmark visible from
  several places orients better than any arrow.
- Teach, test, twist: a new mechanic in safety, then tested, then combined with a known one.
- Pacing is a sawtooth: tension, release, a little higher each time.
- Loop back: a shortcut to an earlier area beats a long backtrack.
- Secrets reward curiosity, never block the critical path, and are hinted.
- Encounters give information before commitment (see enemies before they see you); no damage
  without a tell.
- Accessibility: critical signals never by colour alone (add shape, icon or sound); a puzzle
  holds at most 3 states at once.
- Phones: readable at small size, the camera never trapped by walls in tight spaces,
  interactions not crammed together.

## 5. Greybox in Unity
- manage_scene: a new scene `<Level>_Greybox` (or additive). One parent per zone: Zone_A_Start,
  Zone_B_Arena, …
- create_object cubes, planes and cylinders; ProBuilder if installed (list_packages; ask before
  add_package).
- Colour code with create_material: walkable grey, walls dark, climbable or jumpable blue,
  interactive yellow, hazard red, goal green. Name by role: Wall_, Floor_, Cover_, Spawn_,
  Trigger_.
- Spawns, goal and encounter markers as named empty objects; a kill volume under the level.
- capture_view: a top-down overview plus shots at player eye height along the critical path;
  compare with the sketch and the sightline plan.
- If AI Navigation is installed, bake a NavMesh to see reachability and stuck spots for AI.
- play_mode, then hand it to the user to walk; time the critical path.

## 6. Test the layout
Run this list with the user and record results in the level doc:
- Critical path completable from the start, every time, within the target time.
- No softlocks (can't go back and can't go on) and no sequence breaks that skip required beats,
  unless intended.
- No stuck spots, no falling out of the world; the kill volume catches every fall.
- Every spawn and start point stands on walkable ground: not inside geometry, not on a roof.
  Re-audit all of them after any geometry move.
- Landmarks visible from where the doc says; a fresh tester never lost for more than ~10 s.
- Encounter difficulty matches the plan; checkpoints and respawns are fair.
- The heaviest view stays inside the performance budget (performance-profiling).
Defects go to bug-tracking.

## 7. After the layout is locked
Art pass zone by zone (search_my_assets first; generate_3d_model only with approval, it is
paid), then lighting, then audio, then polish. Update the doc status and project_memory log.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
