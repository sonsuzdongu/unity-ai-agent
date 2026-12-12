---
name: playtest
description: Load when planning a playtest, when the user comes back from playing or watching someone play, or when turning raw play notes into actions.
---

# Playtesting: plan, observe, debrief, route

You can check that a build runs; only people can tell whether it is clear and fun. Never fill a
playtest report from your own play_mode run.

## The QA bot first (before people)
Before a human test, run `play_test` yourself in Play mode: the core path (move, interact, jump the
gaps, reach the goal), with captures at the key moments. It catches what people should never meet:
the character stuck or falling through the floor, input not read, Console errors. Keep the test
paths in `Assets/AIAgent/Docs/Playtests/Paths.md` and run them again after every change that
touches the level or the controls (a regression pass). Then measure_performance at the heaviest
spot. Only a clean bot run goes to people.

## Plan one test with one focus
- Focus: one hypothesis or flow (onboarding, a level, a mechanic's feel, difficulty, a screen).
- Testers: fresh eyes beat the developer. Solo team: wait 2–3 days before replaying, or play it
  start to end without stopping to fix and note every hesitation; whoever built system A tests
  system B.
- Method: silent observation for feel (don't explain, don't help); think-aloud for UI and
  onboarding; a screen + voice recording for remote testers; Wizard of Oz (a person secretly
  drives it) for AI or systems not built yet.
- Before handing over, smoke-check yourself: play_mode, read_console free of errors,
  capture_view of the start and key moments. Tell the user which build and device to use; on
  phones test on the phone, since touch feels nothing like a mouse.
- Write the focus and 3–5 things to watch for in chat, and project_memory log it.

## What testers are asked
- During: nothing. Note the time to the first meaningful action, and where they hesitate, die,
  get lost or smile.
- After, open questions first: What was confusing? What did you try that didn't work? Best
  moment? Most frustrating moment? What do you think the goal was? Would you play again?
- Avoid "did you like it?" and leading questions.

## Debrief with the user
1. One ask_user form:
   - Goal: "Did they understand the goal?" Yes / Partly / No
   - Controls: "Did they understand the controls?" Yes / Partly / No
   - Difficulty: Just right / Too easy / Too hard / Uneven spikes
   - Again: "Would they play again?" Yes / Maybe / No
2. Then in plain chat, one at a time: best moment, worst moment, where they were confused, bugs
   seen, surprises. Any vague answer ("it felt slow") gets "where exactly, doing what?".
Nobody has played yet → verdict NOT ASSESSED; say what is needed and stop.

## Report: `Assets/AIAgent/Docs/Playtests/<YYYY-MM-DD>-<tester>.md`
- Session: date, build or commit, device and input, tester type (first time / returning /
  targeted), duration, focus.
- First 5 minutes: understood the goal? the controls? emotional response.
- What worked · Pain points (High / Medium / Low) · Confusion points · Moments of delight.
- Bugs seen: description, severity, reproducible? Crashes, frame drops, softlocks and plainly
  broken things go here, not under pain points.
- Per feature: understood its purpose? engaging? suggestions.
- Numbers if any: deaths and where, time per area, features never found.
- Overall: play again, difficulty, pacing, preferred session length.
- Top 3 priorities, and any observation that conflicts with design intent (quote the brief or
  system doc line).

## Route every finding
- Design change (unclear, unfun, against intent) → propose the change against the brief or
  system doc and the pillars; edit the doc after approval; add an open item.
- Balance (numbers feel wrong) → name the tuning knob and a new range; tune with the user in
  play mode before writing the value down.
- Bug → bug-tracking, one report each.
- Polish (friction, not blocking) → project_memory open items as polish, ending
  "· from: playtest <date>".
Then project_memory log "Playtest <date>: top 3 …"; add an "After play: …" line to In your words
in GameBrief.md when the user states a new opinion, and a Keep line for what they love.

## Reading the signals
- The same confusion in two or more testers is a design problem, not a tester problem.
- A feature testers never find is not taught, so for them it does not exist.
- More than 3 failures at one spot with no progress is a wall, not a challenge.
- Tutorial text testers skip or misread → teach by doing instead.
- Testers suggest solutions; record them, but fix the problem they point at, not necessarily
  their solution.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
