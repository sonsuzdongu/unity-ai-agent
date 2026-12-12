---
name: bug-tracking
description: Load when the user reports a bug, a playtest finds a defect, you spot one in code, or when fixing, verifying, closing or triaging bugs.
---

# Bugs: report, fix, verify, triage

Bugs live in `Assets/AIAgent/Docs/Bugs.md`: a table on top (ID, title, S, P, status, system)
and one section per bug below it. Every S1 and S2 is also a project_memory open item.

## Severity (impact) and priority (urgency) are separate
- S1 Critical: crash, data loss, progression blocker, a feature that fails completely.
- S2 High: a major feature broken, game still playable.
- S3 Medium: degraded, a workaround exists.
- S4 Low: cosmetic, typo.
- P1 fix now (blocks testing or release, or a regression) · P2 before the next milestone ·
  P3 backlog · P4 won't fix (accepted risk, with the reason).
A typo on the store-screenshot screen can be S4/P1; a rare crash inside a debug menu S1/P3.

## Write the report
Gather what you can before asking: read_console (errors, stack traces), get_scene_hierarchy and
inspect_object on the objects involved, capture_view, the likely scripts (find_assets, read_file).
```
## BUG-0007: <short, specific title>
- Severity · Priority · Status (Open / In progress / Fixed / Verified / Closed / Won't fix)
- Reported: date, by · Category: Gameplay / UI / Audio / Visual / Performance / Crash / Network
- System · Frequency: Always / Often >50% / Sometimes / Rare <10% · Regression: yes / no / unknown
- Environment: Unity version, platform and device, build or commit, scene, relevant game state
- Preconditions · Steps (exact, numbered) · Expected · Actual
- Evidence: console lines, screenshot notes
- Technical context: likely files, related systems, suspected cause (marked as a guess)
```
IDs: highest existing + 1, four digits. Missing repro steps → ask the user; never invent them.
Cause inside Unity or a third-party package: draft a report for the vendor's tracker under the
bug; the user files it.

## Fix
1. Reproduce first: play_mode with the steps, or execute_csharp to set up the state. Cannot
   reproduce → ask for details or a device log; don't guess-fix.
2. Find the root cause, not the symptom, and write it into the bug section.
3. Testable logic: write a failing EditMode test first, then make it pass.
4. Make the smallest change that fixes the cause, then look for the same pattern elsewhere.
5. Compile clean, read_console clean, run the steps again.

## Verify, then close
- Verified needs evidence: the related test passes and the steps no longer reproduce. Visual,
  UI, feel and device-only bugs need the user's confirmation on a named build (ask_user: No longer
  occurs / Still occurs / Not played yet). A changed code path alone is not verification.
- Still occurs → back to Open. Not played yet → stays Fixed, not Verified.
- Close only Verified bugs: add date, fix summary, commit, verified by (test or "manual, build
  X"), regression test. Update the table and open items; git_commit "fix: <title> (BUG-0007)" when
  the project commits per fix.

## Triage (more than 10 open, at a milestone start, before a release)
- Re-check severity and priority of each open bug; P1 now, P2 this milestone, P3 backlog, P4 with
  its reason.
- Trends: count by system, category and week. One system with many bugs needs a design or code
  review, not more patches.
- A bug in a feature marked done means the feature is not done: reopen its item.
- Release rule: zero open S1, and zero S2 without a written exception.
- Write the result into the table and open items; log a one-line summary.

## When asked to look for bugs in code
Check for: destroyed-object access (use `== null` for UnityEngine.Object), events not
unsubscribed in OnDisable or OnDestroy, coroutines never stopped, init-order assumptions (Awake
vs OnEnable vs Start), movement without deltaTime, physics in Update instead of FixedUpdate,
off-by-one, unhandled state transitions, async loads used before completion or never released,
timers and UI broken by `Time.timeScale = 0`, per-frame allocations that cause hitches. Report
each as a bug with a trigger scenario and a proposed fix; ask before changing code you were only
asked to review.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
