using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using ZenStates.Core;
using ZenStates.Core.Drivers;
using ZenStates.Core.Hardware;
using ZenTimings.Localization;

internal static class Program
{
    private static readonly string[] PluralCategories = { "zero", "one", "two", "few", "many", "other" };

    private static readonly Regex PlaceholderPattern = new Regex(@"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}(?!\})");

    private static readonly Regex CodeKeyPattern =
        new Regex(@"UiText\.(Get|Format|TryGet|TryGetTranslation|Plural)\(\s*""([^""]+)""");

    private static readonly Regex XamlKeyPattern = new Regex(@"\{loc:Text\s+(?:Key\s*=\s*)?([^\s}]+)\s*\}");

    private static int failures;
    private static int checks;
    private static string repoRoot;
    private static Dictionary<string, string> neutral;

    private static int Main()
    {
        // UiText takes the system language once, on first use; make it English for the fallback checks
        Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

        repoRoot = FindRepoRoot();
        neutral = ReadResx(Path.Combine(repoRoot, "WPF", "Localization", "Strings.resx"));

        Run("Neutral file has the language name", () =>
        {
            Equal(true, neutral.ContainsKey("LanguageName"));
        });

        Run("Every CoreStatus has an English text", () =>
        {
            foreach (string name in Enum.GetNames(typeof(CoreStatus)))
                HasKey("Core." + name);
        });

        Run("Every CoreInitStage has an English text", () =>
        {
            foreach (string name in Enum.GetNames(typeof(CoreInitStage)))
                HasKey("CoreStage." + name);
        });

        Run("Every BclkStatus has an English text", () =>
        {
            foreach (string name in Enum.GetNames(typeof(BclkStatus)))
                HasKey("BclkStatus." + name);
        });

        Run("Every I/O driver code, start type and lost feature set has an English text", () =>
        {
            foreach (IODriverMessage code in Enum.GetValues(typeof(IODriverMessage)))
            {
                if (code != IODriverMessage.None)
                    HasKey(CoreText.IODriverKeyPrefix + code);
            }

            foreach (string name in Enum.GetNames(typeof(IODriverStartType)))
                HasKey(CoreText.IODriverStartTypeKeyPrefix + name);
            HasKey(CoreText.IODriverStartTypeKeyPrefix + "Unknown");

            foreach (IODriverFeature feature in Enum.GetValues(typeof(IODriverFeature)))
            {
                if (feature != IODriverFeature.None)
                    HasKey(CoreText.FeatureKey(feature));
            }

            HasKey(CoreText.FeatureKey(IODriverDiagnostics.LostFeatures));
            string clause;
            if (neutral.TryGetValue(CoreText.FeatureKey(IODriverDiagnostics.LostFeatures), out clause))
                Equal(IODriverDiagnostics.FeatureLossText, clause);
        });

        Run("I/O driver texts use the arguments the core passes", () =>
        {
            // The codes with arguments (see IODriverMessage); all others have none
            var argumentCounts = new Dictionary<IODriverMessage, int>
            {
                { IODriverMessage.DllMissing, 1 }, { IODriverMessage.DllBlockedByAntivirus, 1 }, { IODriverMessage.DllBlockedByPolicy, 1 },
                { IODriverMessage.DllBadImage, 1 }, { IODriverMessage.DllDependencyMissing, 1 }, { IODriverMessage.DllLoadFailed, 2 },
                { IODriverMessage.AntiCheatActive, 1 }, { IODriverMessage.ServiceConfigChanged, 1 }, { IODriverMessage.DriverStartFailed, 1 },
                { IODriverMessage.FixWaitForDriverUser, 1 }, { IODriverMessage.FixWaitForDriverUserManaged, 1 },
                { IODriverMessage.FixServiceDisabled, 1 }, { IODriverMessage.FixServiceDisabledManaged, 1 },
            };

            foreach (IODriverMessage code in Enum.GetValues(typeof(IODriverMessage)))
            {
                if (code == IODriverMessage.None)
                    continue;

                int count;
                argumentCounts.TryGetValue(code, out count);
                CheckPlaceholders(CoreText.IODriverKeyPrefix + code, count, "IODriverMessage");
            }
        });

        Run("Every UiText key used in C# exists", () =>
        {
            int found = 0;
            foreach (string file in SourceFiles("*.cs"))
            {
                foreach (Match m in CodeKeyPattern.Matches(File.ReadAllText(file)))
                {
                    found++;
                    string key = m.Groups[2].Value;
                    if (m.Groups[1].Value == "Plural")
                    {
                        HasKey(key + ".one", file);
                        HasKey(key + ".other", file);
                    }
                    else
                    {
                        HasKey(key, file);
                    }
                }
            }

            Equal(true, found > 0);
        });

        Run("Every {loc:Text} key used in XAML exists", () =>
        {
            int found = 0;
            foreach (string file in SourceFiles("*.xaml"))
            {
                foreach (Match m in XamlKeyPattern.Matches(File.ReadAllText(file)))
                {
                    found++;
                    HasKey(m.Groups[1].Value, file);
                }
            }

            Equal(true, found > 0);
        });

        Run("UiText calls pass the arguments their texts use", () =>
        {
            int calls = 0;
            foreach (string file in SourceFiles("*.cs"))
            {
                string source = File.ReadAllText(file);
                foreach (Match m in CodeKeyPattern.Matches(source))
                {
                    string method = m.Groups[1].Value;
                    string key = m.Groups[2].Value;
                    List<string> args = ParseArguments(source, source.IndexOf('(', m.Index));
                    if (args == null)
                    {
                        Fail("Could not parse the call of " + key + " in " + Relative(file));
                        continue;
                    }

                    calls++;
                    int extra = args.Count - 1;     // after the key
                    if (method == "Plural")
                    {
                        // {0} is the count, {1}... the arguments after it
                        foreach (string form in new[] { ".one", ".other" })
                            CheckPlaceholders(key + form, extra, file, true);
                    }
                    else if (method == "Format")
                    {
                        CheckPlaceholders(key, extra, file);
                    }
                    else
                    {
                        CheckPlaceholders(key, 0, file);
                    }
                }
            }

            Equal(true, calls > 0);
        });

        Run("XAML texts have no placeholders, except in StringFormat", () =>
        {
            var pattern = new Regex(@"(\w+)\s*=\s*""\{loc:Text\s+([^\s}]+)\s*\}""");
            foreach (string file in SourceFiles("*.xaml"))
            {
                foreach (Match m in pattern.Matches(File.ReadAllText(file)))
                {
                    string text;
                    if (m.Groups[1].Value != "StringFormat" && neutral.TryGetValue(m.Groups[2].Value, out text) &&
                        Placeholders(text).Any())
                        Fail(m.Groups[2].Value + " has placeholders but is used as plain text in " + Relative(file));
                }
            }
        });

        Run("Every key in Strings.resx is used", () =>
        {
            var sources = new System.Text.StringBuilder();
            foreach (string file in SourceFiles("*.cs").Concat(SourceFiles("*.xaml")))
                sources.Append(File.ReadAllText(file)).Append('\n');
            string all = sources.ToString();

            foreach (string key in neutral.Keys)
            {
                // Built from enum names (CoreText), or read by LanguageCatalog
                if (key.StartsWith("Core.", StringComparison.Ordinal) || key.StartsWith("CoreStage.", StringComparison.Ordinal) ||
                    key.StartsWith("BclkStatus.", StringComparison.Ordinal) || key.StartsWith("IODriver.", StringComparison.Ordinal) ||
                    key.StartsWith("IODriverFeature.", StringComparison.Ordinal) ||
                    key.StartsWith("IODriverStartType.", StringComparison.Ordinal) || key == "LanguageName")
                    continue;

                // A plural form is used through its base key
                string lookup = key;
                int dot = key.LastIndexOf('.');
                if (dot > 0 && Array.IndexOf(PluralCategories, key.Substring(dot + 1)) >= 0)
                    lookup = key.Substring(0, dot);

                if (all.IndexOf("\"" + lookup + "\"", StringComparison.Ordinal) < 0 &&
                    !Regex.IsMatch(all, @"\{loc:Text\s+" + Regex.Escape(lookup) + @"\s*\}"))
                    Fail("Unused key in Strings.resx: " + key);
            }
        });

        Run("Language files have no extra keys and the same placeholders", () =>
        {
            foreach (string file in Directory.GetFiles(Path.Combine(repoRoot, "WPF", "Localization"), "Strings.*.resx"))
                CheckLanguageFile(file);
        });

        Run("Language files have every key and a LanguageName of their own", () =>
        {
            foreach (string file in LanguageFiles())
            {
                Dictionary<string, string> texts = ReadResx(file);
                foreach (string key in neutral.Keys)
                {
                    // Plural forms are checked by language below
                    if (PluralBase(key) == null && !texts.ContainsKey(key))
                        Fail(Path.GetFileName(file) + ": missing key " + key);
                }

                string name;
                checks++;
                if (!texts.TryGetValue("LanguageName", out name) || string.IsNullOrWhiteSpace(name) ||
                    string.Equals(name.Trim(), neutral["LanguageName"], StringComparison.OrdinalIgnoreCase))
                    Fail(Path.GetFileName(file) + ": LanguageName is empty or the English one: '" + name + "'");
            }
        });

        Run("Plural forms: English has one/other, each language exactly the forms of its rule", () =>
        {
            List<string> bases = neutral.Keys.Where(k => k.EndsWith(".other", StringComparison.Ordinal))
                .Select(k => k.Substring(0, k.Length - ".other".Length)).ToList();
            Equal(true, bases.Count > 0);

            CheckPluralForms("Strings.resx", neutral, bases, new[] { "one", "other" }, false);
            foreach (string file in LanguageFiles())
            {
                string culture = CultureOf(file);
                string[] categories = UiText.GetPluralCategories(culture);
                // Languages without plurals keep a .one equal to .other
                bool oneAllowed = categories.Length == 1;
                CheckPluralForms(Path.GetFileName(file), ReadResx(file), bases, categories, oneAllowed);
            }
        });

        Run("Plural rules return only the forms their files have", () =>
        {
            var languages = new List<string> { "en" };
            languages.AddRange(LanguageFiles().Select(CultureOf));
            foreach (string language in languages)
            {
                string[] categories = UiText.GetPluralCategories(language);
                UiText.PluralRule rule = UiText.GetPluralRule(language);
                var returned = new HashSet<string>();
                for (long n = 0; n <= 1000; n++)
                    returned.Add(rule(n));
                returned.Add(rule(-1));
                returned.Add(rule(long.MinValue));
                returned.Add(rule(long.MaxValue));

                foreach (string category in returned)
                {
                    checks++;
                    if (Array.IndexOf(categories, category) < 0)
                        Fail(language + ": the rule returns '" + category + "', which its file has no form for");
                }

                // Every form but the .other fallback is reachable
                foreach (string category in categories)
                {
                    checks++;
                    if (category != "other" && !returned.Contains(category))
                        Fail(language + ": the rule never returns '" + category + "'");
                }
            }

            string[][] samples =
            {
                new[] { "en", "0 other", "1 one", "2 other", "21 other" },
                new[] { "fr", "0 one", "1 one", "2 other" },
                new[] { "pt", "0 one", "1 one", "2 other", "100 other" },
                new[] { "pt-BR", "0 one", "1 one", "2 other" },
                new[] { "pt-PT", "0 one", "1 one", "2 other" },
                new[] { "cs", "0 other", "1 one", "2 few", "4 few", "5 other", "22 other" },
                new[] { "sk", "1 one", "3 few", "11 other" },
                new[] { "pl", "0 many", "1 one", "2 few", "5 many", "12 many", "14 many", "21 many", "22 few", "112 many", "124 few" },
                new[] { "ru", "0 many", "1 one", "2 few", "5 many", "11 many", "12 many", "21 one", "22 few", "111 many", "101 one" },
                new[] { "uk", "1 one", "3 few", "15 many", "31 one" },
                new[] { "lv", "0 zero", "1 one", "2 other", "10 zero", "11 zero", "19 zero", "20 zero", "21 one", "111 zero", "101 one" },
                new[] { "ja", "0 other", "1 other", "2 other" },
                new[] { "zh-Hans", "1 other" },
                new[] { "ko", "1 other" },
                new[] { "vi", "1 other" },
                new[] { "de", "1 one", "2 other" },
            };
            foreach (string[] sample in samples)
            {
                UiText.PluralRule rule = UiText.GetPluralRule(sample[0]);
                for (int i = 1; i < sample.Length; i++)
                {
                    string[] parts = sample[i].Split(' ');
                    string got = rule(long.Parse(parts[0], CultureInfo.InvariantCulture));
                    checks++;
                    if (got != parts[1])
                        Fail(sample[0] + " " + parts[0] + ": expected '" + parts[1] + "', got '" + got + "'");
                }
            }
        });

        Run("Culture mapping: parent chain and aliases", () =>
        {
            var available = new List<string> { "en" };
            available.AddRange(LanguageFiles().Select(CultureOf));

            // Culture -> first file it uses ("" = none, i.e. English)
            string[][] cases =
            {
                new[] { "zh-CN", "zh-Hans" }, new[] { "zh-SG", "zh-Hans" }, new[] { "zh-Hans", "zh-Hans" },
                new[] { "zh-Hans-CN", "zh-Hans" }, new[] { "zh-CHS", "zh-Hans" },
                new[] { "zh-TW", "" }, new[] { "zh-HK", "" }, new[] { "zh-MO", "" }, new[] { "zh-Hant", "" }, new[] { "zh", "" },
                new[] { "pt-BR", "pt" }, new[] { "pt-PT", "pt" }, new[] { "pt", "pt" }, new[] { "pt-AO", "pt" }, new[] { "pt-MZ", "pt" },
                new[] { "nb-NO", "nb" }, new[] { "nb", "nb" }, new[] { "nn-NO", "nb" }, new[] { "nn", "nb" }, new[] { "no", "nb" },
                new[] { "es-ES", "es" }, new[] { "es-MX", "es" }, new[] { "es-AR", "es" }, new[] { "es-419", "es" },
                new[] { "nl-BE", "nl" }, new[] { "nl-NL", "nl" }, new[] { "sv-FI", "sv" }, new[] { "sv-SE", "sv" },
                new[] { "de-AT", "de" }, new[] { "de-CH", "de" }, new[] { "fr-CA", "fr" }, new[] { "fr-BE", "fr" },
                new[] { "it-CH", "it" }, new[] { "ko-KR", "ko" }, new[] { "ja-JP", "ja" },
                new[] { "ru-BY", "ru" }, new[] { "ru-KZ", "ru" }, new[] { "ru-UA", "ru" }, new[] { "uk-UA", "uk" },
                new[] { "bg-BG", "bg" }, new[] { "cs-CZ", "cs" }, new[] { "sk-SK", "sk" }, new[] { "pl-PL", "pl" },
                new[] { "hu-HU", "hu" }, new[] { "fi-FI", "fi" }, new[] { "da-DK", "da" }, new[] { "el-GR", "el" },
                new[] { "tr-TR", "tr" }, new[] { "lv-LV", "lv" }, new[] { "vi-VN", "vi" },
                new[] { "en-US", "en" }, new[] { "en-GB", "en" },
                new[] { "ar-SA", "" }, new[] { "he-IL", "" }, new[] { "et-EE", "" },
            };

            int skipped = 0;
            foreach (string[] c in cases)
            {
                CultureInfo culture = LanguageCatalog.TryGetCulture(c[0]);
                if (culture == null)
                {
                    // Not every culture exists on every Windows version
                    skipped++;
                    Console.WriteLine("  (skipped " + c[0] + ": not a culture on this system)");
                    continue;
                }

                List<string> files = LanguageCatalog.Resolve(culture, available);
                Equal(c[0] + " -> " + c[1], c[0] + " -> " + (files.Count > 0 ? files[0] : ""));
            }

            Equal(true, skipped < 5);
            Equal(null, LanguageCatalog.GetAlias("pt"));
            Equal("nb", LanguageCatalog.GetAlias("nn"));
            Equal(null, LanguageCatalog.GetAlias("zh"));
        });

        Run("Language files are embedded by the WPF project", () =>
        {
            string project = File.ReadAllText(Path.Combine(repoRoot, "WPF", "ZenTimings.csproj"));
            foreach (string file in LanguageFiles())
            {
                string culture = CultureOf(file);
                var entry = new Regex(@"<EmbeddedResource Include=""Localization\\Strings\." + Regex.Escape(culture) +
                    @"\.resx"">\s*<WithCulture>false</WithCulture>\s*<LogicalName>ZenTimings\.Localization\.Strings\." +
                    Regex.Escape(culture) + @"\.resources</LogicalName>");
                checks++;
                if (!entry.IsMatch(project))
                    Fail("ZenTimings.csproj does not embed Strings." + culture + ".resx with WithCulture false and its LogicalName");
            }
        });

        Run("LOCALIZATION.md lists exactly the language files", () =>
        {
            Dictionary<string, string[]> rows = ReadStatusTable(Path.Combine(repoRoot, "LOCALIZATION.md"));
            var cultures = LanguageFiles().Select(CultureOf).ToList();
            Equal(string.Join(",", cultures.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)),
                string.Join(",", rows.Keys.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)));

            foreach (string file in LanguageFiles())
            {
                string culture = CultureOf(file);
                string[] row;
                if (!rows.TryGetValue(culture, out row))
                    continue;

                Equal(culture + ": `" + Path.GetFileName(file) + "`", culture + ": " + row[1]);
                Equal(culture + ": " + ReadResx(file)["LanguageName"], culture + ": " + row[2]);
                Equal(true, row[3].Length > 0);
                Equal(culture + ": " + string.Join(", ", UiText.GetPluralCategories(culture)), culture + ": " + row[4]);
            }
        });

        Run("Neutral placeholders are well formed", () =>
        {
            foreach (KeyValuePair<string, string> entry in neutral)
            {
                try
                {
                    string.Format(CultureInfo.InvariantCulture, entry.Value, new object[10].Select(_ => (object)0).ToArray());
                }
                catch (FormatException)
                {
                    Fail("Neutral text " + entry.Key + " is not a valid format string");
                }
            }
        });

        Run("Languages are discovered from the embedded files", () =>
        {
            var names = UiText.AvailableLanguages.Select(l => l.CultureName).ToArray();
            Equal("en,de,de-AT", string.Join(",", names));
            Equal("English", UiText.AvailableLanguages[0].DisplayName);
            Equal("Deutsch", UiText.AvailableLanguages[1].DisplayName);
        });

        Run("Fallback chain: exact culture, parent, English", () =>
        {
            UiText.SetLanguage("de-AT");
            Equal("de-AT", UiText.CurrentLanguage);
            Equal("de-AT", UiText.CurrentCulture.Name);
            Equal("Sprache (AT)", UiText.Get("Language"));
            Equal("Systemstandard", UiText.Get("SystemDefaultLanguage"));
            Equal(neutral["LanguageRestartHint"], UiText.Get("LanguageRestartHint"));
        });

        Run("A region without its own file uses the parent language", () =>
        {
            UiText.SetLanguage("de-CH");
            Equal("de", UiText.CurrentLanguage);
            Equal("de-CH", UiText.CurrentCulture.Name);
            Equal("Sprache", UiText.Get("Language"));
        });

        Run("Unknown languages fall back to the system language, then English", () =>
        {
            foreach (string setting in new[] { "", null, "  ", "fr", "xx-not-a-culture", "zh-CN" })
            {
                UiText.SetLanguage(setting);
                Equal("en", UiText.CurrentLanguage);
                Equal("en-US", UiText.CurrentCulture.Name);
                Equal("English", UiText.Get("LanguageName"));
            }
        });

        Run("The configured setting is kept as given (trimmed)", () =>
        {
            UiText.SetLanguage(" fr ");
            Equal("fr", UiText.ConfiguredLanguage);
            UiText.SetLanguage(null);
            Equal("", UiText.ConfiguredLanguage);
        });

        Run("Missing keys: Get returns the key, TryGet null", () =>
        {
            UiText.SetLanguage("de");
            Equal("No.Such.Key", UiText.Get("No.Such.Key"));
            Equal(null, UiText.TryGet("No.Such.Key"));
            Equal(null, UiText.TryGetTranslation("LanguageRestartHint"));
            Equal("Sprache", UiText.TryGetTranslation("Language"));
        });

        Run("Format falls back to English when a translation does not fit", () =>
        {
            UiText.SetLanguage("de");
            Equal("Can't load DLL inpoutx64.dll", UiText.Format("Core.DllLoadFailed", "inpoutx64.dll"));
            Equal("SPD von DIMM 0x51 nicht lesbar.", UiText.Format("Core.SpdReadFailed", (byte)0x51));
        });

        Run("Plurals: one / other with the English rule, registered rules", () =>
        {
            UiText.SetLanguage("de");
            Equal("1 Eintrag", UiText.Plural("Test.Items", 1, "x"));
            Equal("2 Eintraege in x", UiText.Plural("Test.Items", 2, "x"));
            Equal("0 Eintraege in x", UiText.Plural("Test.Items", 0, "x"));
            Equal("3 Dateien", UiText.Plural("Test.Files", 3));
            UiText.RegisterPluralRule("de", count => count >= 2 && count <= 4 ? "few" : count == 1 ? "one" : "other");
            Equal("3 Dateien (few)", UiText.Plural("Test.Files", 3));
            // No .few for Items: falls back to .other
            Equal("3 Eintraege in x", UiText.Plural("Test.Items", 3, "x"));
            UiText.RegisterPluralRule("de", UiText.EnglishPlural);
            Equal("Test.Missing", UiText.Plural("Test.Missing", 1));
        });

        Run("CoreText: English shows the core text as is", () =>
        {
            UiText.SetLanguage("en");
            var ex = new CoreException(CoreStatus.SpdReadFailed, "Could not read SPD from DIMM at address 0x51.", (byte)0x51);
            Equal(ex.Message, CoreText.For(ex));
            Equal("plain", CoreText.For(new InvalidOperationException("plain")));
            Equal("English core text", CoreText.For(CoreStatus.PciBusTimeout, new object[] { 5000 }, "English core text"));
            Equal("BCLK, TSC", CoreText.For(CoreInitStage.Bclk, "TSC"));
            Equal("SMU", CoreText.For(CoreInitStage.Smu, null));
            Equal("Not available", CoreText.For(BclkStatus.Unavailable));
        });

        Run("CoreText: translated status with its arguments", () =>
        {
            UiText.SetLanguage("de");
            var ex = new CoreException(CoreStatus.SpdReadFailed, "Could not read SPD from DIMM at address 0x51.", (byte)0x51);
            Equal("SPD von DIMM 0x51 nicht lesbar.", CoreText.For(ex));
            // Broken translation: the English core text
            var dll = new CoreException(CoreStatus.DllLoadFailed, "Can't load DLL a.dll", new Exception("inner"), "a.dll");
            Equal("Can't load DLL a.dll", CoreText.For(dll));
            Equal("inner", dll.InnerException.Message);
            // Not translated: the English core text
            Equal("core english", CoreText.For(CoreStatus.NoDdr5Modules, null, "core english"));
            Equal("SMU (de), x", CoreText.For(CoreInitStage.Smu, "x"));
            Equal("core english", CoreText.For(CoreStatus.None, null, "core english"));
        });

        Run("I/O driver diagnosis: English is the core's text as is", () =>
        {
            UiText.SetLanguage("en");
            IODriverDiagnosis d = Diagnosis(IODriverMessage.DllMissing, "inpoutx64.dll was not found in the ZenTimings folder.",
                new object[] { "inpoutx64.dll" }, IODriverMessage.FixDllMissing, "Reinstall.", new object[0], @"Expected at: C:\x");
            Equal(d.ToMessage(), CoreText.For(d));
            Equal(d.ToMessage(false), CoreText.For(d, false));
            Equal(IODriverDiagnostics.FeatureLossText,
                CoreText.ForLostFeatures(IODriverDiagnostics.LostFeatures, IODriverDiagnostics.FeatureLossText));
        });

        Run("I/O driver diagnosis: translated pieces, English where there is none", () =>
        {
            UiText.SetLanguage("de");
            IODriverDiagnosis d = Diagnosis(IODriverMessage.DllMissing, "inpoutx64.dll was not found in the ZenTimings folder.",
                new object[] { "inpoutx64.dll" }, IODriverMessage.FixDllMissing, "Reinstall.", new object[0], @"Expected at: C:\x");
            Equal("inpoutx64.dll fehlt im ZenTimings-Ordner.\n\nReinstall.\n\nDetails:\n- Expected at: C:\\x", CoreText.For(d));

            d = Diagnosis(IODriverMessage.ServiceConfigChanged, "english", new object[] { IODriverStartType.Manual },
                IODriverMessage.None, null, new object[0], null);
            Equal("Starttyp \"manuell\".", CoreText.For(d));

            d = Diagnosis(IODriverMessage.ServiceConfigChanged, "english", new object[] { (IODriverStartType)9 },
                IODriverMessage.None, null, new object[0], null);
            Equal("Starttyp \"unknown (9)\".", CoreText.For(d));

            d = Diagnosis(IODriverMessage.DriverStartFailed, "english", new object[] { 5 }, IODriverMessage.None, null, new object[0], null);
            string started = CoreText.For(d);
            Equal(true, started.StartsWith("Start fehlgeschlagen: ", StringComparison.Ordinal) &&
                        started.EndsWith(" (error 5).", StringComparison.Ordinal));

            // A translation that does not fit its arguments: the English headline
            d = Diagnosis(IODriverMessage.DllMissing, "english", new object[0], IODriverMessage.None, null, new object[0], null);
            Equal("english", CoreText.For(d));

            Equal(IODriverDiagnostics.FeatureLossText,
                CoreText.ForLostFeatures(IODriverDiagnostics.LostFeatures, IODriverDiagnostics.FeatureLossText));
            Equal("IODriverFeature.MemoryImpedanceBclkDetection", CoreText.FeatureKey(IODriverDiagnostics.LostFeatures));
            Equal("IODriverFeature.BclkDetection", CoreText.FeatureKey(IODriverFeature.BclkDetection));
        });

        Run("CoreException keeps status, arguments and timeout kind", () =>
        {
            var ex = new CoreException(CoreStatus.SmbusTimeout, "Timed out", 250);
            Equal(true, ex.IsTimeout);
            Equal(true, CoreException.IsTimeoutException(ex));
            Equal(true, CoreException.IsTimeoutException(new TimeoutException()));
            Equal(false, CoreException.IsTimeoutException(new CoreException(CoreStatus.NoDdr5Modules, "x")));
            Equal(1, ex.Args.Length);
            Equal(250, (int)ex.Args[0]);
            Equal(0, new CoreException(CoreStatus.NotAmdCpu, "x").Args.Length);
            Equal(true, new CoreException(CoreStatus.NotAmdCpu, "x") is ApplicationException);
            Equal(CoreStatus.None, CoreException.GetStatus(new Exception()));
        });

        Console.WriteLine();
        Console.WriteLine("{0} checks, {1} failures", checks, failures);
        return failures == 0 ? 0 : 1;
    }

    // A diagnosis as the core builds it; its setters are internal to the core
    private static IODriverDiagnosis Diagnosis(IODriverMessage headlineCode, string headline, object[] headlineArgs,
        IODriverMessage fixCode, string fix, object[] fixArgs, string detail)
    {
        var d = new IODriverDiagnosis();
        Type type = typeof(IODriverDiagnosis);
        type.GetProperty("HeadlineCode").SetValue(d, headlineCode, null);
        type.GetProperty("Headline").SetValue(d, headline, null);
        type.GetProperty("HeadlineArgs").SetValue(d, headlineArgs, null);
        type.GetProperty("FixCode").SetValue(d, fixCode, null);
        type.GetProperty("Fix").SetValue(d, fix, null);
        type.GetProperty("FixArgs").SetValue(d, fixArgs, null);
        if (detail != null)
            d.Details.Add(detail);
        return d;
    }

    private static void CheckLanguageFile(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        string cultureName = name.Substring("Strings.".Length);
        CultureInfo culture = null;
        try
        {
            culture = CultureInfo.GetCultureInfo(cultureName);
        }
        catch (ArgumentException)
        {
        }

        if (culture == null)
        {
            Fail(Path.GetFileName(file) + ": '" + cultureName + "' is not a culture name");
            return;
        }

        Dictionary<string, string> texts = ReadResx(file);
        if (!texts.ContainsKey("LanguageName"))
            Fail(Path.GetFileName(file) + ": has no LanguageName");

        foreach (KeyValuePair<string, string> entry in texts)
        {
            string reference;
            if (!neutral.TryGetValue(entry.Key, out reference))
            {
                // A plural form the language has and English hasn't (Key.few) is fine when Key.other exists
                int dot = entry.Key.LastIndexOf('.');
                string category = dot > 0 ? entry.Key.Substring(dot + 1) : null;
                if (category == null || Array.IndexOf(PluralCategories, category) < 0 ||
                    !neutral.TryGetValue(entry.Key.Substring(0, dot) + ".other", out reference))
                {
                    Fail(Path.GetFileName(file) + ": key " + entry.Key + " is not in Strings.resx");
                    continue;
                }
            }

            string expected = string.Join(",", Placeholders(reference));
            string actual = string.Join(",", Placeholders(entry.Value));
            if (expected != actual)
                Fail(Path.GetFileName(file) + ": " + entry.Key + " has placeholders {" + actual + "}, English has {" + expected + "}");
        }
    }

    // The shipped language files, WPF/Localization/Strings.<culture>.resx
    private static IEnumerable<string> LanguageFiles()
    {
        return Directory.GetFiles(Path.Combine(repoRoot, "WPF", "Localization"), "Strings.*.resx")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    private static string CultureOf(string file)
    {
        return Path.GetFileNameWithoutExtension(file).Substring("Strings.".Length);
    }

    // The base of a plural form key (Key.one -> Key), or null when key is not one
    private static string PluralBase(string key)
    {
        int dot = key.LastIndexOf('.');
        return dot > 0 && Array.IndexOf(PluralCategories, key.Substring(dot + 1)) >= 0 ? key.Substring(0, dot) : null;
    }

    // Each plural key has exactly the given forms; a .one equal to .other may be there when oneAllowed
    private static void CheckPluralForms(string fileName, Dictionary<string, string> texts, List<string> bases,
        string[] categories, bool oneAllowed)
    {
        foreach (string key in bases)
        {
            foreach (string category in PluralCategories)
            {
                string text;
                bool present = texts.TryGetValue(key + "." + category, out text);
                bool required = Array.IndexOf(categories, category) >= 0;
                checks++;
                if (required && !present)
                {
                    Fail(fileName + ": missing plural form " + key + "." + category);
                }
                else if (!required && present)
                {
                    string other;
                    if (!(oneAllowed && category == "one" && texts.TryGetValue(key + ".other", out other) && other == text))
                        Fail(fileName + ": plural form " + key + "." + category + " is not used by its language");
                }
            }
        }
    }

    // The rows of the "Translation status" table: culture -> cells (culture, file, language, status, plural forms)
    private static Dictionary<string, string[]> ReadStatusTable(string path)
    {
        var rows = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        bool inSection = false;
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inSection = line.Trim() == "## Translation status";
                continue;
            }

            if (!inSection || !line.StartsWith("|", StringComparison.Ordinal))
                continue;

            string[] cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Length != 5 || cells[0] == "Culture" || cells[0].StartsWith("-", StringComparison.Ordinal))
                continue;

            if (rows.ContainsKey(cells[0]))
                Fail("LOCALIZATION.md: " + cells[0] + " is listed twice");
            rows[cells[0]] = cells;
        }

        if (rows.Count == 0)
            Fail("LOCALIZATION.md: no Translation status table");
        return rows;
    }

    // The text of key must use exactly {0}..{count-1}; a plural form may leave out {0} (the count)
    private static void CheckPlaceholders(string key, int count, string file, bool countOptional = false)
    {
        string text;
        if (!neutral.TryGetValue(key, out text))
            return;     // reported by the key checks

        List<int> used = Placeholders(text).ToList();
        if (countOptional && !used.Contains(0) && count > 0)
            used.Insert(0, 0);
        string expected = string.Join(",", Enumerable.Range(0, count));
        string actual = string.Join(",", used);
        if (expected != actual)
            Fail(key + " uses {" + actual + "} but is passed " + count + " argument(s) in " + Relative(file));
    }

    /// <summary>
    /// The top-level arguments of the call whose "(" is at <paramref name="open"/>, as source text; null when the
    /// source can't be followed. Strings (regular, verbatim, interpolated with nested holes) and chars are skipped.
    /// </summary>
    private static List<string> ParseArguments(string s, int open)
    {
        if (open < 0 || s[open] != '(')
            return null;

        var args = new List<string>();
        int depth = 0, start = open + 1;
        for (int i = open; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"' || c == '\'' || ((c == '$' || c == '@') && i + 1 < s.Length && (s[i + 1] == '"' || s[i + 1] == '$' || s[i + 1] == '@')))
            {
                i = SkipLiteral(s, i);
                if (i < 0)
                    return null;
                continue;
            }

            if (c == '(' || c == '[' || c == '{')
            {
                depth++;
            }
            else if (c == ')' || c == ']' || c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    string last = s.Substring(start, i - start).Trim();
                    if (last.Length > 0 || args.Count > 0)
                        args.Add(last);
                    return args;
                }
            }
            else if (c == ',' && depth == 1)
            {
                args.Add(s.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }

        return null;
    }

    // Returns the index of the last character of the literal starting at i, -1 when it does not end
    private static int SkipLiteral(string s, int i)
    {
        bool verbatim = false, interpolated = false;
        while (s[i] == '$' || s[i] == '@')
        {
            if (s[i] == '$') interpolated = true;
            if (s[i] == '@') verbatim = true;
            i++;
        }

        char quote = s[i];
        for (i++; i < s.Length; i++)
        {
            char c = s[i];
            if (!verbatim && c == '\\')
            {
                i++;
                continue;
            }

            if (c == quote)
            {
                if (verbatim && i + 1 < s.Length && s[i + 1] == quote)
                {
                    i++;
                    continue;
                }

                return i;
            }

            if (interpolated && c == '{')
            {
                if (i + 1 < s.Length && s[i + 1] == '{')
                {
                    i++;
                    continue;
                }

                // A hole: code up to the matching }, which may hold strings of its own
                int depth = 1;
                for (i++; i < s.Length && depth > 0; i++)
                {
                    char h = s[i];
                    if (h == '"' || h == '\'' || ((h == '$' || h == '@') && i + 1 < s.Length && (s[i + 1] == '"' || s[i + 1] == '$' || s[i + 1] == '@')))
                    {
                        i = SkipLiteral(s, i);
                        if (i < 0)
                            return -1;
                    }
                    else if (h == '{')
                    {
                        depth++;
                    }
                    else if (h == '}')
                    {
                        depth--;
                    }
                }

                i--;
            }
        }

        return -1;
    }

    private static string Relative(string file)
    {
        return file.StartsWith(repoRoot, StringComparison.OrdinalIgnoreCase) ? file.Substring(repoRoot.Length) : file;
    }

    private static IEnumerable<int> Placeholders(string text)
    {
        var set = new SortedSet<int>();
        foreach (Match m in PlaceholderPattern.Matches(text ?? string.Empty))
            set.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        return set;
    }

    private static Dictionary<string, string> ReadResx(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement data in XDocument.Load(path).Root.Elements("data"))
        {
            string key = (string)data.Attribute("name");
            if (result.ContainsKey(key))
                Fail(Path.GetFileName(path) + ": duplicate key " + key);
            result[key] = (string)data.Element("value") ?? string.Empty;
        }

        return result;
    }

    // The application sources: WPF and the shared Common folder (not the unmaintained WPF-no-themes copies)
    private static IEnumerable<string> SourceFiles(string pattern)
    {
        foreach (string dir in new[] { "WPF", "Common" })
        {
            string root = Path.Combine(repoRoot, dir);
            if (!Directory.Exists(root))
                continue;

            foreach (string file in Directory.GetFiles(root, pattern, SearchOption.AllDirectories))
            {
                string relative = file.Substring(root.Length);
                if (relative.IndexOf(@"\bin\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    relative.IndexOf(@"\obj\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    relative.IndexOf(@"\packages\", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                yield return file;
            }
        }
    }

    private static string FindRepoRoot()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "WPF", "ZenTimings.csproj")))
                return dir;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
        }

        throw new InvalidOperationException("Repository root (with WPF\\ZenTimings.csproj) not found above " + AppDomain.CurrentDomain.BaseDirectory);
    }

    private static void HasKey(string key, string file = null)
    {
        if (!neutral.ContainsKey(key))
            Fail("Missing in Strings.resx: " + key + (file != null ? " (used in " + file.Substring(repoRoot.Length) + ")" : ""));
    }

    private static void Run(string name, Action test)
    {
        int before = failures;
        try
        {
            test();
        }
        catch (Exception ex)
        {
            Fail("Exception: " + ex);
        }

        Console.WriteLine("{0} {1}", failures == before ? "PASS" : "FAIL", name);
    }

    private static void Equal<T>(T expected, T actual)
    {
        checks++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            Fail(string.Format("expected <{0}>, got <{1}>", expected, actual));
    }

    private static void Fail(string message)
    {
        failures++;
        Console.WriteLine("  " + message);
    }
}
