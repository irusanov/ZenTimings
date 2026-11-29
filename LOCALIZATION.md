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

## Adding a language

1. Copy `WPF/Localization/Strings.resx` to `WPF/Localization/Strings.<culture>.resx`, for example `Strings.de.resx`.
   A neutral culture (`de`) also covers its regions (`de-AT`, `de-CH`); a regional file overrides only the keys it has.
2. Set `LanguageName` to the name of the language in that language.
3. Translate the values. Keep the keys and every `{0}`, `{1}`... placeholder, including format strings such as `{0:X2}`.
   You can leave out keys: they fall back to English.
4. Plurals: translate both `Key.one` and `Key.other`. A language with more plural forms can add `Key.zero`, `Key.two`,
   `Key.few` or `Key.many` for any `Key.other` in `Strings.resx`. It also needs a plural rule (see Conventions).
5. Add the file to `WPF/ZenTimings.csproj`. It is a classic project with an explicit file list:

   ```xml
   <EmbeddedResource Include="Localization\Strings.de.resx">
     <WithCulture>false</WithCulture>
     <LogicalName>ZenTimings.Localization.Strings.de.resources</LogicalName>
   </EmbeddedResource>
   ```

   `WithCulture` false keeps it in the main assembly instead of a satellite assembly. `LogicalName` is the name
   `LanguageCatalog` looks for.
6. Run the localization tests (see below). They check the new file: no keys that `Strings.resx` lacks (plural forms
   aside), the same placeholders as English, and a `LanguageName`.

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
- **Plural rules:** `UiText` keeps a table of plural rules per language. English (`one` for 1, `other` for everything
  else) is the default for every language without an entry. Register a rule for a language whose plurals differ with
  `UiText.RegisterPluralRule("ru", count => ...)`. The rule returns `zero`, `one`, `two`, `few`, `many` or `other`.
  A missing form falls back to `.other`.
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
- language files have no extra keys and the same placeholders as English;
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
