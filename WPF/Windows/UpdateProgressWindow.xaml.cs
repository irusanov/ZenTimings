using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using ZenTimings.Localization;

namespace ZenTimings.Windows
{
    public partial class UpdateProgressWindow : ThemedWindow
    {
        public bool IsCancelled { get; private set; }

        // Set when the updater itself closes the window (success or error);
        // any other close (title-bar X, Alt+F4, Cancel button) is a cancellation.
        private bool closingFromUpdater;
        private bool isClosed;

        public UpdateProgressWindow()
        {
            InitializeComponent();
        }

        // Called from the download's progress events, which already run on the UI thread. Dispatcher.Invoke at a
        // priority below Send would queue the call and wait in a nested message loop even on the UI thread; that loop
        // runs the next queued progress event, which nests again, and a burst of events (a fast or local download)
        // overflows the stack. On the UI thread the action runs directly.
        private void RunOnUiThread(Action action)
        {
            if (Dispatcher.CheckAccess())
                action();
            else
                Dispatcher.Invoke(DispatcherPriority.Render, action);
        }

        public void SetStatus(string status)
        {
            RunOnUiThread(() =>
            {
                StatusText.Text = status;
            });
        }

        public void SetProgress(int percent, string detail = null)
        {
            RunOnUiThread(() =>
            {
                if (percent < 0)
                {
                    ProgressBar.IsIndeterminate = true;
                }
                else
                {
                    ProgressBar.IsIndeterminate = false;
                    ProgressBar.Value = percent;
                }

                if (detail != null)
                    ProgressDetail.Text = detail;
            });
        }

        public void SetIndeterminate(string status)
        {
            RunOnUiThread(() =>
            {
                StatusText.Text = status;
                ProgressBar.IsIndeterminate = true;
                ProgressDetail.Text = "";
            });
        }

        public void EnableClose()
        {
            RunOnUiThread(() =>
            {
                CancelButton.Content = UiText.Get("Close");
            });
        }

        /// <summary>
        /// Closes the window without marking the update as cancelled.
        /// Safe to call when the window has already been closed.
        /// </summary>
        internal void CloseFromUpdater()
        {
            if (isClosed)
                return;

            closingFromUpdater = true;
            try
            {
                Close();
            }
            catch (InvalidOperationException)
            {
                // Window is already closing
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!closingFromUpdater)
                IsCancelled = true;

            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            isClosed = true;
            base.OnClosed(e);
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            IsCancelled = true;
            Close();
        }
    }
}
