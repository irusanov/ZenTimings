using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using ZenStates.Core.Hardware.DRAM;
using ZenTimings.Export;

namespace ZenTimings
{
    public partial class MainWindow
    {
        private SnapshotPipe snapshotPipe;
        private string pipeInstance;
        private long pipeSequence;
        private volatile CompletedReadings lastPipeReadings;
        private volatile LiveRequest pipeRequest;

        // Every object in this snapshot tree is detached from the hardware and read-only after publication.
        private sealed class CompletedReadings
        {
            private readonly SnapshotObject snapshot;
            private readonly SnapshotObject refresh;
            private readonly int interval;

            public CompletedReadings(SnapshotObject snapshot, SnapshotObject refresh, int interval)
            {
                this.snapshot = snapshot;
                this.refresh = refresh;
                this.interval = interval;
            }

            public string Serialize(SnapshotSections sections)
            {
                var selected = SnapshotBuilder.SelectLiveSections(snapshot, sections);
                return SerializeReadings(selected, refresh, interval);
            }
        }

        // Reconfiguration replaces the request. A refresh already in flight can publish only to its original request.
        private sealed class LiveRequest
        {
            public SnapshotSections Sections;
            public int IntervalMs;
            public volatile string Latest;

            private readonly object gate = new object();
            private SnapshotObject snapshot;
            private SnapshotObject refresh;
            private int effectiveInterval;
            private long sequence;
            private long? catalogRevision;

            public void Publish(SnapshotObject next, SnapshotObject stamp, long completedSequence, int interval)
            {
                lock (gate)
                {
                    Latest = SerializeReadings(next, stamp, interval, catalogRevision);
                    snapshot = next;
                    refresh = stamp;
                    effectiveInterval = interval;
                    sequence = completedSequence;
                }
            }

            public string Discover()
            {
                lock (gate)
                {
                    if (snapshot == null)
                        return PipeError("awaiting_refresh");
                    var channels = snapshot.TryGet("readings", out object node) && node is SnapshotObject readings
                        ? SnapshotBuilder.DescribeReadings(readings) : new List<object>();
                    string reply = SnapshotWriter.ToJson(new SnapshotObject().Add("schema", SnapshotBuilder.SchemaName)
                        .Add("schema_version", SnapshotBuilder.SchemaVersion).Add("refresh", refresh)
                        .Add("catalog_revision", sequence).Add("channels", channels));
                    if (catalogRevision != sequence)
                    {
                        Latest = SerializeReadings(snapshot, refresh, effectiveInterval, sequence);
                        catalogRevision = sequence;
                    }
                    return reply;
                }
            }
        }

        private static string SerializeReadings(SnapshotObject snapshot, SnapshotObject refresh, int interval, long? revision = null)
        {
            var envelope = new SnapshotObject().Add("refresh", refresh).Add("interval_ms", interval).Add("snapshot", snapshot);
            if (revision.HasValue)
                envelope.Add("catalog_revision", revision.Value);
            return SnapshotWriter.ToJson(envelope);
        }

        private void InitSnapshotPipe()
        {
            var args = Environment.GetCommandLineArgs();
            if (!App.SnapshotPipeEnabled)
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
                pipeInstance = null;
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
            if (command == "CAPABILITIES LIVE")
                return pipeRequest?.Discover() ?? PipeError("configure_first");

            var parts = command.Split(' ');
            if (parts.Length == 2 && parts[0] == "PREVIEW")
            {
                if (!TryGetGroups(parts[1], out var previewSections))
                    return PipeError("invalid_group");
                return lastPipeReadings?.Serialize(previewSections) ?? PipeError("awaiting_refresh");
            }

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
                        var timingSections = SnapshotBuilder.AppliedTimingsSections(cpu?.memoryConfig?.Type ?? MemType.UNKNOWN);
                        return SnapshotWriter.ToJson(BuildPipeSnapshot(timingSections, null,
                            PowerCfgTimer.IsEnabled, (int)PowerCfgTimer.Interval.TotalMilliseconds));
                    }
                    finally { Interlocked.Exchange(ref isRefreshing, 0); }
                }
                if (command == "RELEASE")
                {
                    ConfigurePipe(null);
                    return "{\"ok\":true}";
                }
                if (parts.Length != 3 || parts[0] != "CONFIGURE"
                    || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int interval)
                    || interval < LiveSnapshot.MinIntervalMs || interval > 60000)
                    return PipeError("invalid_request");

                if (!TryGetGroups(parts[2], out var sections))
                    return PipeError("invalid_group");
                if (!hardwareRefreshAvailable)
                    return PipeError("advanced_mode_required");
                ConfigurePipe(new LiveRequest { Sections = sections, IntervalMs = interval });
                return SnapshotWriter.ToJson(new SnapshotObject().Add("interval_ms", (int)PowerCfgTimer.Interval.TotalMilliseconds)
                    .Add("instance_id", pipeInstance).Add("capabilities_live", true));
            });
        }

        private static bool TryGetGroups(string names, out SnapshotSections sections)
        {
            sections = SnapshotSections.None;
            foreach (string group in names.Split(','))
            {
                var section = SnapshotBuilder.LiveGroup(group);
                if (section == SnapshotSections.None)
                    return false;
                sections |= section;
            }
            return true;
        }

        private void ConfigurePipe(LiveRequest request)
        {
            if (pipeRequest == request)
                return;
            pipeRequest = request;
            if (!cleanedUp)
                ApplyRefreshTimer();
        }

        private SnapshotObject BuildPipeSnapshot(SnapshotSections sections, DateTime? completed, bool live, int interval)
        {
            var source = GetSnapshotSource(live);
            // A controller object can exist before the optional WMI table has loaded.
            if ((sections & SnapshotSections.BiosController) != 0 && BMC?.Table == null)
                source.BiosMemConfig = null;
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
            try
            {
                var snapshot = BuildPipeSnapshot(SnapshotBuilder.LiveReadings, completed.UtcDateTime, true, interval);
                var refresh = new SnapshotObject().Add("instance_id", pipeInstance).Add("sequence", sequence)
                    .Add("completed_at_unix_ms", completed.ToUnixTimeMilliseconds());
                lastPipeReadings = new CompletedReadings(snapshot, refresh, interval);
                if (request != null && request == pipeRequest)
                    request.Publish(SnapshotBuilder.SelectLiveSections(snapshot, request.Sections), refresh, sequence, interval);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Could not publish snapshot: " + ex.Message);
            }
        }
    }
}
