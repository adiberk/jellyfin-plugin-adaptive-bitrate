using System.Collections.Concurrent;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Preemption;

/// <summary>
/// Executes one-shot preemption: stops a lower-priority session so a higher-priority stream can get room.
/// A "stop" is the only real reclaim Jellyfin offers (no invisible in-place shrink), so this is deliberately
/// last-resort, rate-limited per device, and only ever invoked when preemption is enabled in config.
/// </summary>
public sealed class PreemptionService
{
    private readonly ISessionManager _sessionManager;
    private readonly StatsService _stats;
    private readonly ILogger<PreemptionService> _logger;
    private readonly ConcurrentDictionary<string, DateTime> _lastPreemptUtc = new(StringComparer.OrdinalIgnoreCase);

    public PreemptionService(ISessionManager sessionManager, StatsService stats, ILogger<PreemptionService> logger)
    {
        _sessionManager = sessionManager;
        _stats = stats;
        _logger = logger;
    }

    public bool InCooldown(string deviceId, int cooldownSeconds)
        => _lastPreemptUtc.TryGetValue(deviceId, out DateTime last)
            && (DateTime.UtcNow - last).TotalSeconds < cooldownSeconds;

    /// <summary>Stop each victim. Returns the victims actually acted on (cooldown-skipped ones are dropped).</summary>
    public IReadOnlyList<PreemptionTarget> Preempt(
        IReadOnlyList<PreemptionTarget> victims,
        int cooldownSeconds,
        string forDeviceId,
        string? forUser,
        int forPriority)
    {
        var acted = new List<PreemptionTarget>();

        foreach (PreemptionTarget victim in victims)
        {
            if (InCooldown(victim.DeviceId, cooldownSeconds))
            {
                _logger.LogInformation("AdaptiveBitrate: skip preempting {DeviceId} (cooldown)", victim.DeviceId);
                continue;
            }

            try
            {
                _ = _sessionManager.SendPlaystateCommand(
                    null,
                    victim.SessionId,
                    new PlaystateRequest { Command = PlaystateCommand.Stop },
                    CancellationToken.None);

                _lastPreemptUtc[victim.DeviceId] = DateTime.UtcNow;
                acted.Add(victim);

                _stats.RecordPreemption(new PreemptionEvent(
                    DateTime.UtcNow,
                    victim.DeviceId,
                    victim.UserName,
                    victim.Priority,
                    victim.FreedBps,
                    forDeviceId,
                    forUser,
                    forPriority));

                _logger.LogInformation(
                    "AdaptiveBitrate: preempted {VictimUser}/{VictimDevice} (pri {VictimPri}) freeing {Freed} bps for {ForUser}/{ForDevice} (pri {ForPri})",
                    victim.UserName, victim.DeviceId, victim.Priority, victim.FreedBps, forUser, forDeviceId, forPriority);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AdaptiveBitrate: failed to preempt session {SessionId}", victim.SessionId);
            }
        }

        return acted;
    }
}
