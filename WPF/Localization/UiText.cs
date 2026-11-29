using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;

namespace ZenTimings.Localization
{
    /// <summary>
    /// The user interface texts. Each key is looked up in the chosen language, then in its parent languages (de-AT, de),
    /// then in the neutral English file, which has every key. A key that is missing everywhere is returned as is.
    /// </summary>
    internal static class UiText
    {
        /// <summary>Picks the plural category ("zero", "one", "two", "few", "many" or "other") for a count.</summary>
        internal delegate string PluralRule(long count);

        internal const string PluralOne = "one";
        internal const string PluralOther = "other";

        // The display language of Windows, read before the application sets its own
        private static readonly CultureInfo systemUICulture = CultureInfo.CurrentUICulture;

        private static readonly CultureInfo englishCulture = CultureInfo.GetCultureInfo("en-US");

        private static readonly object pluralRulesLock = new object();

        // By language (two-letter or full culture name); English is the default for languages without an entry
        private static readonly Dictionary<string, PluralRule> pluralRules =
            new Dictionary<string, PluralRule>(StringComparer.OrdinalIgnoreCase)
            {
                { LanguageCatalog.NeutralCultureName, EnglishPlural },
            };

        private sealed class LanguageState
        {
            public string Configured;
            public CultureInfo Culture;
            public string[] Names;                          // cultures of Tables, most specific first, "en" last
            public Dictionary<string, string>[] Tables;     // texts in lookup order, the neutral English one last
        }

        private static volatile LanguageState state;

        /// <summary>
        /// The language setting last passed to <see cref="SetLanguage"/>: "" for the system language, else a culture name.
        /// </summary>
        internal static string ConfiguredLanguage => State.Configured;

        /// <summary>
        /// The culture name of the language the texts come from: the most specific one with a text file ("en" when
        /// only English is there).
        /// </summary>
        internal static string CurrentLanguage => State.Names[0];

        /// <summary>
        /// The culture of the language in use, for CurrentUICulture: the chosen or system culture when there are texts
        /// for it, else en-US.
        /// </summary>
        internal static CultureInfo CurrentCulture => State.Culture;

        /// <summary>The languages there are texts for, English first.</summary>
        internal static ReadOnlyCollection<LanguageInfo> AvailableLanguages => LanguageCatalog.Languages;

        /// <summary>
        /// Selects the language: "" or null for the system language, else a culture name (e.g. "de" or "zh-CN"). A name
        /// without texts (not a culture, or no file for it or its parents) falls back to the system language, then to
        /// English. Texts already shown keep their language, so this is applied once at startup.
        /// </summary>
        internal static void SetLanguage(string cultureName)
        {
            string configured = cultureName == null ? string.Empty : cultureName.Trim();

            CultureInfo culture = LanguageCatalog.TryGetCulture(configured);
            List<string> names = culture != null ? LanguageCatalog.Resolve(culture) : new List<string>();

            if (names.Count == 0)
            {
                if (configured.Length > 0)
                    Debug.WriteLine($"Localization: no texts for language '{configured}', using the system language.");

                culture = systemUICulture;
                names = LanguageCatalog.Resolve(culture);
            }

            if (names.Count == 0)
            {
                culture = englishCulture;
                names = new List<string> { LanguageCatalog.NeutralCultureName };
            }

            // The neutral English texts always close the chain
            names.RemoveAll(n => string.Equals(n, LanguageCatalog.NeutralCultureName, StringComparison.OrdinalIgnoreCase));
            names.Add(LanguageCatalog.NeutralCultureName);

            var tables = new List<Dictionary<string, string>>();
            var usedNames = new List<string>();
            foreach (string name in names)
            {
                Dictionary<string, string> table = LanguageCatalog.GetTable(name);
                if (table != null)
                {
                    tables.Add(table);
                    usedNames.Add(name);
                }
            }

            if (usedNames.Count == 0)
                usedNames.Add(LanguageCatalog.NeutralCultureName);

            state = new LanguageState
            {
                Configured = configured,
                Culture = culture,
                Names = usedNames.ToArray(),
                Tables = tables.ToArray(),
            };
        }

        /// <summary>The text of <paramref name="key"/>; the key itself (and a debug message) when there is none.</summary>
        internal static string Get(string key)
        {
            string text = TryGet(key);
            if (text != null)
                return text;

            Debug.WriteLine($"Localization: missing text '{key}'.");
            return key ?? string.Empty;
        }

        /// <summary>The text of <paramref name="key"/>, or null when there is none.</summary>
        internal static string TryGet(string key)
        {
            return Lookup(key, true);
        }

        /// <summary>
        /// The text of <paramref name="key"/> from the chosen language or its parents only, or null when only the neutral
        /// English file has it (the caller then uses its own English text).
        /// </summary>
        internal static string TryGetTranslation(string key)
        {
            return Lookup(key, false);
        }

        /// <summary>
        /// The text of <paramref name="key"/> with {0}, {1}... replaced by <paramref name="args"/>, formatted with the
        /// current culture. A text whose placeholders don't fit the arguments falls back to the English text.
        /// </summary>
        internal static string Format(string key, params object[] args)
        {
            return SafeFormat(key, Get(key), args);
        }

        /// <summary>
        /// The plural form of <paramref name="key"/> for <paramref name="count"/>: the text of key.one, key.other (or the
        /// category the language's rule picks), formatted with {0} = count and {1}... = <paramref name="args"/>.
        /// </summary>
        internal static string Plural(string key, long count, params object[] args)
        {
            string formKey = key + "." + GetPluralRule()(count);
            string text = TryGet(formKey);
            if (text == null)
            {
                formKey = key + "." + PluralOther;
                text = TryGet(formKey);
            }

            if (text == null)
            {
                Debug.WriteLine($"Localization: missing plural text '{key}'.");
                return key ?? string.Empty;
            }

            object[] all = new object[(args?.Length ?? 0) + 1];
            all[0] = count;
            if (args != null)
                Array.Copy(args, 0, all, 1, args.Length);

            return SafeFormat(formKey, text, all);
        }

        /// <summary>
        /// Sets the plural rule of a language (two-letter name such as "ru", or a full culture name), for languages whose
        /// plurals differ from English.
        /// </summary>
        internal static void RegisterPluralRule(string language, PluralRule rule)
        {
            if (string.IsNullOrEmpty(language) || rule == null)
                return;

            lock (pluralRulesLock)
                pluralRules[language] = rule;
        }

        /// <summary>English and the default: "one" for 1, "other" for everything else.</summary>
        internal static string EnglishPlural(long count)
        {
            return count == 1 ? PluralOne : PluralOther;
        }

        private static LanguageState State
        {
            get
            {
                LanguageState current = state;
                if (current == null)
                {
                    SetLanguage(string.Empty);
                    current = state;
                }

                return current;
            }
        }

        private static string Lookup(string key, bool includeNeutral)
        {
            if (key == null)
                return null;

            Dictionary<string, string>[] tables = State.Tables;
            int count = includeNeutral ? tables.Length : tables.Length - 1;
            for (int i = 0; i < count; i++)
            {
                if (tables[i].TryGetValue(key, out string text))
                    return text;
            }

            return null;
        }

        private static PluralRule GetPluralRule()
        {
            LanguageState current = State;
            lock (pluralRulesLock)
            {
                foreach (string name in current.Names)
                {
                    if (pluralRules.TryGetValue(name, out PluralRule rule))
                        return rule;

                    CultureInfo culture = LanguageCatalog.TryGetCulture(name);
                    if (culture != null && pluralRules.TryGetValue(culture.TwoLetterISOLanguageName, out rule))
                        return rule;
                }
            }

            return EnglishPlural;
        }

        private static string SafeFormat(string key, string text, object[] args)
        {
            try
            {
                return string.Format(System.Globalization.CultureInfo.CurrentCulture, text, args ?? new object[0]);
            }
            catch (FormatException ex)
            {
                Debug.WriteLine($"Localization: text '{key}' does not fit its arguments: {ex.Message}");
            }

            Dictionary<string, string> neutral = LanguageCatalog.Neutral;
            if (neutral != null && key != null && neutral.TryGetValue(key, out string english) && english != text)
            {
                try
                {
                    return string.Format(System.Globalization.CultureInfo.CurrentCulture, english, args ?? new object[0]);
                }
                catch (FormatException)
                {
                    // Shown unformatted below
                }
            }

            return text;
        }
    }
}
