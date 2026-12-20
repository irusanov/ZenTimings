using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ZenTimings.Helpers;
using ZenTimings.Localization;
using MessageBox = ZenTimings.Theming.MessageBox;
using MessageBoxButton = ZenTimings.Theming.MessageBoxButton;
using MessageBoxImage = ZenTimings.Theming.MessageBoxImage;
using MessageBoxResult = ZenTimings.Theming.MessageBoxResult;

namespace ZenTimings.Windows
{
    /// <summary>
    /// Lists the debug reports sent from this computer (the copies kept by <see cref="SentReportArchive"/>): reference
    /// ID, version, date and the description. The toolbar opens the selected report as text, in the app or its
    /// screenshot / folder, and deletes the selection (only the local copies). A summary strip under the list expands
    /// into the report's details.
    /// </summary>
    public partial class SentReportsWindow : ThemedWindow
    {
        private static readonly Geometry ChevronCollapsed = Geometry.Parse("M4,10 L8,6 L12,10");
        private static readonly Geometry ChevronExpanded = Geometry.Parse("M4,6 L8,10 L12,6");

        private int totalCount;

        public SentReportsWindow()
        {
            InitializeComponent();
            Reload();
        }

        private List<SentReportEntry> Selected
        {
            get
            {
                var list = new List<SentReportEntry>();
                foreach (object item in ReportsGrid.SelectedItems)
                {
                    var entry = item as SentReportEntry;
                    if (entry != null)
                        list.Add(entry);
                }

                return list;
            }
        }

        private SentReportEntry Single
        {
            get
            {
                List<SentReportEntry> selected = Selected;
                return selected.Count == 1 ? selected[0] : null;
            }
        }

        private void Reload()
        {
            List<SentReportEntry> entries;
            try
            {
                entries = SentReportArchive.List();
            }
            catch (Exception ex)
            {
                entries = new List<SentReportEntry>();
                ShowWarning(ex.Message);
            }

            totalCount = entries.Count;
            ReportsGrid.ItemsSource = entries;
            EmptyState.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateState();
        }

        // Toolbar, summary strip, details and the count follow the selection. Several selected reports only
        // leave Delete enabled.
        private void UpdateState()
        {
            List<SentReportEntry> selected = Selected;
            SentReportEntry single = selected.Count == 1 ? selected[0] : null;

            OpenButton.IsEnabled = single != null;
            OpenFolderButton.IsEnabled = single != null;
            ViewButton.IsEnabled = single != null && Owner is MainWindow;
            ScreenshotButton.IsEnabled = single != null && single.HasScreenshot;
            DeleteButton.IsEnabled = selected.Count > 0;
            DeleteButton.ToolTip = selected.Count > 1
                ? UiText.Get("DeleteReport") + " (" + selected.Count + ")"
                : UiText.Get("DeleteReport");

            CountText.Text = selected.Count == 0
                ? UiText.Format("SentReportsTotalSorted", totalCount)
                : UiText.Format("SentReportsSelectedOf", selected.Count, totalCount);

            ShowDetails(selected, single);
        }

        // The panel keeps its size and every label its place: with no single selection the values read "—"
        private void ShowDetails(List<SentReportEntry> selected, SentReportEntry single)
        {
            DescriptionLabel.Opacity = selected.Count > 0 ? 1 : 0.5;

            if (single != null)
            {
                DetailId.Text = single.Id;
                DetailVersion.Text = Dash(single.AppVersion);
                DetailReportSize.Text = single.ReportSize >= 0 ? FormatSize(single.ReportSize) : "—";
                DetailScreenshot.Text = single.HasScreenshot
                    ? UiText.Format("ScreenshotAttached", FormatSize(single.ScreenshotSize))
                    : "—";
                DetailScreenshot.Foreground = single.HasScreenshot
                    ? (Brush)FindResource("AccentTextColor")
                    : DetailVersion.Foreground;
                DetailEmail.Text = Dash(single.Email);
                DetailsText.Text = single.HasInfo
                    ? (string.IsNullOrEmpty(single.Description) ? "—" : single.Description)
                    : UiText.Get("SentReportNoDetails");
                return;
            }

            DetailId.Text = DetailVersion.Text = DetailReportSize.Text = DetailScreenshot.Text = DetailEmail.Text = "—";
            DetailScreenshot.Foreground = DetailVersion.Foreground;

            // Several reports: one line each, ID, date and the first line of the description
            var sb = new StringBuilder();
            foreach (SentReportEntry entry in selected)
                sb.AppendLine(entry.Id + "   " + entry.SentAt.ToString("yyyy-MM-dd") + "   " + entry.DescriptionLine);
            DetailsText.Text = sb.ToString().TrimEnd();
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return bytes + " B";
            return bytes < 1024 * 1024 ? (bytes / 1024) + " KB" : (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
        }

        private static string Dash(string text) => string.IsNullOrEmpty(text) ? "—" : text;

        private void DetailsToggle_Click(object sender, RoutedEventArgs e)
        {
            bool expand = DetailsPanel.Visibility != Visibility.Visible;
            DetailsPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            Chevron.Data = expand ? ChevronExpanded : ChevronCollapsed;
            DetailsToggle.ToolTip = UiText.Get(expand ? "HideDetails" : "ShowDetails");
        }

        private void ReportsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

        private void ReportsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Only a double click on a row, not on the header or the empty area
            var source = e.OriginalSource as DependencyObject;
            while (source != null && !(source is DataGridRow) && !(source is DataGridColumnHeader))
                source = VisualTreeHelper.GetParent(source);

            if (source is DataGridRow)
                OpenSelected();
        }

        private void ReportsGrid_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5)
            {
                e.Handled = true;
                Refresh();
            }
            else if (e.Key == Key.Delete && DeleteButton.IsEnabled)
            {
                e.Handled = true;
                DeleteSelected();
            }
            else if (e.Key == Key.Enter && OpenButton.IsEnabled)
            {
                e.Handled = true;
                OpenSelected();
            }
        }

        // Re-reads the archive and keeps the selected reports selected if they are still there
        private void RefreshButton_Click(object sender, RoutedEventArgs e) => Refresh();

        private void Refresh()
        {
            var ids = new HashSet<string>();
            foreach (var entry in Selected)
                ids.Add(entry.Folder);

            Reload();

            foreach (var item in ReportsGrid.Items)
            {
                var entry = item as SentReportEntry;
                if (entry != null && ids.Contains(entry.Folder))
                    ReportsGrid.SelectedItems.Add(item);
            }
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e) => OpenSelected();

        private void OpenSelected()
        {
            SentReportEntry entry = Single;
            if (entry == null)
                return;

            string file = Path.Combine(entry.Folder, SentReportArchive.ReportFileName);
            if (!File.Exists(file))
                file = Path.Combine(entry.Folder, SentReportArchive.InfoFileName);

            Launch(file, null);
        }

        // Opens the selected report in a read-only ZenTimings window, like Tools > Debug > Open debug report does
        private void ViewButton_Click(object sender, RoutedEventArgs e)
        {
            SentReportEntry entry = Single;
            var main = Owner as MainWindow;
            if (entry == null || main == null)
                return;

            string file = Path.Combine(entry.Folder, SentReportArchive.ReportFileName);
            if (!File.Exists(file))
            {
                ShowWarning(file);
                return;
            }

            main.OpenDebugReportFile(file);
        }

        private void ScreenshotButton_Click(object sender, RoutedEventArgs e)
        {
            SentReportEntry entry = Single;
            if (entry != null)
                Launch(Path.Combine(entry.Folder, SentReportArchive.ScreenshotFileName), null);
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            SentReportEntry entry = Single;
            if (entry != null)
                Launch("explorer.exe", "\"" + entry.Folder + "\"");
        }

        private void Launch(string target, string arguments)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target, arguments ?? "") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowWarning(ex.Message);
            }
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e) => DeleteSelected();

        private void DeleteSelected()
        {
            List<SentReportEntry> selected = Selected;
            if (selected.Count == 0)
                return;

            string question = selected.Count == 1
                ? UiText.Format("SentReportsDeleteConfirm", selected[0].Id)
                : UiText.Format("SentReportsDeleteConfirmMany", selected.Count);

            if (MessageBox.Show(this, question, UiText.Get("SentReports"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            string error = null;
            foreach (SentReportEntry entry in selected)
            {
                try
                {
                    SentReportArchive.Delete(entry);
                }
                catch (Exception ex)
                {
                    error = error ?? ex.Message;
                }
            }

            Reload();

            if (error != null)
                ShowWarning(error);
        }

        private void ShowWarning(string message)
        {
            MessageBox.Show(this, UiText.Format("SentReportsActionFailed", message), UiText.Get("SentReports"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
