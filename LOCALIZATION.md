# Localization

The panel's words are ids (`IA.*`) in the game's own localization table. The panel asks the game for text by id through
`cs2/l10n`; the words live in `lang/<locale>.json` next to the mod, with built-in English and Chinese tables as the
fallback.

## What is translated

| Where | What |
|---|---|
| Panel chrome | title, section titles, row and stat labels, action buttons, design-picker label, search placeholder |
| Panel state | status line for every stage, keyboard/mouse hints, priority names and meanings, size wording, "N of M" design count |
| Tooltips | every row tooltip body and every section help text (`IA.Tip.*`, `IA.Help.*`) |
| Design names | the planner catalogue (trumpet, cloverleaf, parclo, turbine, stack, roundabout, …), see `lib/designNames.ts`; a saved design keeps its own name. Inside the planner's English sentences only the design name is replaced; the rest of the sentence stays English |
| Picker and editor | band titles, "Auto: best for this site", "Changed design", "These fit:" / "Try instead:", "Nothing matches…", "Not a named type…", tooltips for design type / change / save / delete / turn / collector roads / levels |
| Mod messages | build-stage status lines, the two traffic-mod warnings, the lane-end and lane-way wording; "not built" log lines stay English |
| Options page | settings name, tab, groups, key-binding label, the three option labels and descriptions |

## What is not translated, on purpose

The rest of the planner's generated sentences (summary, reason, description, ends/room lines, picker advice text,
failure reasons), saved designs' own names such as `My design 1` and the `Delete <name>` tooltip header, log output,
and a few aria-only labels. Translating those would need the planner to emit keys, which is the separate discussion in
issue #45.

## Where things live

| File | Responsibility |
|---|---|
| `Localization.cs` | the `en-US` / `zh-HANS` constants and the active locale |
| `Localization/Registry.cs` | registers every game locale: English base, Chinese for zh-HANS, then that locale's file; also the source for `WordsFor` (used by the Options page) |
| `Localization/Lookup.cs` | `Text(id, args)`: game table, then built-in English, then the id |
| `Localization/Render.cs` | formats plain argument values |
| `Localization/LangFile.cs` | reads `lang/<locale>.json` with the game's JSON reader, finds the folder at runtime, logs and skips a broken file |
| `Localization/Words.cs` | built-in English and Chinese tables (the source for `en-US.json`, `zh-HANS.json` and the panel fallback table) |
| `Settings/InterchangeSettings.cs` | the Options page labels, built from the tables for each locale |
| `lang/*.json` | shipped languages: ids to text, for the panel, tooltips/help (Chinese) and design names (all) |
| `src/InterchangeArchitect.UI/src/lib/t.ts` | the UI side: `useLocalization()`/`translate`, English fallbacks, `useFormat` for `{0}` templates |
| `src/InterchangeArchitect.UI/src/lib/designNames.ts` | the closed design-family catalogue: English label to id |
| `src/InterchangeArchitect.UI/src/lib/coreText.ts` | replaces design names inside the planner's English sentences on display only |
| `tools/regen-lang.ps1` | regenerates `en-US.json`, `zh-HANS.json` and `lib/fallbacks.ts` from `Words.cs` |
| `tools/check-l10n.ps1` | checks every language file: ids, duplicates, placeholders, CJK in English and Words/JSON drift |

## Maintenance recipes

### Change an existing word

| Which language | Where to change it |
|---|---|
| English or Simplified Chinese | `Localization/Words.cs` (the `EnglishWords` / `ChineseWords` table), then `pwsh tools/regen-lang.ps1` |
| Traditional Chinese | `lang/zh-HANT.json`, which is a converted copy of `zh-HANS.json` (see below) |
| The other shipped languages | the value in that language's `lang/<locale>.json`; leave `Words.cs` alone |
| Any language a translator adds | only their own `lang/<locale>.json` |

Changing `Words.cs` regenerates only English, Simplified Chinese and the panel fallback table. Other language files keep
their own values; a key they do not have falls back to English, so they never break.

### Add or change a design name

The planner names its designs from a closed catalogue (`Picker.cs` families and `Label.cs` names). To translate one, or
to handle a new name from the planner:

1. Add the id and its English and Chinese words to `Localization/Words.cs`
   (`{ "IA.Design.SomeName", "Some name" }` / Chinese word).
2. Add the English label to the id in `src/InterchangeArchitect.UI/src/lib/designNames.ts`. The key must match what the
   planner writes exactly (`"Trumpet A"`, `"Parclo A2"`, `"Cloverleaf with collector roads"`, …).
3. Add the same id with that language's word to each `lang/<locale>.json` (all twelve, including `zh-HANT`). A language
   that lacks it shows the English name; that is the fallback, not a break.
4. Run `pwsh tools/regen-lang.ps1`, then `pwsh tools/check-l10n.ps1`.

Names inside the planner's English sentences (the reason line starts with the name, the status summary ends with it) are
replaced on display through `lib/coreText.ts`, which uses the same map. A planner name that is not in the map still shows
in English inside those sentences.

### Add a language

See `src/InterchangeArchitect/lang/README.md`: copy `en-US.json`, translate the values, keep the `{0}` placeholders, run
`pwsh tools/check-l10n.ps1`, and open a pull request with the one file. The locale is the file name (`ja-JP`, `ko-KR`, …).
Nothing needs rebuilding: the loader reads the folder at start-up.

### Keep `zh-HANT` in step

`zh-HANT.json` is a converted copy of `zh-HANS.json`; it is not written by `regen-lang.ps1`. After changing the Chinese
words (in `Words.cs`, then regenerating `zh-HANS.json`), convert the new `zh-HANS.json` to Traditional Chinese and write
`zh-HANT.json` again, so the two stay in step. Do not maintain only one of them by hand; run `check-l10n` afterwards.

### Verify the data

```powershell
pwsh -File tools/regen-lang.ps1     # only after editing Words.cs
pwsh -File tools/check-l10n.ps1     # ids, duplicates, placeholders, CJK, Words/JSON drift, fallback drift
```

The mod copies `lang/**` into the build output; to publish, `tools/publish-mod.ps1` stages the folder (it needs
`-Recurse`). After adding or changing a language file, rebuild/publish so the file ships and reload the game to see it.

## Rules

- Ids are a public contract: add, do not rename.
- Placeholders are `{0}`, `{1}`…; English uses them consecutively, a translation may use fewer.
- `IA.Tip.*` and `IA.Help.*` carry only translations: their English text lives in the panel code (`tips.tsx`,
  `DesignPicker.tsx`) and is passed as the fallback.
- Tooltip bodies are looked up by the English label through `TIP_IDS`; a renamed label needs its map entry updated.
- The design-name map is keyed by the planner's English labels; if planner wording changes, update that map with it.
- Names players know by their English term keep it in parentheses in translations: the Anarchy mod name (无政府（Anarchy）), the design names DDI, SPUI, Parclo, CloverStack and Pretzel.

## Fallback order

The game table for the active locale (English base + this locale's file), then the built-in English table, then the id.
