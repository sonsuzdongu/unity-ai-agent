---
name: plan-next-steps
description: Load when the user asks "what next?", wants a plan, milestone or sprint, wants work split into task chats, or when a task chat finished and the plan needs updating.
---

# Planning: the one next step, milestones, task chats

The plan lives in project_memory: overview (what the game is), decisions (rules everyone
follows), open items (the ordered backlog), work log (what happened). create_task_chat carries
one piece of work each. set_overview, set_decisions and set_open_items replace their whole
section: read first, merge, then set the full list.

## 1. Where are we?
project_memory read; git_status; find_assets for scenes and scripts; `Assets/AIAgent/Docs/`
(brief, system docs, playtests, bugs, performance reports). Pick the most advanced stage that
fits:
- Kickoff: no overview → game-kickoff.
- Prove the core: brief exists, no prototype verdict yet.
- Vertical slice: prototype said PROCEED, slice not validated.
- Production: slice said PROCEED; building features and content from the brief.
- Polish: feature freeze reached or every MVP feature `[x]`; bugs, performance, UX.
- Release: release-checklist under way.
Unclear → say so and ask one ask_user question.

## 2. Name the one next step
Answer "what next?" with one recommendation and why, then at most two alternatives. Priority:
1. Compile errors, a broken build, open S1 or P1 bugs.
2. Unfinished work in progress (work log).
3. The riskiest unproven assumption of this stage (core feel, performance on the weakest
   device, the hardest system).
4. The next Must item in open items.
Offer both: do it here now, or create a task chat for it.

## 3. Plan a milestone (when asked for a plan)
- Goal in one sentence the user can see working: "a fresh player finishes level 1 on a mid-range
  phone at 30 fps".
- Prerequisites to show it: the scene exists and is in Build Settings, input works on the target,
  the systems on the path exist or are planned. Anything missing → name it and add a task, or
  reword the goal. Report the gap; don't solve it silently.
- Tasks of 1–3 days; bigger ones get split. Each: title, Must / Should / Nice, estimate,
  dependencies, acceptance criteria (checkable, traced to the brief's Goal & fail state or a
  system doc).
- Capacity: the user's available days at their real pace (work-log velocity, or the vertical
  slice's day-by-day log), minus 20% for bugs and surprises. More Must than capacity → run
  scope-control, not optimism.
- Estimates: optimistic / expected / pessimistic, a confidence, the main risk. Say when there is
  no history to calibrate against.
- Risks: probability, impact, mitigation, one line each.
- Carryover: unfinished tasks from the last milestone appear once, re-estimated.
Show the plan; on approval set_open_items, ordered Must, Should, Nice, each as
`- [ ] [M2] <title> · <est> · after <dependency>`; then project_memory log.

## 4. Turn tasks into task chats
Create chats for the next 1–3 Must tasks only, not the whole backlog:
create_task_chat(title, brief, group = milestone, e.g. "M2 Vertical slice"). Don't open two
chats that would edit the same files at the same time.
Brief template (self-contained: the new chat knows nothing else):
- Goal: one sentence.
- Context: pitch, the pillars that matter here, relevant decisions and budgets, the current state
  of related systems (files, scenes, prefabs by path).
- Scope: in and out.
- Done when: checkable criteria plus evidence (compiles clean, console clean in play mode,
  capture_view of the result, tests pass, the user played it).
- Constraints: conventions, performance budget, allowed packages, paid tools (generate_3d_model)
  only with the user's OK.
- Read first: AIAgent/Memory.md and the named docs. Load skills: <names>.
- On finish: project_memory log (what changed, which files), mark the open item done (project_memory complete_open_item), add follow-ups
  as new open items, git_commit if the project commits per task.

## 5. When a task or milestone ends
- After a task chat: read the work log, mark the item done (complete_open_item), add follow-ups, re-check the order.
- Milestone review: done vs planned, estimate vs actual (velocity), bugs found, what blocked.
  Three log lines: keep / change / try. Then plan the next milestone, or run scope-control when
  behind.
- Selling games: check the freeze and target dates in decisions every time; warn as soon as the
  Must list no longer fits before the freeze.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
