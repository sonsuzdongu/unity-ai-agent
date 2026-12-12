---
name: ui-hud-ux
description: Load when designing or building menus, the HUD, touch controls, settings, notifications or any screen flow, or when checking UI readability, safe areas and accessibility.
---

# UI, HUD and UX in Unity

## 1. HUD philosophy first
Write one paragraph at the top of `Assets/AIAgent/Docs/UI/HUD.md` before placing anything:
- A stance from the genre and pillars: stealth "the world is the interface"; tactics "full
  awareness is the game".
- The default visibility: always on, contextual, or minimal.
- A rule of necessity: "An element earns its place when the player would make worse decisions
  without it, or would have to stop playing to find the same information." Cite it to refuse new
  elements.

## 2. Information inventory
Table every piece of information the game produces and give it one home: Always / Contextual
(only when it matters) / On demand (menu or button) / Diegetic (in the world: a glowing weapon, a
limp). Contextual is usually right: stamina while it is used, enemy health in combat, the
objective when it changes or the player is near, a tutorial prompt once. Nothing persistent in
the screen centre except a crosshair or an interaction prompt.

## 3. Zones and safe areas
- Name zones with a maximum element count each (top-left vitals, top-centre objective,
  bottom-centre subtitles and hints, a corner for notifications, another for the map).
- Phones: lay out inside Screen.safeArea (notches, rounded corners, home bar) with a safe-area
  panel; in landscape the thumbs cover the lower left and right, so the virtual stick and main
  buttons go there and information stays away from them. Touch targets at least 48 dp (about
  9 mm) with gaps between them.
- PC: test 1280x720 up to 4K and 21:9; Steam Deck at 1280x800 with text readable on a 7-inch
  screen. TV and console: keep inside a 10% action-safe margin.

## 4. Each element
Zone · when visible · data source · update rule (on change, not every frame) · maximum size ·
urgency states (normal, low, critical) · accessible alternative (text value, icon, sound).

## 5. Notifications
Critical warnings (low health, hazard) are never queued. High (level up) may pause the others.
Medium (objective updates) take the objective zone one at a time. Low (pickups, XP) queue during
combat and merge ("+3 Wood"). Each zone has a maximum on screen, first in first out, 1.5–4 s.
One tutorial hint at a time, dismissed by doing the action.

## 6. Screens and flow
- A screen stack: Push, Pop, Replace, ClearTo. Back, Escape, gamepad B and the Android back
  button always pop (on the root screen: open pause or confirm quit).
- For each screen: what opens it, where it returns, the element focused first.
- No accidental glimpses of the game scene between screens: hold a fade or loading screen until
  the next screen covers it.
- Settings persist and apply immediately where possible.

## 7. Building it in Unity
- Follow what the project already uses. New project: UI Toolkit for menus and screen-space HUD;
  UGUI for world-space UI (health bars, name labels), Asset Store UI kits and heavily animated UI.
  One UI system per screen.
- UI reads game state and sends commands or events; it never owns or changes game state (a
  health bar never sets health).
- Every player-facing string goes through localization (the Localization package or the
  project's own table); none hardcoded.
- Input System: mouse, touch and gamepad work on every interactive element; explicit navigation
  where automatic navigation picks wrong; prompts and icons follow the active device and swap
  when it changes.
- Focus: set it when a screen opens, restore it when one closes, keep it inside modals.
- UGUI performance: static and frequently changing elements on separate canvases (one change
  rebuilds the whole canvas); Raycast Target off on non-interactive images and text; no nested
  layout groups; hide groups with a CanvasGroup or by disabling the canvas, not per-element alpha;
  TextMeshPro; sprite atlases; pooled list items.
- UI Toolkit: one UXML per screen; styles in USS classes and variables (theme, text scale);
  cache element queries; ListView virtualization for long lists.
- UI should cost about 1–2 ms of CPU on the target device.

## 8. Accessibility minimum
- At least three text sizes and a readable default; high contrast for text over the world.
- Colour is never the only signal: add an icon, shape or sound; a colourblind-safe palette for
  friend and threat.
- Subtitles with size and background options and speaker names.
- Remappable controls on PC; hold alternatives to long presses; one-handed options on phones when
  the game allows.
- A reduce-motion option (screen shake, flashes, camera bob); nothing flashing faster than 3 Hz.

## 9. Verify
- capture_view of every screen you touched in the Game view at the smallest and largest target
  resolutions and aspect ratios (Device Simulator for phones; ask the user to switch the view if
  you cannot). Check safe-area overlap, clipped text in the longest language, contrast.
- play_mode: navigate every screen with mouse, then keyboard or gamepad only, then touch where it
  applies; read_console clean.
- UI work is not done without a look: note the screenshots in project_memory log, and record HUD
  decisions with set_decisions.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
