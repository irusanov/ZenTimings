using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using ZenTimings.Localization;

namespace ZenTimings.Windows
{
    /// <summary>
    /// Interaction logic for Changelog.xaml
    /// </summary>
    public partial class Changelog : ThemedWindow
    {
        /// <summary>The folder, under the app folder, with Changelog.txt and its translations.</summary>
        internal const string FolderName = "Changelog";
        internal const string FileName = "Changelog.txt";

        /// <summary>Full path of the English changelog.</summary>
        internal static string FilePath => Path.Combine(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FolderName), FileName);

        public Changelog()
        {
            InitializeComponent();

            this.DataContext = new
            {
#if BETA
                Version = UiText.Format("BetaVersionNumber", Version),
#else
                Version = UiText.Format("VersionNumber", Version),
#endif
                Items = LoadItems(),
            };
        }

        private string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString().Replace(".0.0", "") ?? string.Empty;

        /// <summary>
        /// The entries of the newest section of the changelog in the Changelog folder. A translated file
        /// (Changelog.de.txt, Changelog.zh-Hans.txt) is used when there is one for the language in use.
        /// </summary>
        private static List<string> LoadItems()
        {
            string dir = Path.GetDirectoryName(FilePath);
            string path = FindFile(dir, UiText.CurrentCulture);

            try
            {
                if (path == null)
                    return new List<string> { UiText.Format("ChangelogNotFound", FilePath) };

                return ReadLatestSection(File.ReadAllLines(path));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new List<string> { UiText.Format("OpenChangelogFailed", ex.Message) };
            }
        }

        /// <summary>The file for the culture or one of its parents, else the English file, else null.</summary>
        private static string FindFile(string dir, CultureInfo culture)
        {
            for (CultureInfo c = culture; c != null && !string.IsNullOrEmpty(c.Name); c = c.Parent)
            {
                string localized = Path.Combine(dir, Path.GetFileNameWithoutExtension(FileName) + "." + c.Name + Path.GetExtension(FileName));
                if (File.Exists(localized))
                    return localized;
            }

            string english = Path.Combine(dir, FileName);
            return File.Exists(english) ? english : null;
        }

        /// <summary>
        /// The entries under the first "# version" heading, up to the next heading. A leading "-" or "*" is removed and
        /// empty lines are skipped.
        /// </summary>
        internal static List<string> ReadLatestSection(IEnumerable<string> lines)
        {
            var items = new List<string>();
            bool inSection = false;

            foreach (string raw in lines)
            {
                string line = raw.Trim();

                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    if (inSection)
                        break;
                    inSection = true;
                    continue;
                }

                if (!inSection)
                    continue;

                if (line.StartsWith("-", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
                    line = line.Substring(1).TrimStart();

                if (line.Length > 0)
                    items.Add(line);
            }

            return items;
        }

        private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri));
            e.Handled = true;
        }
    }
}
