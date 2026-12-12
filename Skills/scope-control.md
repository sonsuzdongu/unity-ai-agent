---
name: scope-control
description: Load when a new feature is proposed mid-project, when asked "is this too big / what should I cut / how do I finish", when defining the MVP or scope tiers, or before a milestone or release date.
---

# Scope control: measure creep, define the MVP, cut

Finishing a game is choosing what not to build. You measure and propose; the user picks every
cut.

## Baseline
Compare against, in this order: GameBrief.md Features and Out of scope; project_memory open
items for the current milestone; the system doc for a single feature. No baseline → say so and
offer to write the brief first (game-design-doc). A baseline that lists no items is NOT
ASSESSED, never "0% creep": nothing was compared.

## MVP and scope tiers
- The MVP answers one question: is the core loop fun? It holds only the features that test that,
  at most 7. Everything else waits.
- Tiers, written down with a rough time each: MVP (core loop only) → Vertical slice (one complete
  area, 3–5 polished minutes) → Alpha (every feature, rough, placeholder content) → Full vision.
  Also write which tier ships if time runs out.
- Say plainly, once, when size and team do not match. Open worlds, online multiplayer, live
  economies, lots of voiced story and many unique levels each multiply the work.

## Scope check (creep)
1. Original items (baseline) and current items (built or in progress: scenes, scripts, open
   items, the work log, git_status).
2. Additions: item | where it came from | justified? (serves a pillar / discovered requirement /
   nice to have) | effort S/M/L.
3. Removals: what was dropped and what it affects.
4. Net change = (current − original) / original:
   ≤ 10% on track · 10–25% minor creep, cut 2–3 items · 25–50% significant, cut or move the date
   · over 50% out of control, stop and re-plan.
   NOT ASSESSED when the baseline is empty or the current state cannot be read; say which side
   and what would fix it.
5. Risks, one line each: schedule, quality, integration (Low / Medium / High).
Rule: an addition without a matching cut or date change is creep, even a good one. Always give a
number ("+35% items"), never "it feels bigger".

## A new feature request
Before building it, answer in chat: which pillar does it serve (none → suggest Out of scope)?
Does it touch an anti-pillar or an Avoid line? Effort as optimistic / expected / pessimistic
days? What pays for it? Then ask_user (header "New feature"): Add it and cut something
(Recommended) / Add it and move the date / Park it in Out of scope / Spike it first.

## Proposing cuts
Order of proposals, each with its reason:
1. Items already ruled out by Out of scope or Avoid.
2. Built items that still fail their check or playtest (offer: cut it or polish it).
3. Unbuilt items that no Question, Hook, First minute, Challenge, Goal or Keep line needs.
Never propose an item on the Keep list. Cut content before cutting quality: a smaller game done
well beats a bigger one done badly. Show the list, then ask_user multi-select ("Cut which? Pick
none to cut nothing"); more than 4 proposals → number the rest in text and let the user answer
by number.

## Dates (only when selling: premium, free-to-play, publisher, early access)
Ask the target date in plain words and turn "next spring" into a date. Propose a feature freeze
70% of the way from today to the target: after it, no new features, only the polish list and
fixes. Record both in decisions; plan-next-steps checks them every time.

## Polish list
Only from evidence: open bugs, playtest pain points, failed checks, the user's own notes. Each
line ends "· from: <source, date>". Never invent polish items.

## Write and record
- GameBrief.md: a cut item moves from Features to Out of scope as
  `- [-] <item> · cut: <reason> (<date>)`; added items appear in Features as `[ ]`.
- project_memory set_decisions (scope changes, dates, freeze) and set_open_items (remove or
  re-tier): read first, merge, set whole. project_memory log one line.
- Offer git_commit "docs: cut <items>" when the project uses git.
- "Bring back X": move the line back to Features with its old mark and log it.
- Re-run this check after cuts and at every milestone review to confirm the number went down.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
