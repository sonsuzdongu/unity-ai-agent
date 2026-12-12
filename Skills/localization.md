---
name: localization
description: Load when the game gets more languages: Unity Localization setup, string tables from the game's texts, translations, fonts for every script, localized voice lines and the store page in each language.
---

# Localization: every language the game ships in

Plan it early: texts typed straight into components and code are the expensive part to fix later.
The source language and the target languages come from project_memory (overview: platforms and
languages; decisions). Every player-facing string goes through a table, never into code.

## 1. Inventory
- `find_ui_texts`: every text component (open scenes and prefabs), UXML labels and strings set from
  code, with what is already localized. Open the other scenes in the build too, one by one.
- Decide keys: `area.object.purpose` in English, lowercase with dots (`menu.play`, `hud.ammo`,
  `dialog.guard.halt`). One key per meaning, not per place: the same "Play" button text is one key.

## 2. Install and set up (ask first)
- `add_package` com.unity.localization (it brings Addressables). Then with execute_csharp (UnityEditor.Localization):
```csharp
using UnityEditor.Localization; using UnityEngine.Localization; using UnityEngine.Localization.Settings;
// Settings asset (once)
if (LocalizationEditorSettings.ActiveLocalizationSettings == null) {
    var settings = ScriptableObject.CreateInstance<LocalizationSettings>();
    AssetDatabase.CreateAsset(settings, "Assets/Localization/LocalizationSettings.asset");
    LocalizationEditorSettings.ActiveLocalizationSettings = settings;
}
// Locales
foreach (var code in new[] { "en", "tr", "es" }) {
    var locale = Locale.CreateLocale(new LocaleIdentifier(code));
    AssetDatabase.CreateAsset(locale, $"Assets/Localization/Locales/{locale.name}.asset");
    LocalizationEditorSettings.AddLocale(locale, false);
}
// One table collection per area (UI, Dialogue, Items…)
var ui = LocalizationEditorSettings.CreateStringTableCollection("UI", "Assets/Localization/Tables");
```
  Create the folders first (AgentFiles.CreateDirectory). Run it once; read the console and fix.

## 3. Fill the tables
```csharp
var collection = LocalizationEditorSettings.GetStringTableCollection("UI");
void Set(string key, string code, string value) {
    var table = collection.GetTable(new LocaleIdentifier(code)) as UnityEngine.Localization.Tables.StringTable;
    var entry = table.GetEntry(key) ?? table.AddEntry(key, value);
    entry.Value = value;
    EditorUtility.SetDirty(table); EditorUtility.SetDirty(table.SharedData);
}
```
- Translate yourself, in batches of up to ~60 keys per snippet, from the source language. Keep
  placeholders (`{0}`, `{player}`), rich text tags and line breaks exactly. Match length roughly:
  German and Russian run 30% longer, so keep UI strings short. Use the game's tone (pillars).
- Words with a fixed meaning (item names, places, the game's title) go in a glossary first
  (project_memory add_decision "Glossary: …") and every batch follows it.
- Plurals and numbers: Smart Strings (`{count:plural:1 coin|{} coins}`), entry.IsSmart = true.

## 4. Hook the components
```csharp
using UnityEngine.Localization.Components;
var tmp = go.GetComponent<TMPro.TMP_Text>();
var ev = Undo.AddComponent<LocalizeStringEvent>(go);
ev.StringReference.SetReference("UI", "menu.play");
UnityEditor.Events.UnityEventTools.AddPersistentListener(ev.OnUpdateString, tmp.SetText);
```
- Code: replace literals with `LocalizationSettings.StringDatabase.GetLocalizedString("UI", "hud.ammo", ammo)`
  or a LocalizedString field; never concatenate translated pieces.
- A language picker in Settings (UI · Interface) that sets `LocalizationSettings.SelectedLocale`,
  remembered in PlayerPrefs; first launch follows the device language.

## 5. Fonts and layout
- TextMeshPro: every target script needs glyphs: Latin Extended for tr/es/de/pl…, Cyrillic, Greek,
  and separate dynamic fonts with fallbacks for Chinese, Japanese, Korean, Arabic (right-to-left
  needs extra handling). Make the fallback chain on the main TMP font asset.
- Check overflow: for each locale switch the language in Play mode and capture_view / play_test
  the menus and HUD; fix with auto-size ranges or shorter strings, not by shrinking fonts globally.

## 6. Voice, audio and store
- Voice lines: one ElevenLabs voice per character across languages (the voice cast decision);
  generate_speech with model v4 and `language` per locale; name clips `<key>_<locale>` and use a
  Localized Asset Table (AudioClip) so the right clip plays. Subtitles come from the string table.
- Store pages (store-plan): name, description, keywords and screenshots per language; languages
  listed in the store must really be complete in the game.

## 7. Done when
- find_ui_texts shows 0 unlocalized texts and 0 literals from code (or each left one is explained:
  debug text, numbers).
- Every locale has a value for every key (no empty entries), the glossary is followed, and each
  locale was checked on screen.
- Log it in project_memory: languages, tables, glossary, fonts.
