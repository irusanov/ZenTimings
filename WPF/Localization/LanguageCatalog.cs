using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Resources;

namespace ZenTimings.Localization
{
    /// <summary>A language the application has texts for.</summary>
    internal sealed class LanguageInfo
    {
        public LanguageInfo(string cultureName, string displayName)
        {
            CultureName = cultureName;
            DisplayName = displayName;
        }

        /// <summary>The culture name of the text file: "en" for the built-in English texts, else e.g. "de" or "zh-CN".</summary>
        public string CultureName { get; }

        /// <summary>The name of the language in that language (the LanguageName text of its file).</summary>
        public string DisplayName { get; }

        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// The text files embedded in the assembly: the neutral English one (manifest name
    /// ZenTimings.Localization.Strings.resources) and one per language
    /// (ZenTimings.Localization.Strings.&lt;culture&gt;.resources). Found by name at startup, so a language is added by
    /// adding its file; there is no list of languages in code.
    /// </summary>
    internal static class LanguageCatalog
    {
        internal const string BaseName = "ZenTimings.Localization.Strings";
        internal const string NeutralCultureName = "en";
        internal const string LanguageNameKey = "LanguageName";
        private const string ResourceSuffix = ".resources";

        private static readonly Assembly assembly = typeof(LanguageCatalog).Assembly;
        private static readonly object tablesLock = new object();

        // Culture name (as CultureInfo spells it) to manifest resource name; the neutral file is under NeutralCultureName
        private static readonly Dictionary<string, string> resourceNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, Dictionary<string, string>> tables =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private static ReadOnlyCollection<LanguageInfo> languages;

        static LanguageCatalog()
        {
            Discover();
        }

        /// <summary>English first, then the other languages by culture name.</summary>
        internal static ReadOnlyCollection<LanguageInfo> Languages
        {
            get
            {
                if (languages == null)
                    languages = BuildLanguageList();
                return languages;
            }
        }

        /// <summary>True when there is a text file for exactly this culture ("en" is always there).</summary>
        internal static bool Contains(string cultureName)
        {
            return !string.IsNullOrEmpty(cultureName) && resourceNames.ContainsKey(cultureName);
        }

        /// <summary>
        /// The cultures with a text file, from <paramref name="culture"/> up through its parents (e.g. de-AT, de;
        /// zh-CN, zh-Hans), most specific first. Empty when none has one.
        /// </summary>
        internal static List<string> Resolve(CultureInfo culture)
        {
            var result = new List<string>();
            for (CultureInfo c = culture; c != null && !string.IsNullOrEmpty(c.Name); c = c.Parent)
            {
                if (resourceNames.TryGetValue(c.Name, out _) && !ContainsIgnoreCase(result, c.Name))
                    result.Add(CanonicalName(c.Name));

                if (c.Parent == null || c.Parent.Equals(c))
                    break;
            }

            return result;
        }

        /// <summary>The texts of one culture, loaded on first use; null when there is no file for it.</summary>
        internal static Dictionary<string, string> GetTable(string cultureName)
        {
            if (!resourceNames.TryGetValue(cultureName ?? string.Empty, out string resourceName))
                return null;

            lock (tablesLock)
            {
                if (!tables.TryGetValue(cultureName, out Dictionary<string, string> table))
                {
                    table = Load(resourceName);
                    tables[cultureName] = table;
                }

                return table;
            }
        }

        internal static Dictionary<string, string> Neutral => GetTable(NeutralCultureName);

        private static void Discover()
        {
            string neutralName = BaseName + ResourceSuffix;
            string prefix = BaseName + ".";

            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (string.Equals(name, neutralName, StringComparison.Ordinal))
                {
                    resourceNames[NeutralCultureName] = name;
                    continue;
                }

                if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(ResourceSuffix, StringComparison.Ordinal))
                    continue;

                string cultureName = name.Substring(prefix.Length, name.Length - prefix.Length - ResourceSuffix.Length);
                CultureInfo culture = TryGetCulture(cultureName);
                if (culture == null)
                {
                    Debug.WriteLine($"Localization: ignoring {name}, '{cultureName}' is not a culture name.");
                    continue;
                }

                // English is the neutral file; a separate English file would only shadow it
                if (string.Equals(culture.Name, NeutralCultureName, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine($"Localization: ignoring {name}, English is the neutral file.");
                    continue;
                }

                resourceNames[culture.Name] = name;
            }

            if (!resourceNames.ContainsKey(NeutralCultureName))
                Debug.WriteLine($"Localization: the neutral text file {neutralName} is missing.");
        }

        internal static CultureInfo TryGetCulture(string cultureName)
        {
            if (string.IsNullOrEmpty(cultureName))
                return null;

            try
            {
                return CultureInfo.GetCultureInfo(cultureName);
            }
            catch (ArgumentException)
            {
                // CultureNotFoundException derives from ArgumentException
                return null;
            }
        }

        private static Dictionary<string, string> Load(string resourceName)
        {
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using (Stream stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                        return table;

                    using (var reader = new ResourceReader(stream))
                    {
                        IDictionaryEnumerator entries = reader.GetEnumerator();
                        while (entries.MoveNext())
                        {
                            if (entries.Key is string key && entries.Value is string value)
                                table[key] = value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Localization: could not read {resourceName}: {ex.Message}");
            }

            return table;
        }

        private static ReadOnlyCollection<LanguageInfo> BuildLanguageList()
        {
            var others = new List<string>();
            foreach (string cultureName in resourceNames.Keys)
            {
                if (!string.Equals(cultureName, NeutralCultureName, StringComparison.OrdinalIgnoreCase))
                    others.Add(cultureName);
            }

            others.Sort(StringComparer.OrdinalIgnoreCase);
            others.Insert(0, NeutralCultureName);

            var list = new List<LanguageInfo>();
            foreach (string cultureName in others)
                list.Add(new LanguageInfo(cultureName, GetDisplayName(cultureName)));

            return list.AsReadOnly();
        }

        private static string GetDisplayName(string cultureName)
        {
            Dictionary<string, string> table = GetTable(cultureName);
            if (table != null && table.TryGetValue(LanguageNameKey, out string name) && !string.IsNullOrEmpty(name))
                return name;

            CultureInfo culture = TryGetCulture(cultureName);
            return culture != null ? culture.NativeName : cultureName;
        }

        private static string CanonicalName(string cultureName)
        {
            foreach (string key in resourceNames.Keys)
            {
                if (string.Equals(key, cultureName, StringComparison.OrdinalIgnoreCase))
                    return key;
            }

            return cultureName;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            foreach (string item in list)
            {
                if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
