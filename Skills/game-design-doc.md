---
name: game-design-doc
description: Load when writing or revising the game brief, pillars, core loop or a design doc for one system (combat, economy, progression, AI...), or when a design question needs a pillar check.
---

# Design docs: pillars, one-page brief, system docs

Write the smallest document that lets someone build the right thing: one page for the whole
game, a short system doc only when a system has rules, numbers or edge cases worth fixing in
writing. Docs live in `Assets/AIAgent/Docs/`; anything that binds other chats also goes into
project_memory set_decisions.

## Working style
- Ask what only the user can answer; offer 2–4 options with a recommendation; the user picks.
  Never generate a whole doc silently, never rewrite the user's own words.
- Draft in chat, then write_file after one ask_user ("Write it / Revise a part first").
- Mark what you guessed *(guessed)* and "you pick" answers *(provisional)*.
- Market claims (sales, trends, audience size) need a source the user gave; otherwise write
  "not researched". Never a number from memory.

## Pillars (3–5)
Each: name · one falsifiable sentence · design test ("torn between X and Y, this pillar picks __")
· a line each for design, art, audio and code when it matters there.
- Good pillars are falsifiable ("combat rewards patience over aggression"), constraining (they
  force a "no"), cross-discipline and memorable. Published examples worth imitating in kind:
  "story through repetition" (Hades), "one continuous camera, no cuts" (God of War 2018),
  "tough but fair" (Celeste).
- At least 3 anti-pillars the team might actually want ("NOT an open world"), each naming the
  pillar it would cost.
- Rank the pillars: in a conflict the higher one wins; record the ranking.
- Check together they deliver the top 2–3 target feelings (MDA aesthetics: sensation, fantasy,
  narrative, challenge, fellowship, discovery, expression, submission) and touch autonomy,
  competence and relatedness. A gap is a question for the user, not something you fix alone.

## One-page brief: `Assets/AIAgent/Docs/GameBrief.md`
One screen. If a field needs a second paragraph, it belongs in a system doc. Required fields *.
- **In your words**: the user's description verbatim; later "After play: …" lines are added.
- **Pitch*** (one excited sentence) · **Genre** · **Controls** per platform · **Question** (what
  the first playable must answer) · **Hooks** (what makes it this game, not just its genre).
- **Look and references**: view and camera, shape language, palette with roles (player, threat,
  ground, accent), one signature detail; each reference game with what it gives.
- **First minute**: what the player sees and does in the first 60 s, taught by doing, ending on
  the first moment the hook pays off.
- **Challenge**: when real trouble first comes, what failing costs, what grows later.
- **Core loop***: 2–4 steps (do → get → why again).
- **Goal & fail state***: the win, score or point, and how a run or session ends. Acceptance
  criteria trace back here.
- **Features*** (the MVP, ≤ 7, `[ ]` not built / `[x]` built). More than 7 → scope-control.
- **Out of scope***: specific ("no multiplayer", "one district only"); cut items move here.
- **Avoid**: everything the user rejected, in their words. **Keep**: what they love after
  playing; never changed without asking.
- **Build order***: riskiest or core-fun part first.
- One line each: Kill condition · Who it's for / what they feel · Games you love / don't.

## Core loop at four time scales
- 30 seconds: is the action satisfying on its own (clear feedback within half a second, timing,
  depth)?
- 5–15 minutes: what turns moments into cycles; where "one more" starts.
- Session (30–120 min on PC, often 3–10 min on phones): natural stopping points, the hook back.
- Progression: how the player grows and when the game is done.

## System doc: `Assets/AIAgent/Docs/Systems/<System>.md`
Sections in this order; drop the ones that are empty:
1. Overview: one paragraph a newcomer understands.
2. Player fantasy: what it should feel like and which pillar it serves (none → question it).
3. Rules: unambiguous; states and transitions as a table; interactions with other systems.
4. Formulas: every variable defined with its range and one worked example; try the minimum and
   maximum inputs and fix anything negative, divide-by-zero or runaway.
5. Edge cases: extremes, dominant strategies, exploits, and how the design handles them.
6. Dependencies: what it needs and provides, and the direction of data.
7. Tuning knobs: name, default, safe range, kind (feel = moment to moment, curve = progression
   shape, gate = pacing) and why the default. Knobs live in ScriptableObjects or data files.
8. Acceptance criteria: functional ("the guard gives up 4 s after losing sight") and experiential
   ("3 of 4 testers call the chase tense"). "Feels good" is not testable: add a threshold.
Add UI needs, audio/visual needs and open questions when relevant.

## Design guidance to apply
- Start from what the player should feel, then the behaviour that produces it, then the rules.
- Teach by playing: each mechanic alone first, then combined; no text walls in the first minutes.
- Difficulty as a sawtooth: build tension, release at a milestone, re-engage slightly higher.
  Flat stretches bore, sudden spikes frustrate.
- Failure cost in proportion to frequency: frequent deaths need instant retries.
- Real choices only: an option that always wins is not a choice.
- Economies: list every faucet and sink and balance them over a target session; pity timers for
  random rewards; no pay-to-win in competitive modes, no dark patterns, odds shown.
- Choose progression curves on purpose (linear, quadratic, logarithmic, S-curve) and anchor
  tuning on time-to-kill or time-to-complete targets.

## Reviewing a design doc
Check the required parts exist; each rule can be implemented from the text alone; formulas
survive boundary values; every acceptance criterion is testable; dependencies exist or are
flagged; it serves a pillar and breaks no anti-pillar or Avoid line. Verdict: Approved / Needs
revision / Major revision, with the specific fixes. Ask before editing.

## After writing
project_memory set_decisions for rules other chats must follow (read the section first, merge,
then set it whole); project_memory log with the doc path.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
