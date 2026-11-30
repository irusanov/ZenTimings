# Localization

ZenTimings shows its user interface in the language chosen in Options (Language), or in the Windows display language
when none is chosen. English is built in. Other languages are added as text files; no code changes are needed.

## How it works

- **Texts:** `WPF/Localization/Strings.resx` holds the neutral English texts. It is the source of truth: every key is
  defined there, and it is the fallback for every language.
- **Languages:** each language is a `WPF/Localization/Strings.<culture>.resx` file (for example `Strings.de.resx` or
  `Strings.zh-CN.resx`). It is embedded in `ZenTimings.exe` with the manifest name
  `ZenTimings.Localization.Strings.<culture>.resources`, so portable releases carry every language.
- **Discovery:** `LanguageCatalog` finds the languages at startup from these manifest resource names. There is no list
  of languages in code. A file whose name is not a valid culture is ignored, and so is a separate English file.
- **Lookup:** `UiText` looks up each key separately, in this order:
  1. the chosen culture (`de-AT`);
  2. its parent cultures (`de`);
  3. the neutral English text.

  A key missing everywhere is returned as is, and a `Debug.WriteLine` notes it.
- **Language name:** `LanguageName` is the name of the language in that language ("English", "Deutsch"). The Options
  language list shows it, after a first "System default" entry. A changed language applies after a restart.
- **Setting:** the setting is `AppSettings.Language`. `""` means the system language; any other value is a culture name.
  A name without texts falls back to the system language, then to English. Values from the old numeric option
  (`System`, `English`, `SimplifiedChinese`, `0`-`2`) are mapped to culture names when the settings file is read.

### API

- **In code:** `UiText.Get(key)`, `UiText.Format(key, args...)`, `UiText.TryGet(key)` (null when missing) and
  `UiText.Plural(key, count, args...)`.
- **In XAML:** `xmlns:loc="clr-namespace:ZenTimings.Localization"` and `Text="{loc:Text Key}"`. The text is read once,
  when the element is created.
- **Placeholders that don't fit:** if a translated text's `{n}` placeholders don't fit the arguments, `Format` and
  `Plural` fall back to the English text instead of failing.

## Translation status

English (`Strings.resx`) is the source. Every other file was machine translated and has not been reviewed by a native
speaker yet; the comment at the top of each file says the same. The plural forms are the ones each plural key has in
that file (see Plural rules below). The tests check that this table lists exactly the files in `WPF/Localization`.

| Culture | File | Language | Status | Plural forms |
|---|---|---|---|---|
| bg | `Strings.bg.resx` | Български | Machine translation, owner review pending | one, other |
| cs | `Strings.cs.resx` | Čeština | Machine translation, unreviewed | one, few, other |
| da | `Strings.da.resx` | Dansk | Machine translation, unreviewed | one, other |
| de | `Strings.de.resx` | Deutsch | Machine translation, unreviewed | one, other |
| el | `Strings.el.resx` | Ελληνικά | Machine translation, unreviewed | one, other |
| es | `Strings.es.resx` | Español | Machine translation, unreviewed | one, other |
| fi | `Strings.fi.resx` | Suomi | Machine translation, unreviewed | one, other |
| fr | `Strings.fr.resx` | Français | Machine translation, unreviewed | one, other |
| hu | `Strings.hu.resx` | Magyar | Machine translation, unreviewed | one, other |
| it | `Strings.it.resx` | Italiano | Machine translation, unreviewed | one, other |
| ja | `Strings.ja.resx` | 日本語 | Machine translation, unreviewed | other |
| ko | `Strings.ko.resx` | 한국어 | Machine translation, unreviewed | other |
| lv | `Strings.lv.resx` | Latviešu | Machine translation, unreviewed | zero, one, other |
| nb | `Strings.nb.resx` | Norsk bokmål | Machine translation, unreviewed | one, other |
| nl | `Strings.nl.resx` | Nederlands | Machine translation, unreviewed | one, other |
| pl | `Strings.pl.resx` | Polski | Machine translation, unreviewed | one, few, many, other |
| pt | `Strings.pt.resx` | Português | Machine translation, unreviewed | one, other |
| ru | `Strings.ru.resx` | Русский | Machine translation, unreviewed | one, few, many, other |
| sk | `Strings.sk.resx` | Slovenčina | Machine translation, unreviewed | one, few, other |
| sv | `Strings.sv.resx` | Svenska | Machine translation, unreviewed | one, other |
| tr | `Strings.tr.resx` | Türkçe | Machine translation, unreviewed | one, other |
| uk | `Strings.uk.resx` | Українська | Machine translation, unreviewed | one, few, many, other |
| vi | `Strings.vi.resx` | Tiếng Việt | Machine translation, unreviewed | other |
| zh-Hans | `Strings.zh-Hans.resx` | 简体中文 | Machine translation, unreviewed | other |

When a native speaker has reviewed a file, change its status here (for example "Reviewed by <name>, <date>") and
update the comment at the top of the file.

## Adding a language

1. Copy `WPF/Localization/Strings.resx` to `WPF/Localization/Strings.<culture>.resx`, for example `Strings.de.resx`.
   A neutral culture (`de`) also covers its regions (`de-AT`, `de-CH`); a regional file overrides only the keys it has.
2. Set `LanguageName` to the name of the language in that language.
3. Translate the values. Keep the keys and every `{0}`, `{1}`... placeholder, including format strings such as `{0:X2}`.
   At run time a missing key falls back to English, but the tests expect a shipped file to have every key; a value
   that stays English (an acronym, a theme name) is simply copied.
4. Plurals: each plural key (`Key.other` in `Strings.resx`) needs exactly the forms of the language's plural rule, for
   example `Key.one`, `Key.few`, `Key.many` and `Key.other` in Russian. A language whose rule is not in `UiText` yet
   needs one (see Plural rules below). Add the file to the Translation status table.
5. Add the file to `WPF/ZenTimings.csproj`. It is a classic project with an explicit file list:

   ```xml
   <EmbeddedResource Include="Localization\Strings.de.resx">
     <WithCulture>false</WithCulture>
     <LogicalName>ZenTimings.Localization.Strings.de.resources</LogicalName>
   </EmbeddedResource>
   ```

   `WithCulture` false keeps it in the main assembly instead of a satellite assembly. `LogicalName` is the name
   `LanguageCatalog` looks for.
6. Run the localization tests (see below). They check the new file: every key of `Strings.resx` and no other (plural
   forms aside), the same placeholders as English, the plural forms of its rule, a `LanguageName` that is not the
   English one, its entry in `ZenTimings.csproj` and its row in the Translation status table.

## Conventions

- **Whole sentences:** a key holds a whole sentence or label, with `{0}` placeholders for values. Do not build a text
  from pieces. For counts, use `UiText.Plural` with `Key.one` / `Key.other`, not "(s)".
- **Key names:** keys are PascalCase and describe the text (`OpenSpdFailed`, `NoSensorsAvailable`). `Strings.resx` is
  sorted by key. A `<comment>` explains a key whose use is not obvious, for example a clause shown inside other
  sentences.
- **Keys mapped from core enums:** these keys are built from enum names, so their names must not change.
  - `Core.<CoreStatus>`: errors (`CoreException`, `Apob.ErrorStatus`, `ApcbBlob.ErrorStatus`).
  - `CoreStage.<CoreInitStage>`: startup stages.
  - `BclkStatus.<BclkStatus>`: BCLK measurement results.
  - `IODriver.<IODriverMessage>`: I/O driver diagnosis headlines and fixes.
  - `IODriverStartType.<IODriverStartType>`: service start types.
  - `IODriverFeature.<flags>`: what is lost without the driver. The key is the names of the set flags in bit order,
    for example `IODriverFeature.MemoryImpedanceBclkDetection`.

  `WPF/Localization/CoreText.cs` maps them. Core error texts (`Core.*`, `IODriver.*`, `IODriverFeature.*`) are shown
  only when a translation has them. In English the core's own text is shown unchanged; the English values in
  `Strings.resx` are the source for translators.
- **Plural rules:** `UiText.cs` keeps two tables side by side, keyed by language (two-letter name, or a full culture
  name): `pluralRules`, the CLDR rule for whole numbers, and `pluralCategories`, the forms each plural key has in that
  language's file (the categories the rule returns, plus `other`). English (`one` for 1, `other` for everything else)
  is the default for every language without an entry; that covers bg, da, de, el, es, fi, hu, it, nb, nl, sv and tr.
  The others:

  | Languages | Rule | Forms in the file |
  |---|---|---|
  | fr, pt | `one` for 0 and 1 | one, other |
  | cs, sk | `one` 1, `few` 2-4 | one, few, other |
  | pl | `one` 1, `few` 2-4, 22-24... (not 12-14), `many` the rest | one, few, many, other |
  | ru, uk | `one` 1, 21, 31... (not 11), `few` 2-4, 22-24... (not 12-14), `many` the rest | one, few, many, other |
  | lv | `zero` 0, 10-20, 30..., `one` 1, 21... (not 11), `other` the rest | zero, one, other |
  | ja, ko, vi, zh | always `other` | other (a `.one` equal to `.other` is allowed) |

  Portuguese has one file (`pt`) and one rule for every `pt-*` culture. It is the CLDR rule of `pt` (Brazil); CLDR's
  `pt-PT` counts only 1 as `one`, so in Portugal "0" takes the singular form. That small difference is accepted.

  A new language with other plurals adds its rule and its forms to both tables. `UiText.RegisterPluralRule` changes a
  rule at run time (the tests use it). A missing form falls back to `.other`.
- **N/A:** `"N/A"` stays the internal placeholder for a value that is not there, because the core and the timing panels
  compare against it. It is shown as `NotAvailableShort`: `TimingRow` and the N/A converters translate it, and the
  greyed-out value style recognizes both forms (`WPF/Converters/NotAvailableConverters.cs`).

## What stays English

The following stay English by design:

- the debug report, its sections and headings, and the text sent with a problem report;
- the crash log, `Debug.WriteLine` output and internal exception messages;
- the snapshot export (text, HTML, JSON) and the live snapshot file;
- the technical details of the I/O driver diagnosis;
- technical names and acronyms: timing names (tCL, tRFC...), SPD, APOB, APCB, AOD, JEDEC, XMP, EXPO, PMIC, units;
- brand, product and theme names.

## Cultures

- **Number formatting:** `CurrentCulture` is always en-US, so numbers, dates and the bindings (`FrameworkElement.Language`)
  look the same in every language.
- **UI culture:** `CurrentUICulture` follows the language only when ZenTimings has texts for it. Otherwise it stays
  en-US, so .NET's own messages in logs stay English.
- **Which file a culture uses:** the culture's own file, else the first file up its parent chain, else English. So
  `de-AT` and `de-CH` use `de`, `es-MX` uses `es`, `fr-CA` uses `fr`, every `pt-*` culture (`pt-BR`, `pt-PT`,
  `pt-AO`...) uses `pt`, and `zh-CN` and `zh-SG` use `zh-Hans`. `zh-TW`, `zh-HK` and `zh-MO` (parent `zh-Hant`) have
  no file and get English. A small alias table in `LanguageCatalog.cs` covers cultures whose parent chain does not
  reach the file: `no`, `nn` and `nn-NO` use `nb`.
- **Portuguese:** `Strings.pt.resx` aims at wording that works in Brazil and Portugal. Where there is no neutral term
  it keeps the Brazilian one (for example `arquivo`, `salvar`, `tela`, `configurações`).
- **When the language is chosen:** in the `App` constructor, before `App.xaml`'s resources load, because their styles
  hold texts too.
- **Driver cleanup:** the cleanup process (`ZenTimings.exe /driver-cleanup`, started on exit to remove the inpoutx64
  driver) does not read the settings. The main app passes its language as `/language:<culture>`. Without the argument,
  the cleanup uses the system language.

## Tests

`Tests/ZenTimings.LocalizationTests` is a console project (net472). It compiles `UiText`, `LanguageCatalog` and
`CoreText` with the English file and two test-only languages (`TestData/Strings.de.resx`, `Strings.de-AT.resx`). It
checks:

- every `CoreStatus`, `CoreInitStage`, `BclkStatus`, `IODriverMessage`, `IODriverStartType` and `IODriverFeature`
  value has its English key;
- every key used in C# (`UiText.Get/Format/TryGet/Plural("...")`) and in XAML (`{loc:Text ...}`) exists;
- each `Format` / `Plural` call passes exactly the arguments its text uses;
- XAML texts have no placeholders, except in a `StringFormat`;
- `Strings.resx` has no unused keys;
- language files have every key and no extra ones, the same placeholders as English, a `LanguageName` of their own and
  exactly the plural forms of their language; the neutral file has only `one` and `other`;
- every language file is embedded by `WPF/ZenTimings.csproj` and listed in the Translation status table, with its
  language name and plural forms;
- the plural rules return only the forms their files have, and the culture mapping (parent chain and aliases);
- at run time: the fallback chain, plurals, placeholders that don't fit, and the `CoreText` mappings, including that
  English output is the core's own text.

Run them from the repository root:

```powershell
dotnet build Tests\ZenTimings.LocalizationTests -c Debug
```

```powershell
Tests\ZenTimings.LocalizationTests\bin\Debug\net472\ZenTimings.LocalizationTests.exe
```

The exit code is 0 when every check passes. Failures are listed with the file that uses the key.

## For core contributors: a new user-facing message

ZenStates-Core has no resources and stays English. It reports what went wrong as a code, and the application shows the
text.

1. Add a value to `CoreStatus` (`ZenStates-Core/CoreStatus.cs`) with an explicit number in its group. Never renumber or
   rename existing values: the name is the key.
2. Throw `new CoreException(CoreStatus.YourStatus, "English message.", arg1, arg2)`. Keep the full English text as the
   message (logs, crash log, other consumers). Pass only numbers and names as arguments, in the order the English text
   uses them, and document them on the enum value.
   - For APOB / APCB errors, use `Apob.SetError` / `ApcbBlob.SetError`, which set the string, the status and the
     arguments together.
   - For the I/O driver diagnosis, add an `IODriverMessage` value and pass `new IODriverText(code, english, args)` to
     `Fail`.
3. Add the English key `Core.YourStatus` (or `IODriver.YourMessage`) to `WPF/Localization/Strings.resx`, with `{0}`,
   `{1}`... for the arguments, and run the localization tests.

Code that shows a core error uses `CoreText.For(exception)` (or `For(apob)`, `For(blob)`, `For(diagnosis)`) instead of
`exception.Message`.
