---
name: game-kickoff
description: Load when the user starts a brand-new game ("new game", "let's start", "help me plan my game") or when project_memory has no overview yet.
---

# Game kickoff

Goal: turn a blank project into a shared plan in one sitting: one opening question, three
ask_user forms, one confirmation card, then project_memory, a one-page brief, and the game's
studio (departments and their areas as chat groups, opened by phase) whose lead chats carry the
work on. The user
decides; you propose, recommend and write it down. Many users are new to game making: explain
each area in one plain line.

## 0. Look before asking (no questions yet)
- project_memory read. An overview already exists → this is not a kickoff: summarise it and
  offer game-design-doc (refine) or plan-next-steps (what next). Stop. Exception: an overview that
  starts with "(draft)" is a kickoff that stopped half way: continue from the first step it lacks
  and never ask again what it already answers.
- Collect facts quietly: get_project_info (Unity version, render pipeline, build target, scenes,
  packages); list_packages (Input System, Cinemachine, UGUI/TextMeshPro, ProBuilder, AI Navigation,
  Addressables, Localization); find_assets for scenes and scripts; git_status.
- Real content already there (own scripts, several scenes)? Say what you found in two lines and
  ask only what it does not answer.

## 1. Opening question (plain chat, not a form)
If the user has not described the game yet, ask: "Tell me the game in two or three sentences,
and name one to three games it should feel like (or say 'no idea yet')."
- Keep the reply word for word: it becomes "In your words" in the brief and is never rewritten.
- "No idea yet": one ask_user question (header "Pitch") with three one-line pitches: one
  verb-first (the core action), one mashup (genre + unexpected theme), one experience-first
  (the feeling); their own idea goes in Other.
- "Make me <named game>": ask whether they want an original game in that genre or that game with
  their own twist. Never its name, art, characters or UI.

## 2. The interview: three ask_user forms
Rules: ≤ 4 questions per form, 2–4 options each, the recommended option first and labelled
"(Recommended)", chosen from the pitch. Factual questions (team, time) have no recommendation:
list the most likely answer first. Skip what the pitch already answered and pull the next
question forward. Other is the free-text escape. Never ask the same thing twice.

**Form 1 — "The game"**

| Header | Question | Options |
|---|---|---|
| Genre | Which genre is it closest to? | the 3–4 genres nearest the pitch, best match first (e.g. Action-adventure / Puzzle / Strategy-sim / Narrative-horror) |
| Feel | What should players feel most? (multi-select, max 2) | Challenge & mastery / Story & discovery / Relax & flow / Creativity & expression |
| Platforms | Where should it ship? (multi-select) | Android + iOS / PC on Steam / Mac / Web |
| Players | How many players? | Single-player / Local co-op, one screen / Online co-op or PvP (needs servers) / Async: leaderboards, ghosts |

**Form 2 — "Look and device"**

| Header | Question | Options |
|---|---|---|
| Camera | How is it viewed? | Third-person follow / First-person / Top-down or isometric / 2D side or top |
| Art style | Which art direction? | Stylized low-poly / Toon or hand-painted / Realistic 3D / Pixel or flat 2D |
| Art source | Where does the art come from? (multi-select) | Asset Store packs I own / Made by hand (Blender etc.) / AI-generated 3D (generate_3d_model, paid per model) / Primitives for now |
| Device | Weakest device it must run well on? | one set of 3, from the Platforms answer. Any phone platform: Mid-range phone, 3–4 years old / Low-end phone, 2–3 GB RAM / Recent flagship only. PC only: Integrated-GPU laptop or Steam Deck / Mid gaming PC / Recent gaming PC |

**Form 3 — "Size, team, money"**

| Header | Question | Options |
|---|---|---|
| Size | How big is the finished game? | Small: one loop, 1–3 h or endless / Tiny: jam-size, one level / Medium: 5–15 h, several systems / Large: open world, many systems |
| Team | Who builds it? | Solo + this agent / 2–3 people / Small studio, 4–10 |
| Time | When should version 1 ship? | 3–6 months / 1–3 months / 6–12 months / More than a year |
| Money | How does it earn? | Premium (paid once) / Free + ads + optional IAP / Free-to-play with IAP / No money: hobby, jam, portfolio |

After the last form, save the answers at once with project_memory set_overview, the first line
"(draft) Kickoff answers, not confirmed yet", so nothing is lost if the chat stops here: no other
chat asks them again, and a later chat finishes the kickoff from this draft. Step 4 replaces it.

Conflicting answers get one plain warning, never a refusal, and a fix offered on the card:
Large or Medium + Solo + under a year (usually several times more work than the time: suggest
Small, or a cut-down MVP first); Online multiplayer + Solo (netcode, servers, cheating, running
costs: suggest async or local first); Realistic 3D + low-end phone; free-to-play + nobody to run
live updates.

## 2b. Ready-made kit before any plan
Once the game is clear (genre, camera, platforms, art style), show what already exists for it before
planning to build anything. A good kit can save weeks; say so plainly.
- Work out the building blocks the genre needs. Examples: third-person shooter → third-person
  controller and camera, aiming and shooting, weapons, characters with animations (Mixamo-style
  rigs), enemies/AI, environment kit, HUD and crosshair, hit/impact VFX and gun SFX. Mobile casual →
  touch input, UI kit, tween/juice, ads/IAP. Racing → vehicle physics, tracks, cameras.
- Look in order: the project (find_assets) → Unity packages (list_packages with a search: Cinemachine,
  Input System, ProBuilder, AI Navigation, Splines, Animation Rigging…) → the user's own library
  (search_my_assets) → the Asset Store (web_search on assetstore.unity.com).
- Keep only kits that fit: the render pipeline (URP/HDRP/Built-in), this Unity version, the platforms
  (mobile-friendly for phones) and the art style. Prefer free, well-rated and recently updated ones.
- Show 4–8 picks grouped by building block, each as: name — Free / price — what it saves you —
  "works with URP / mobile" — link. Mark the one or two you would get first. Unity packages and
  packs the user already owns come first: they cost nothing.
- Then one ask_user with multi_select: "Which should I get?" (the picks as options, plus "None, build
  it myself"). For a store pick call get_asset_store_package (the user only clicks "Add to My Assets"
  on the page and one button; paid ones are bought by the user there). For a Unity package call
  add_package. One at a time; after each, find_assets to see what it brought.
- Record the chosen kits in the decisions ("Characters: <kit>, controller: <kit>") so the roadmap
  and every later chat build on them instead of rebuilding.

## 3. Draft, then one confirmation card
In chat, show:
- Working title (offer one), Pitch (one sentence), Genre, Platforms + input (touch / gamepad /
  keyboard-mouse, inferred from platforms), Camera, Art + sourcing, Players, Size, Team/time,
  Money, reference games.
- 3 pillars: name, one falsifiable sentence, a design test ("torn between X and Y, choose __").
  A pillar must rule something out; "fun gameplay" is not a pillar.
- 3 anti-pillars: "NOT <tempting thing>, because it would cost <pillar>".
- Core loop in 2–4 steps; the Question the first prototype must answer; the riskiest assumption.
- MVP: at most 7 features, plus an Out of scope list.
- Performance budget from the weakest device (starting points; replace after the first device
  measurement):

| Weakest device | Frame | Draw calls | Visible tris | Memory |
|---|---|---|---|---|
| Low-end phone | 30 fps (33 ms) | ≤ 150 | ≤ 150k | ≤ 700 MB |
| Mid-range phone | 30 fps, 60 optional | ≤ 250 | ≤ 300k | ≤ 1 GB |
| Flagship phone | 60 fps (16.7 ms) | ≤ 400 | ≤ 600k | ≤ 1.5 GB |
| iGPU laptop / Steam Deck | 60 fps (Deck 30–60) | ≤ 1500 | ≤ 1.5M | ≤ 4 GB |

On phones plan to use about 70% of the frame so the device stays cool in long sessions.

Mark every field the user did not say as *(guessed)* and every "you pick" as *(provisional)*.
Then one ask_user with two questions: "Pillars" — Lock them in (Recommended) / Rename or reframe
one / Swap one out; "Save" — Save the plan (Recommended) / Change something first. On changes,
show before and after, then ask again.

## 4. Write it down (after "Save")
- project_memory set_overview: title, pitch, In your words (verbatim), genre, platforms, input,
  camera, art + sourcing, players, size, team/time, money, references.
- project_memory set_decisions: pillars with design tests and priority order, anti-pillars,
  tech choices (Unity version, URP for any new 3D/2D project, Input System, UI system, target fps,
  the budget table), "generate_3d_model only with the user's OK per batch" if art is AI-made,
  folder and naming conventions (unity-engineering skill).
- write_file `Assets/AIAgent/Docs/GameBrief.md`: the one-page brief (fields in game-design-doc).
- project_memory set_open_items: the later milestones only ("[M2] Vertical slice: …", "[M3] …",
  "[M4] …"); the first tasks of each area come from create_chat_groups in step 5.
- A standing rule the user stated ("no ads", "ask before paid models") → remember_instruction.
- project_memory log: "Kickoff: brief, pillars, budgets, roadmap; studio groups: <names>."

## 5. Plan the studio: departments, groups and gates
Think like a small game studio. This planning chat is Production (producer and creative
director): it owns the vision, the pillars, the roadmap and the milestone reviews, and hands out
work. Departments own their craft, each as chat groups led by a lead chat. Requests between
departments go as task chats in the other department's group (like tickets). The project memory's
decisions are the studio bible every group follows.

Studio map (group names are "<Department> · <Area>"; the Chats menu nests them by department):

| Group | Owns | First deliverable | Done means |
|---|---|---|---|
| Design · Game design | core loop, rules, progression, economy, tuning data, balance | the core loop on one page + tuning values in ScriptableObjects | numbers live in data, not code |
| Design · Levels | layouts, pacing, encounters, greybox | greybox of the first level | playable start to end, timed |
| Design · Narrative | story, characters, dialogue text (only with a story) | outline + script of the first scene | every line in a dialogue table with an id |
| Engineering · Gameplay | player, camera, combat, AI, interactions | core prototype: one mechanic, greybox, PROCEED / PIVOT / KILL | compiles clean, no console errors in Play, tuning in the Inspector |
| Engineering · Core tech | project setup, input, scene flow, save, performance, builds, editor tools | project setup (M0) | builds for the target platform; budgets measured |
| Art · Direction | style guide: references, palette, scale and proportions, poly/texture budgets, materials | Assets/AIAgent/Docs/StyleGuide.md + one approved sample asset | the user approved it; every art group follows it |
| Art · Characters | character models, rigs, animations | one finished character on the controller | in budget, Humanoid, all moves play |
| Art · Environment | world kit, props, terrain, set dressing | modular kit for the first level | snaps to the grid, colliders, LODs on big pieces |
| Art · Lighting & VFX | lighting, sky, post-processing, particles, shaders (tech art) | one lit test scene | in the frame budget on the weakest device |
| Audio · Effects | sound effects, ambience, mixer | three key sounds + mixer groups | on mixer groups, no clipping, volume settings work |
| Audio · Music | themes, area / tension / menu music, transitions | 30-second main theme sketch | clean loops, streamed |
| Audio · Voice | voice cast, barks, dialogue clips, subtitles (only when characters speak) | voice cast as decisions + three lines per main character | one voice per character; subtitles match |
| UI · Interface | menus, HUD, input prompts, onboarding, settings, accessibility | HUD + pause skeleton | every target aspect ratio and input device |
| QA · Playtest | test plans, bug list, playtests, device and performance checks | test plan for the current milestone | bugs have repro steps; the milestone checklist passes |
| Release · Launch | store plan and accounts, store page, money (ads/IAP), analytics, localization, credits, builds, submission | Assets/AIAgent/Docs/StorePlan.md (store-plan skill): accounts and lead times, this game's rejection risks | release_check passes; every risk has a fix and an owner |

What the agent can do there: kits and scripts everywhere; generate_3d_model → rig_character →
swap_character_model for characters; generate_sound_effect, generate_music, list_voices and
generate_speech (Eleven v4) for audio; capture_view and play-mode checks for QA.

Phases and gates, the way studios work: find the fun and the look before making content.
- Pre-production, open now: Design · Game design, Engineering · Gameplay, Engineering · Core tech,
  Art · Direction (and Design · Narrative when the story is central). Gate G1: "prototype PROCEED
  and style guide approved".
- Production, starts_after G1: Art · Characters, Art · Environment, Design · Levels, Art ·
  Lighting & VFX, Audio, UI, QA · Playtest. Goal: the vertical slice, 3–5 polished minutes made the
  way the whole game will be made. Gate G2: "vertical slice approved".
- Content, Alpha (feature complete), Beta (content complete, bug fixing; QA leads), then launch.
  Release · Launch opens in pre-production only for the store plan (accounts take weeks, Google's
  closed test takes 14 days, and rejection risks such as debug menus, login or ad consent change
  the design); its builds and submissions start after Alpha.
Create every group the user picks now, with its starts_after gate, so the user sees the whole
studio; a lead whose gate is not met only prepares (references, needs, questions) and says what
it waits for. Production runs the gate reviews here: each lead's state from the memory, the
user's verdict, then the next phase's groups get going.

Scale it to the team and size from Form 3. Solo or 2–3 people with a Tiny or Small game: 5–7
groups by merging (Design · Gameplay = game design + gameplay + levels; Engineering · Core tech;
Art · Look = direction + characters + environment + lighting; Audio · Sound = effects + music;
Audio · Voice only when characters speak; UI · Interface; QA · Test & release). Medium: the full map
minus what the genre does not need. Large or open world: the full map; big areas split later
inside their group (create_task_chat).

Weigh by genre (★ = main department for this game):

| Genre | ★ | Light or skip |
|---|---|---|
| Third-/first-person shooter | Gameplay (feel, aiming), Characters (enemies + AI), Levels, Audio · Effects (guns, hits) | Narrative, Voice beyond barks |
| Horror | Lighting & VFX, Audio · Effects (ambience, the threat), Levels (pacing), Characters | complex controls; Music as sparse cues |
| Narrative / adventure | Narrative, Voice, Characters (animation), Environment, Music | balance |
| Puzzle / mobile casual | Game design (puzzles), UI (touch), Release (ads/IAP), Audio · Effects (feedback) | Lighting, realistic art, Voice |
| Racing | Gameplay (vehicle physics, speed), Environment (tracks), Audio · Effects (engines), Music | Characters, Voice |
| Strategy / sim | Game design (rules, economy), UI, Gameplay (AI) | camera feel, realistic art, Voice |
| Open world | Environment, Core tech (performance), Characters (NPC life), Levels (missions) | nothing: scope is the risk |
| Platformer | Gameplay (jump feel), Levels | Narrative, Voice |

Voice only when characters speak. Never a group the game does not need.

Show the studio in chat: departments in phase order, each group with one plain line on what it
means in THIS game (e.g. "Art · Lighting & VFX — night streets lit by lamps and the flashlight:
most of the fear comes from here"), ★ for the main ones and "after G1" for production groups.
Then one ask_user form, header "Studio", up to four multi_select questions by department (≤ 4
options each, recommended first, only groups this game has): "Design and engineering", "Art",
"Audio and UI", "QA and release" (with "Later" where it fits).
Then create_chat_groups with the picked groups in phase order. For each: department, name, scope
(and what belongs to a neighbour), notes (the decisions it must follow: style, budgets, kits,
platforms, input), depends_on, starts_after (the gate, none for pre-production), done_when (from
the table, made concrete for this game), first_tasks (2–5 checkable, riskiest first; Engineering ·
Core tech gets "Project setup": URP asset and quality tier for the weakest device, Input System,
folders and asmdefs, .gitignore and first commit, Boot/Main scene, the kits from 2b imported and
their demo scene checked; Engineering · Gameplay gets "Core prototype: <the Question>",
prototype-and-slice skill; Audio · Voice gets the voice cast; each names the skill to load).
Groups left for "Later" stay as one open item each ("[Later] Open Audio · Music").

Close with three lines: what was saved, the studio set up (groups per phase), and "Start with
Engineering · Core tech, then Engineering · Gameplay: open their lead chats from the start screen
and send the brief. One chat runs at a time; I'll run the G1 review here when the prototype is in."

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
