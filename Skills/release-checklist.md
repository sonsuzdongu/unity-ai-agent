---
name: release-checklist
description: Load when preparing a store submission or launch (App Store, Google Play, Steam), a release-candidate build, or a go/no-go decision.
---

# Release checklist: mobile stores and Steam

Scope it to the project: only the platforms in the project_memory overview, only stages already
reached. Every item ends as `[x]` done (with evidence or the user's confirmation), `[ ]` not
done, `[?]` not assessed (nothing to check it against) or `N/A`. Store rules change often: name
the rule, and tell the user to confirm the current requirement in App Store Connect, Play Console
or Steamworks rather than quoting exact limits from memory.

## 1. Code and build health (you can check these)
- Clean compile; a full play-through of the main path with no console errors (read_console).
- Scan the scripts with execute_csharp and report "scanned N files, M hits": TODO / FIXME / HACK,
  Debug.Log in per-frame code, localhost or test URLs, test ad unit IDs, dev keys, cheat or unlock
  code.
- Debug menus, cheats and test unlocks must not exist in the store build at all: compile them out
  with `#if UNITY_EDITOR || DEVELOPMENT_BUILD` or a dev scripting define, not a runtime switch.
  Hidden features are a common App Store rejection.
- Version and build numbers bumped (version, Android versionCode, iOS build number); the release
  commit tagged.
- Build Settings list exactly the shipping scenes; nothing references Assets/Prototypes.
- Crash and error reporting on; release logging reduced.
- No secrets in the repository (API keys, keystore passwords); the signing keystore is backed up
  outside the project.

## 2. Content and quality
- No placeholder art, audio or text (search names: placeholder, temp_, WIP_, _ph).
- Player-facing text proofread and localised; fits in the longest language; fonts cover every
  language's characters.
- Credits and third-party licences complete (Asset Store packs, fonts, music, open-source code).
- Saves survive every state, an app kill, and an update from the previous version.
- Zero open S1 bugs, zero S2 without a written exception (bug-tracking triage).
- Within the performance budget on the weakest target device, and a 20+ minute session without
  crashes, memory growth or heavy throttling (performance-profiling).
- Interruptions handled: call or notification, background and resume, network loss, low storage,
  orientation changes or locks.

## 3. iOS / App Store
- Bundle ID, signing and capabilities match; IL2CPP ARM64; minimum iOS version chosen.
- Privacy: App Privacy answers match what the code and every SDK collect; privacy manifests for
  your code and each SDK (required-reason APIs); a live privacy policy URL.
- Tracking: no ATT prompt unless the app really tracks; with ads, configure consent and
  non-personalised ads to match what you declare.
- Export compliance (encryption) answered; age rating questionnaire done. Third-party social login
  requires an equivalent privacy-friendly option such as Sign in with Apple.
- In-app purchases created, attached to the build, restore purchases works.
- Screenshots for the required device sizes (iPad too if it runs on iPad), description,
  keywords, support URL.
- Known rejection risks: hidden or test features, near-duplicate apps from the same developer,
  placeholder content, broken links, crash on launch on the review device.
- A TestFlight build played on a real device before submitting.

## 4. Android / Google Play
- AAB with ARM64, target API level at Play's current requirement, Play App Signing set up, upload
  key stored safely.
- Data safety form matches the SDKs; privacy policy URL; ads declaration; content rating
  questionnaire; target audience (children → Families policy).
- Ads in the EEA/UK: a consent flow (for example Google UMP); app-ads.txt on the developer
  website when ad networks are used.
- Listing: icon, feature graphic, screenshots, short and full description, per-language text.
- New personal developer accounts must run a closed test with a minimum number of testers for a
  minimum number of days before production access: check the current rule and start early.
- Keep the base download small; large content in asset packs (Play Asset Delivery).
- Read the pre-launch report; test on one low-end and one recent device.

## 5. Steam (PC / Mac)
- Steamworks app configured; SDK integrated (Steamworks.NET is MIT) only if you use the overlay,
  achievements, stats or cloud saves; the game behaves when Steam is not running.
- Depots and builds uploaded with SteamPipe; installs and runs from a clean account on a clean
  machine.
- Store page: capsules in every required size, screenshots, trailer, description, tags, measured
  system requirements, content survey, regional prices. The Coming Soon page has to be live for a
  while before release (two weeks at the time of writing), and Valve reviews both the page and the
  build: plan days, not hours.
- Controller support declared honestly; Steam Deck: readable at 1280x800, on-screen keyboard for
  text fields, full controller play, suspend and resume.
- PC options: resolution, window mode, vsync, quality, key remapping; settings persist.
- Mac: signed and notarized. Windows: check for antivirus false positives.
- Achievements and cloud saves tested if used.

## 6. Go / no-go
Ask what only the user can confirm, one ask_user per section, options: Yes, all / Not yet / N/A
/ Some differ, I'll list them. Typical items: store accounts and agreements signed, tax and bank
set up in the store console, prices, privacy policy live, ratings done, marketing assets, support
email, who watches reviews and crashes on launch day, hotfix and rollback plan.
Status, first match wins: NOT READY (any blocking item) → NOT ASSESSED (any `[?]` or unconfirmed
item) → CONDITIONAL (shortfalls with a named workaround or an accepted risk) → READY.
Write `Assets/AIAgent/Docs/Release/<version>-checklist.md`; blockers into project_memory open
items; log the status. Submitting happens in the store consoles, by the user: give exact steps.

Adapted from Claude-Code-Game-Studios by Donchitos (MIT).
