using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Headroom;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Telemetry;

/// <summary>Fields of one "decision" telemetry event.</summary>
/// <param name="User">User name.</param>
/// <param name="DeviceId">Device id.</param>
/// <param name="DeviceClass">Device class.</param>
/// <param name="Priority">User priority.</param>
/// <param name="BudgetBps">Shareable budget (0 when not configured).</param>
/// <param name="UsedBps">Used by other streams.</param>
/// <param name="RemainingBps">Remaining before this stream.</param>
/// <param name="GrantBps">Grant.</param>
/// <param name="CapBps">Value written to the request.</param>
/// <param name="Reason">Grant reason.</param>
/// <param name="Contention">Upload full.</param>
/// <param name="SlotPressure">Transcode limit reached.</param>
/// <param name="ActiveTranscodes">Active re-encodes.</param>
/// <param name="Preempted">Streams stopped (or that would be).</param>
/// <param name="Enforced">False in observe-only / setup mode.</param>
public sealed record DecisionTelemetry(
    string? User,
    string DeviceId,
    string DeviceClass,
    int Priority,
    long BudgetBps,
    long UsedBps,
    long RemainingBps,
    long GrantBps,
    int CapBps,
    string Reason,
    bool Contention,
    bool SlotPressure,
    int ActiveTranscodes,
    int Preempted,
    bool Enforced);

/// <summary>
/// Persistent "flight recorder": appends JSONL events to daily files that survive restarts, so the plugin's
/// behavior can be analyzed over time — including the silent failures (a client ignoring our cap, a floored
/// stream that stalled). Everything here is best-effort: any failure is swallowed so telemetry never affects
/// playback. Gated by config (EnableTelemetry); daily files older than the retention window are pruned.
/// </summary>
public sealed class FlightRecorder : IDisposable
{
    private readonly IAdaptiveBitrateConfig _config;
    private readonly HeadroomCalculator _headroom;
    private readonly StatsService _stats;
    private readonly StreamHealthEvaluator _streamHealth;
    private readonly ILogger<FlightRecorder> _logger;
    private readonly string _dir;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _fileGate = new();
    private readonly Timer _snapshotTimer;
    private DateTime _lastPruneUtc = DateTime.MinValue;

    /// <summary>Initializes a new instance of the <see cref="FlightRecorder"/> class.</summary>
    /// <param name="paths">Server paths (files go under the data directory).</param>
    /// <param name="config">Config accessor.</param>
    /// <param name="headroom">Live remote streams.</param>
    /// <param name="stats">Dashboard statistics (fed with periodic usage samples).</param>
    /// <param name="streamHealth">Grant compliance evaluator.</param>
    /// <param name="logger">Logger.</param>
    public FlightRecorder(
        IApplicationPaths paths,
        IAdaptiveBitrateConfig config,
        HeadroomCalculator headroom,
        StatsService stats,
        StreamHealthEvaluator streamHealth,
        ILogger<FlightRecorder> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _config = config;
        _headroom = headroom;
        _stats = stats;
        _streamHealth = streamHealth;
        _logger = logger;
        _dir = Path.Combine(paths.DataPath, "adaptive-bitrate");

        Prune();

        // Periodic sample: feeds the dashboard's peak-usage figure, and (if enabled) a telemetry snapshot.
        _snapshotTimer = new Timer(_ => SafeSnapshot(), null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }

    /// <summary>Directory the daily files are written to.</summary>
    public string DataDirectory => _dir;

    /// <summary>Record a decision (no-op unless telemetry is enabled).</summary>
    /// <param name="decision">Decision fields.</param>
    public void RecordDecision(DecisionTelemetry decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!_config.Current.EnableTelemetry)
        {
            return;
        }

        WriteEvent(new JsonObject
        {
            ["type"] = "decision",
            ["user"] = decision.User,
            ["deviceId"] = decision.DeviceId,
            ["deviceClass"] = decision.DeviceClass,
            ["priority"] = decision.Priority,
            ["budgetBps"] = decision.BudgetBps,
            ["usedBps"] = decision.UsedBps,
            ["remainingBps"] = decision.RemainingBps,
            ["grantBps"] = decision.GrantBps,
            ["capBps"] = decision.CapBps,
            ["reason"] = decision.Reason,
            ["contention"] = decision.Contention,
            ["slotPressure"] = decision.SlotPressure,
            ["activeTranscodes"] = decision.ActiveTranscodes,
            ["preempted"] = decision.Preempted,
            ["enforced"] = decision.Enforced,
        });
    }

    /// <summary>Record executed preemptions (no-op unless telemetry is enabled).</summary>
    /// <param name="victims">Stopped streams.</param>
    /// <param name="forDeviceId">Device that got the room.</param>
    /// <param name="forUser">User that got the room.</param>
    /// <param name="forPriority">That user's priority.</param>
    public void RecordPreemption(IReadOnlyList<PreemptionTarget> victims, string forDeviceId, string? forUser, int forPriority)
    {
        if (!_config.Current.EnableTelemetry)
        {
            return;
        }

        foreach (PreemptionTarget v in victims)
        {
            WriteEvent(new JsonObject
            {
                ["type"] = "preemption",
                ["victimDeviceId"] = v.DeviceId,
                ["victimUser"] = v.UserName,
                ["victimPriority"] = v.Priority,
                ["freedBps"] = v.FreedBps,
                ["forDeviceId"] = forDeviceId,
                ["forUser"] = forUser,
                ["forPriority"] = forPriority,
            });
        }
    }

    /// <summary>Fire-and-forget: after a delay, compare what the session is actually doing to what we granted.</summary>
    /// <param name="deviceId">Device id.</param>
    /// <param name="user">User name.</param>
    /// <param name="grantBps">Grant to compare against.</param>
    /// <param name="enforced">Whether the grant was actually applied.</param>
    public void ScheduleReconcile(string deviceId, string? user, long grantBps, bool enforced)
    {
        if (!_config.Current.EnableTelemetry || string.IsNullOrEmpty(deviceId))
        {
            return;
        }

        int delay = Math.Max(2, _config.Current.TelemetryReconcileDelaySeconds);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delay)).ConfigureAwait(false);
                ReconcileNow(deviceId, user, grantBps, enforced);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "AdaptiveBitrate: reconcile task failed for {DeviceId}", deviceId);
            }
        });
    }

    private void ReconcileNow(string deviceId, string? user, long grantBps, bool enforced)
    {
        RemoteStreamSnapshot? match = null;
        foreach (RemoteStreamSnapshot s in _headroom.GetActiveRemoteStreams())
        {
            if (string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                match = s;
                break;
            }
        }

        if (match is null)
        {
            WriteEvent(new JsonObject
            {
                ["type"] = "reconcile",
                ["deviceId"] = deviceId,
                ["user"] = user,
                ["grantBps"] = grantBps,
                ["enforced"] = enforced,
                ["found"] = false,
            });
            return;
        }

        long actual = match.CurrentBps;
        bool obeyed = !_streamHealth.ExceedsGrant(actual, grantBps);
        bool overBudgetDirect = !match.IsTranscode && !obeyed;

        WriteEvent(new JsonObject
        {
            ["type"] = "reconcile",
            ["deviceId"] = deviceId,
            ["user"] = match.UserName ?? user,
            ["client"] = match.Client,
            ["grantBps"] = grantBps,
            ["actualBps"] = actual,
            ["sourceBps"] = match.SourceBps,
            ["playMethod"] = match.PlayMethod,
            ["isTranscode"] = match.IsTranscode,
            ["isPaused"] = match.IsPaused,
            ["enforced"] = enforced,
            ["obeyed"] = obeyed,
            ["overBudgetDirect"] = overBudgetDirect,
            ["found"] = true,
        });
    }

    private void SafeSnapshot()
    {
        try
        {
            IReadOnlyList<RemoteStreamSnapshot> streams = _headroom.GetActiveRemoteStreams();
            long used = 0;
            int transcodes = 0;
            foreach (RemoteStreamSnapshot s in streams)
            {
                used += s.CurrentBps;
                if (s.IsTranscode)
                {
                    transcodes++;
                }
            }

            _stats.ObserveUsage(used);

            PluginConfiguration cfg = _config.Current;
            if (!cfg.EnableTelemetry || streams.Count == 0)
            {
                MaybePrune();
                return; // telemetry off, or idle: don't spam snapshots
            }

            WriteEvent(new JsonObject
            {
                ["type"] = "snapshot",
                ["budgetBps"] = cfg.IsUploadConfigured ? cfg.EffectiveBudgetBps : 0,
                ["usedBps"] = used,
                ["remainingBps"] = cfg.IsUploadConfigured ? cfg.EffectiveBudgetBps - used : 0,
                ["activeStreams"] = streams.Count,
                ["activeTranscodes"] = transcodes,
            });

            MaybePrune();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AdaptiveBitrate: snapshot failed");
        }
    }

    private void WriteEvent(JsonObject evt)
    {
        try
        {
            evt.Insert(0, "t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            string line = evt.ToJsonString() + "\n";
            string path = Path.Combine(_dir, "events-" + DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

            lock (_fileGate)
            {
                Directory.CreateDirectory(_dir);
                File.AppendAllText(path, line, Utf8NoBom);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AdaptiveBitrate: telemetry write failed");
        }
    }

    private void MaybePrune()
    {
        if ((DateTime.UtcNow - _lastPruneUtc).TotalHours >= 6)
        {
            Prune();
        }
    }

    private void Prune()
    {
        _lastPruneUtc = DateTime.UtcNow;
        try
        {
            int days = _config.Current.TelemetryRetentionDays;
            if (days <= 0 || !Directory.Exists(_dir))
            {
                return;
            }

            DateTime cutoff = DateTime.UtcNow.Date.AddDays(-days);
            foreach (string file in Directory.EnumerateFiles(_dir, "events-*.jsonl"))
            {
                string name = Path.GetFileNameWithoutExtension(file); // events-yyyy-MM-dd
                if (name.Length >= 10
                    && DateTime.TryParseExact(name[^10..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)
                    && day < cutoff)
                {
                    File.Delete(file);
                    _logger.LogInformation("AdaptiveBitrate: pruned old telemetry {File}", Path.GetFileName(file));
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AdaptiveBitrate: telemetry prune failed");
        }
    }

    /// <inheritdoc />
    public void Dispose() => _snapshotTimer.Dispose();
}
