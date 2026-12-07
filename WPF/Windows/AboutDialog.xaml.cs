using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using ZenTimings.Helpers;
using ZenTimings.Localization;

namespace ZenTimings.Windows
{
    /// <summary>
    /// Interaction logic for AboutDialog.xaml
    /// </summary>
    public partial class AboutDialog : ThemedWindow
    {
        private static Updater updater => (Application.Current as App)?.updater;
        private DispatcherTimer notificationTimer;
        private bool checkingUpdate;

        public AboutDialog()
        {
            var AssemblyTitle = ((AssemblyTitleAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyTitleAttribute), false)).Title;

            var AssemblyProduct = ((AssemblyProductAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyProductAttribute), false)).Product;

            var AssemblyVersion = ((AssemblyFileVersionAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyFileVersionAttribute), false)).Version;

            // Author
            var AssemblyDescription = ((AssemblyDescriptionAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyDescriptionAttribute), false)).Description;

            var AssemblyCopyright = ((AssemblyCopyrightAttribute)Attribute.GetCustomAttribute(
                Assembly.GetExecutingAssembly(),
                typeof(AssemblyCopyrightAttribute), false)).Copyright;

            var AssemblyInformationalVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion ?? UiText.Get("Unknown");


            InitializeComponent();

            //this.Title = string.Format("About {0}", AssemblyTitle);
            this.labelProductName.Content = AssemblyProduct;
            this.labelVersion.Text = UiText.Format("VersionNumber", AssemblyInformationalVersion);
            this.labelCopyright.Text = UiText.Format("Copyright", AssemblyCopyright);
            this.labelCompanyName.Text = UiText.Format("Author", AssemblyDescription);

            BuildCodeSigningCredit();

            // List of all modules, there might be more DLL files in the directory
            string[] files =
            {
                "inpoutx64.dll",
                //"WinIo32.dll",
                "ZenStates-Core.dll",
            };
            var appModules = new List<KeyValuePair<string, string>>();

            foreach (var file in files)
            {
                var version = UiText.Get("Missing");

                try
                {
                    FileVersionInfo fileVersionInfo = FileVersionInfo.GetVersionInfo(file);
                    version = fileVersionInfo.FileVersion.Replace(", ", ".");
                }
                catch (Exception)
                {
                    // Do Nothing 
                }

                appModules.Add(new KeyValuePair<string, string>(file.Replace(".dll", ""), version));
            }

            appModules.Add(new KeyValuePair<string, string>("PawnIO", DriverHelper.Version.ToString()));

            Modules.ItemsSource = appModules;
            if (updater != null)
            {
                updater.UpdateCheckCompleteEvent += Updater_UpdateCheckCompleteEvent;
                Closed += (s, e) => updater.UpdateCheckCompleteEvent -= Updater_UpdateCheckCompleteEvent;
            }
        }

        // The localized sentence contains {0} for SignPath.io and {1} for SignPath Foundation,
        // so translations can reorder them; each placeholder becomes a hyperlink.
        private void BuildCodeSigningCredit()
        {
            labelCodeSigning.Inlines.Clear();

            foreach (var part in Regex.Split(UiText.Get("CodeSigningCredit"), @"(\{[01]\})"))
            {
                if (part == "{0}" || part == "{1}")
                {
                    var isSite = part == "{0}";
                    var link = new Hyperlink(new Run(isSite ? "SignPath.io" : "SignPath Foundation"))
                    {
                        NavigateUri = new Uri(isSite ? "https://signpath.io" : "https://signpath.org")
                    };
                    link.RequestNavigate += Hyperlink_RequestNavigate;
                    labelCodeSigning.Inlines.Add(link);
                }
                else if (part.Length > 0)
                {
                    labelCodeSigning.Inlines.Add(new Run(part));
                }
            }
        }

        private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri));
            e.Handled = true;
        }

        private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (updater == null || checkingUpdate)
                return;

            // The server may take seconds to answer or time out. The check runs in the background meanwhile, with
            // the button showing it and keeping its width.
            checkingUpdate = true;
            object content = CheckUpdateBtn.Content;
            CheckUpdateBtn.MinWidth = CheckUpdateBtn.ActualWidth;
            CheckUpdateBtn.Content = UiText.Get("Checking");
            CheckUpdateBtn.IsEnabled = false;

            try
            {
                await updater.CheckForUpdateAsync();
            }
            finally
            {
                CheckUpdateBtn.Content = content;
                CheckUpdateBtn.IsEnabled = true;
                checkingUpdate = false;
            }
        }

        private void Updater_UpdateCheckCompleteEvent(object sender, EventArgs e)
        {
            if (notificationTimer != null)
            {
                if (notificationTimer.IsEnabled) notificationTimer.Stop();
            }

            notificationTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(6000)
            };

            notificationTimer.Tick += new EventHandler((s, x) =>
            {
                notificationTimer.Stop();
                aboutWindowPopup.IsOpen = false;
            });

            notificationTimer.Start();

            aboutWindowPopup.Width = AboutWindowContent.ActualWidth;
            aboutWindowPopup.IsOpen = true;
        }

        private void AboutWindowPopup_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            aboutWindowPopup.IsOpen = false;
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}
