---
name: prototype-and-slice
description: Load when the user wants to try a mechanic or idea quickly, run a technical or performance spike, or build a vertical slice that proves the full loop before production.
---

# Prototypes, spikes and vertical slices in Unity

| | Question | Cap | Code |
|---|---|---|---|
| Concept prototype | Is this mechanic fun? | 1 day | throwaway |
| Spike | Can we do X with approach Y? Can the device hold N at target fps? | about 4 h | throwaway |
| Vertical slice | Can we build the full loop at real quality, and how fast? | 1–3 weeks, 3–5 min of play | near production |

Each ends on a verdict: PROCEED / PIVOT / KILL (a spike: YES / NO / PARTIAL). Nobody has played
it → NOT ASSESSED. Never infer a verdict from screenshots or your own play_mode run.

## 1. Frame the question before any object exists
- Hypothesis: "If the player <does X>, they will feel <Y>; we'll know it when <observable Z>."
  Good: "players chain 3+ grapple swings within 2 minutes of picking it up". Bad: "is it fun?".
  Too vague → ask the user to narrow it before building.
- Riskiest assumption first, not the easiest part.
- Already proven (a shipped game does it, an earlier prototype)? Log the evidence with
  project_memory log and skip to design.
- Plan in 3–5 bullets: hypothesis, the minimum that answers it, what is cut (menus, saving,
  audio, UI unless it is the mechanic, architecture). One mechanic. Confirm with one ask_user.

## 2. Build a concept prototype or spike
- `Assets/Prototypes/<Name>/` with its own scene (manage_scene) and its own .asmdef that no
  production assembly references: prototype code may use production code, never the reverse.
  Keep its scene out of Build Settings.
- Every script starts with `// PROTOTYPE - NOT FOR PRODUCTION`, `// Question: …`, `// Date: …`.
- Relaxed standards: hardcoded values, copy-paste, singletons and debug logs are fine. Except:
  every feel value (speeds, timings, forces, cooldowns) is a `[SerializeField, Range]` field on
  one tuning component or ScriptableObject, so the user can tune while playing.
- Art: create_object primitives and create_material flat colours (player, threat and goal each
  their own colour). search_my_assets before anything fancier; generate_3d_model is paid, so
  only when the user asks.
- Check it runs yourself: compiles clean, play_mode, read_console has no errors, capture_view of
  the key moment. That proves it runs, not that it is fun.
- Stuck 2 hours on engine problems → reframe the question or change approach. Over the cap → the
  question was too big; split it.

## 3. Debrief (the user plays)
Ask the user to play it several times as a player, tuning knobs live, then ask one at a time in
plain chat:
1. The hypothesis was "…": confirmed, partly, or refuted? What did you see?
2. The best moment, specifically.
3. The worst moment, specifically ("the jump answered half a second late", not "felt slow").
4. Anything you did not expect?
5. PROCEED, PIVOT or KILL, and one sentence why.
Vague answer → "Which exact moment?" Better signal: someone who has never seen it plays while the
user watches silently and asks afterwards "what was confusing?", not "did you like it?". Solo:
wait a couple of days, or play start to end without stopping to fix and note each hesitation.
An AI or system not built yet: a person secretly drives it (Wizard of Oz).

## 4. Record the result
- `Assets/Prototypes/<Name>/README.md`: question, how to run, verdict, findings, values worth
  keeping. Spike: the question, YES / NO / PARTIAL, next step (plan it, investigate, drop it);
  spikes inform, the user decides.
- project_memory log and set_decisions (learned rules and kept values); update open items.
- PROCEED: write production code fresh to the unity-engineering standards, using the prototype
  as reference. Never promote prototype code by "cleaning it up".
- PIVOT: write what to keep and what failed; the next try starts there. Two or three different
  variants usually beat one idea iterated to death. A third PIVOT on one concept forces the
  question: "the right idea, or sunk cost?"
- KILL: add an entry to `Assets/AIAgent/Docs/Graveyard.md`: reason, what worked, what failed,
  what to do differently next time.

## Performance spike
For heavy ideas (large open areas, crowds, many physics bodies, heavy particles or shaders) on a
weak device: build only the worst-case load (geometry, draw calls, agents, particles), no
gameplay, and measure on the weakest target device (Development Build with the Profiler; the user
runs it on the device). The output is a number against the budget, not a feeling. A NO here
changes the scope of everything after it; better to learn it now.

## Vertical slice
When: the prototype said PROCEED and the systems it needs are designed.
- Validation question: "Does a new player, from nothing, feel <core fantasy> within N minutes
  without help, and can we build one such loop in X days at representative quality?"
- Scope: every system one start → challenge → resolution cycle needs, about 3–5 minutes of
  continuous play. Cut scope, never quality: a cheap-looking slice proves nothing.
- Production standards (data-driven values, asmdefs, error handling on critical paths),
  representative art where possible. Get the user's OK on scope before building.
- Velocity log: each working day, project_memory log what got built. It is the most honest
  measure of production speed you will get; plan-next-steps uses it for every later estimate.
- Day-3 rule: if the full cycle is not playable by day 3 of the plan, stop and name the blocker
  (scope too big, or an architecture assumption is wrong).
- Debrief with a fresh player: finished the loop without help? knew what to do within 2
  minutes? felt the fantasy? no blocking bug? Any NO rules out PROCEED; the user picks PIVOT or
  KILL and the report names the NO.
- KILL is sound when 2+ hold: the loop takes over 5 minutes even for an expert; no emotional high
  point in any session; half the testers stuck at the same spot after two attempts; fixing the
  architecture means rebuilding over half; this is the third slice of the concept.
- Write `Assets/AIAgent/Docs/VerticalSlice.md`: verdict and reason, loop tested, feel notes,
  technical findings (performance on the weak device), the day-by-day velocity, lessons.
- Online multiplayer: a local test cannot prove network feel. Test with real peers or simulated
  latency (around 80–150 ms) before trusting it.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
