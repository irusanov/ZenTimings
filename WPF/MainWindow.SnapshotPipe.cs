using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using ZenTimings.Export;
using ZenTimings.Localization;

namespace ZenTimings
{
    public partial class MainWindow
    {
        private SnapshotPipe snapshotPipe;
        private int pipeGeneration;
        private volatile string pipeInstance;
        private long pipeSequence;
        private volatile CompletedReadings lastPipeReadings;
        private volatile LiveRequest pipeRequest;

        // Every object in this snapshot tree is detached from the hardware and read-only after publication.
        private sealed class CompletedReadings
        {
            private readonly SnapshotObject snapshot;
            private readonly int interval;
            public string Instance { get; }
            public SnapshotObject Refresh { get; }

            public CompletedReadings(SnapshotObject snapshot, string instance, long sequence, DateTimeOffset completed, int interval)
            {
                this.snapshot = snapshot;
                Instance = instance;
                this.interval = interval;
                Refresh = new SnapshotObject().Add("instance_id", instance).Add("sequence", sequence)
                    .Add("completed_at_unix_ms", completed.ToUnixTimeMilliseconds());
            }

            public string Serialize(SnapshotSections sections)
            {
                var selected = SnapshotBuilder.SelectLiveSections(snapshot, sections);
                return SerializeReadings(selected, Refresh, interval);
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

        private void SetSnapshotPipeEnabled(bool enabled, bool interactive = false)
        {
            if (enabled == (snapshotPipe != null))
                return;

            int generation = Interlocked.Increment(ref pipeGeneration);
            if (!enabled)
            {
                snapshotPipe.Dispose();
                snapshotPipe = null;
                pipeInstance = null;
                lastPipeReadings = null;
                ConfigurePipe(null);
                return;
            }

            try
            {
                var args = Environment.GetCommandLineArgs();
                const string grant = "--snapshot-pipe-reader=";
                string reader = args.SingleOrDefault(a => a.StartsWith(grant, StringComparison.OrdinalIgnoreCase));
                var sid = reader == null ? null : new SecurityIdentifier(reader.Substring(grant.Length));
                if (sid != null && !sid.IsAccountSid())
                    throw new ArgumentException("Specify a user or group account SID for the snapshot pipe.");
                pipeInstance = Guid.NewGuid().ToString("D");
                snapshotPipe = new SnapshotPipe("ZenTimings.Snapshot." + Process.GetCurrentProcess().Id, sid,
                    command => HandleSnapshotRequest(command, generation), () => Dispatcher.Invoke(() =>
                    {
                        if (generation == pipeGeneration)
                            ConfigurePipe(null);
                    }));
            }
            catch (Exception ex)
            {
                pipeInstance = null;
                Debug.WriteLine("Could not open snapshot pipe: " + ex.Message);
                if (interactive)
                    HandleError(ex.Message, UiText.Get("LocalSnapshotPipe"), offerReport: false);
            }
        }

        private static string PipeError(string reason)
        {
            return SnapshotWriter.ToJson(new SnapshotObject().Add("error", reason));
        }

        private string HandleSnapshotRequest(string command, int generation)
        {
            var request = pipeRequest;
            if (generation != Volatile.Read(ref pipeGeneration))
                return PipeError("shutting_down");
            if (command == "LATEST")
                return request?.Latest ?? PipeError(request == null ? "configure_first" : "awaiting_refresh");
            if (command == "CAPABILITIES LIVE")
                return request?.Discover() ?? PipeError("configure_first");

            var parts = command.Split(' ');
            if (parts.Length == 2 && parts[0] == "PREVIEW")
            {
                if (!TryGetGroups(parts[1], out var previewSections))
                    return PipeError("invalid_group");
                var pass = lastPipeReadings;
                return pass != null && pass.Instance == pipeInstance ? pass.Serialize(previewSections) : PipeError("awaiting_refresh");
            }

            return Dispatcher.Invoke(() =>
            {
                if (cleanedUp || generation != pipeGeneration)
                    return PipeError("shutting_down");
                if (command == "TIMINGS")
                {
                    if (Interlocked.CompareExchange(ref isRefreshing, 1, 0) != 0)
                        return PipeError("busy");
                    try
                    {
                        var source = GetSnapshotSource();
                        // The GUI can create the controller object before the optional WMI table arrives.
                        if (BMC?.Table == null)
                            source.BiosMemConfig = null;
                        source.RefreshIntervalMs = (int)PowerCfgTimer.Interval.TotalMilliseconds;
                        return SnapshotWriter.ToJson(SnapshotBuilder.BuildShareableTimings(source));
                    }
                    catch (IncompleteTimingsException) { return PipeError("incomplete_timings"); }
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
            source.LastRefreshUtc = completed;
            source.RefreshIntervalMs = interval;
            return CoreOptionsScope.Run(false, () => SnapshotBuilder.Build(source,
                new SnapshotOptions { Sections = sections, IncludeLegend = false, IncludeSerialNumbers = false }));
        }

        // Called once at the end of a successful hardware pass, while the refresh still owns its slot.
        private void PublishPipeRefresh(LiveRequest request, int interval)
        {
            string instance = pipeInstance;
            if (instance == null)
                return;
            var completed = DateTimeOffset.UtcNow;
            long sequence = ++pipeSequence;
            try
            {
                var snapshot = BuildPipeSnapshot(SnapshotBuilder.LiveReadings, completed.UtcDateTime, true, interval);
                var pass = new CompletedReadings(snapshot, instance, sequence, completed, interval);
                lastPipeReadings = pass;
                if (request != null && request == pipeRequest)
                    request.Publish(SnapshotBuilder.SelectLiveSections(snapshot, request.Sections), pass.Refresh, sequence, interval);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Could not publish snapshot: " + ex.Message);
            }
        }
    }
}
