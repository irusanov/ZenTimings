using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using ZenTimings.Export;

namespace ZenTimings
{
    public partial class MainWindow
    {
        private SnapshotPipe snapshotPipe;
        private string pipeInstance;
        private long pipeSequence;
        private bool hardwareRefreshAvailable;
        private bool guiRefreshRequested;
        private volatile LiveRequest pipeRequest;

        // Reconfiguration replaces the request. A refresh already in flight can publish only to its original request.
        private sealed class LiveRequest
        {
            public SnapshotSections Sections;
            public int IntervalMs;
            public volatile string Latest;
        }

        private void InitSnapshotPipe()
        {
            var args = Environment.GetCommandLineArgs();
            if (!args.Contains("--snapshot-pipe", StringComparer.OrdinalIgnoreCase))
                return;

            try
            {
                const string grant = "--snapshot-pipe-reader=";
                string reader = args.SingleOrDefault(a => a.StartsWith(grant, StringComparison.OrdinalIgnoreCase));
                var sid = reader == null ? null : new SecurityIdentifier(reader.Substring(grant.Length));
                if (sid != null && !sid.IsAccountSid())
                    throw new ArgumentException("Specify a user or group account SID for the snapshot pipe.");
                pipeInstance = Guid.NewGuid().ToString("D");
                snapshotPipe = new SnapshotPipe("ZenTimings.Snapshot." + Process.GetCurrentProcess().Id, sid,
                    HandleSnapshotRequest, () => Dispatcher.Invoke(() => ConfigurePipe(null)));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Could not open snapshot pipe: " + ex.Message);
            }
        }

        private static string PipeError(string reason)
        {
            return SnapshotWriter.ToJson(new SnapshotObject().Add("error", reason));
        }

        private string HandleSnapshotRequest(string command)
        {
            if (command == "LATEST")
                return pipeRequest?.Latest ?? PipeError(pipeRequest == null ? "configure_first" : "awaiting_refresh");

            return Dispatcher.Invoke(() =>
            {
                if (cleanedUp)
                    return PipeError("shutting_down");
                if (command == "TIMINGS")
                {
                    if (Interlocked.CompareExchange(ref isRefreshing, 1, 0) != 0)
                        return PipeError("busy");
                    try
                    {
                        return SnapshotWriter.ToJson(BuildPipeSnapshot(SnapshotSections.Timings, null,
                            PowerCfgTimer.IsEnabled, (int)PowerCfgTimer.Interval.TotalMilliseconds));
                    }
                    finally { Interlocked.Exchange(ref isRefreshing, 0); }
                }
                if (command == "RELEASE")
                {
                    ConfigurePipe(null);
                    return "{\"ok\":true}";
                }
                var parts = command.Split(' ');
                if (parts.Length != 3 || parts[0] != "CONFIGURE"
                    || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int interval)
                    || interval < LiveSnapshot.MinIntervalMs || interval > 60000)
                    return PipeError("invalid_request");

                SnapshotSections sections = SnapshotSections.None;
                foreach (string group in parts[2].Split(','))
                {
                    switch (group)
                    {
                        case "dimm": sections |= SnapshotSections.DimmTelemetry; break;
                        case "power_table": sections |= SnapshotSections.PowerTable; break;
                        case "sensors": sections |= SnapshotSections.Sensors; break;
                        default: return PipeError("invalid_group");
                    }
                }
                if (!hardwareRefreshAvailable)
                    return PipeError("advanced_mode_required");
                ConfigurePipe(new LiveRequest { Sections = sections, IntervalMs = interval });
                return SnapshotWriter.ToJson(new SnapshotObject().Add("interval_ms", (int)PowerCfgTimer.Interval.TotalMilliseconds)
                    .Add("instance_id", pipeInstance));
            });
        }

        private void ConfigurePipe(LiveRequest request)
        {
            pipeRequest = request;
            if (!cleanedUp)
                ApplyRefreshTimer();
        }

        private void SetGuiRefresh(bool enabled)
        {
            guiRefreshRequested = enabled;
            ApplyRefreshTimer();
        }

        private void ApplyRefreshTimer()
        {
            var request = pipeRequest;
            int interval = settings.AutoRefreshInterval;
            if (request != null)
                interval = guiRefreshRequested ? Math.Min(interval, request.IntervalMs) : request.IntervalMs;
            PowerCfgTimer.Interval = TimeSpan.FromMilliseconds(interval);
            PowerCfgTimer.IsEnabled = !cleanedUp && (request != null || guiRefreshRequested);
        }

        private SnapshotObject BuildPipeSnapshot(SnapshotSections sections, DateTime? completed, bool live, int interval)
        {
            var source = GetSnapshotSource(live);
            source.LastRefreshUtc = completed;
            source.RefreshIntervalMs = interval;
            return CoreOptionsScope.Run(false, () => SnapshotBuilder.Build(source,
                new SnapshotOptions { Sections = sections, IncludeLegend = false, IncludeSerialNumbers = false }));
        }

        // Called once at the end of a successful hardware pass, while the refresh still owns its slot.
        private void PublishPipeRefresh(LiveRequest request, int interval)
        {
            if (pipeInstance == null)
                return;
            var completed = DateTimeOffset.UtcNow;
            long sequence = ++pipeSequence;
            if (request == null || request != pipeRequest)
                return;
            try
            {
                var snapshot = BuildPipeSnapshot(request.Sections, completed.UtcDateTime, true, interval);
                var refresh = new SnapshotObject().Add("instance_id", pipeInstance).Add("sequence", sequence)
                    .Add("completed_at_unix_ms", completed.ToUnixTimeMilliseconds());
                request.Latest = SnapshotWriter.ToJson(new SnapshotObject().Add("refresh", refresh)
                    .Add("interval_ms", interval).Add("snapshot", snapshot));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Could not publish snapshot: " + ex.Message);
            }
        }
    }
}
