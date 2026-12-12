---
name: store-plan
description: Load early (pre-production) to plan how the game reaches each store, and again before each submission: accounts and lead times, store rules that shape the design, the rejection risks of this game and how to avoid them, and the store page. Writes Assets/AIAgent/Docs/StorePlan.md.
---

# Store plan: get through review the first time

Stores reject for reasons decided months earlier (a debug menu in the code, a login without Sign in
with Apple, an ad SDK without consent, a target SDK that is too old). Plan it at the start, keep it in
`Assets/AIAgent/Docs/StorePlan.md`, and re-check before every submission with `release_check`.
Store rules change: the dates below were current in December 2026; tell the user to confirm in App
Store Connect, Play Console or Steamworks, and say when a fact may be stale.

## 1. Facts first (no questions yet)
- project_memory: platforms, money model (premium / ads / IAP), players (online?), audience
  (kids?), story and voice (languages), art source (AI-generated?).
- `release_check` for each target platform: the current state of ids, versions, icons, SDK
  levels, signing, SDKs found, risky code.
- list_packages: ads, IAP, analytics, login, Firebase, LevelPlay/AdMob, Steamworks.NET.

## 2. Accounts and lead times (put dates in the plan)
| Store | Needs | Lead time |
|---|---|---|
| App Store | Apple Developer Program ($99/yr); organisations need a D-U-N-S number | enrolment days to 2 weeks; review usually 1–3 days, longer for a first app |
| Google Play | Play Console ($25 once). **Personal accounts made after 13 Nov 2023: a closed test with at least 12 testers opted in for 14 days in a row before production access** | plan 3+ weeks; organisation accounts are exempt |
| Steam | Steamworks ($100 per app, recoupable); tax and bank forms | 30 days after paying before release; "Coming soon" page at least 2 weeks before launch; store page and build review a few days each |
| itch.io | an account | minutes |

## 3. Technical requirements (check with release_check)
- **iOS:** built with Xcode 26 / iOS 26 SDK or later (required since April 2026 for uploads);
  bundle id; version and build number up each upload; app icon without transparency; usage
  description strings for camera, microphone, location, photos, tracking; privacy manifest
  (PrivacyInfo.xcprivacy) for the app and for every third-party SDK (SDKs added as static
  libraries can lose theirs); export compliance (ITSAppUsesNonExemptEncryption = false when only
  HTTPS is used).
- **Android:** new apps and updates target Android 16 (API 36) since 31 Aug 2026 (rises yearly);
  AAB, not APK; IL2CPP with ARM64; release keystore kept safe (losing it means a new app id);
  base download under 200 MB, Play Asset Delivery for more; permissions only as needed.
- **Steam:** depots and builds uploaded with SteamCMD; controller support declared honestly;
  Steam Deck compatibility review; store assets in the exact sizes Steamworks lists.

## 4. Rejection risks: find this game's, then design them out
Go through every row; write the ones that apply into the plan with the fix and who does it
(which group).

| Risk | Store rule | How to stay clear |
|---|---|---|
| Debug menus, cheats, test unlocks, hidden features in the shipped build | Apple 2.3.1 (hidden or undocumented features), Google deceptive behaviour | Not just switched off: the code must not be in store builds (Editor folders, #if UNITY_EDITOR / DEVELOPMENT_BUILD, a separate test scene left out of the build) |
| Crashes, placeholder art, "coming soon", broken links | Apple 2.1 (completeness), Google broken functionality | QA · Playtest passes on real devices; no lorem ipsum, no dead buttons |
| Too little content, a template or a clone; many near-identical apps from one developer | Apple 4.2 (minimum functionality), 4.3 (spam) | A real game loop and original look; several small games are better as one app |
| Screenshots or video that do not show the game | Apple 2.3.3, Google store listing policy | Capture from the real build (capture_view / play_test pictures) |
| Ads or analytics that track without asking | Apple 5.1.2 + App Tracking Transparency; GDPR/UK consent (Google UMP) | Either ask with ATT and a consent form, or switch tracking off and label the app "no tracking"; non-personalised ads still need EEA consent handling |
| Missing privacy policy, wrong privacy labels or Data safety form | Apple 5.1.1, Google User Data policy | A hosted privacy policy URL; fill the labels from the SDK list (every SDK's data counts) |
| Digital goods sold without the store's payment | Apple 3.1.1, Google Payments policy | Store IAP for anything unlocked in the game; a Restore Purchases button on iOS |
| Third-party login without Sign in with Apple | Apple 4.8 | Offer Sign in with Apple, or no login at all |
| Accounts without in-app deletion | Apple 5.1.1(v), Google account deletion policy | A delete-account button and a web page for it |
| Loot boxes without odds; kids targeted with ads | Apple 3.1.1 odds disclosure; Apple 1.3 Kids, Google Families (certified ad SDKs only) | Show odds; if children are an audience, plan Families/Kids rules or rate 13+ |
| Old target SDK, 32-bit only, APK upload | Google Play requirements | release_check before every upload |
| AI-generated art, voice or music in the game, not disclosed | Steam Content Survey (pre-generated AI content must be described; live-generated also needs guardrails) | List what was generated (generate_3d_model, generate_speech, generate_music, images) and say so in the survey |
| Licences: music, voices, fonts, store assets, AI outputs | All stores (IP complaints), ElevenLabs music terms (self-serve plans cover indie games, not studio games), font licences | Keep Docs/CREDITS.md with every asset's source and licence; check the music plan |
| Copyrighted names, characters, trademarks in the title or art | Apple 5.2, Google IP policy, Steam | Original names; no brand logos |
| Content rating answered wrong | Apple age rating, IARC questionnaire (Google, others) | Answer for the worst content in the game (violence, gambling-like mechanics, user chat) |

## 5. The store page
- Name and subtitle (search words), short and long description in every launch language,
  keywords (iOS), category, age rating, support URL, privacy policy URL, marketing site and
  app-ads.txt on the developer site when ads are shown.
- Screenshots per device size from the real game; a 15–30 s trailer for Steam and optionally
  the stores; Steam capsules (header, small, main, vertical, library) in the sizes Steamworks
  lists.
- Plan the "Coming soon" page (Steam) and pre-registration (Google) early: wishlists and
  pre-registrations need weeks.

## 6. Write it down
`Assets/AIAgent/Docs/StorePlan.md`: per store — account state, lead times with dates, technical
requirements, this game's risk register (risk · rule · fix · owner group · done?), store page
checklist, submission dates. Add the risky items as open items for their groups
("Engineering · Core tech: move the debug menu out of store builds"), and log the plan.
Before a submission run release_check again and the release-checklist skill.

Facts checked December 2026 from the official pages: Google Play target API
(support.google.com/googleplay/android-developer/answer/11926878), Play testing requirement for new
personal accounts (answer/14151465), Apple SDK minimums (developer.apple.com/news/upcoming-requirements),
Steam Content Survey (partner.steamgames.com/doc/gettingstarted/contentsurvey).
