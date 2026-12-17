using Jellyfin.Plugin.AdaptiveBitrate.Configuration;

namespace Jellyfin.Plugin.AdaptiveBitrate.Stats;

/// <summary>One admission decision (applied, or "would apply" in observe-only / setup mode).</summary>
/// <param name="TsUtc">Time.</param>
/// <param name="DeviceClass">Device class.</param>
/// <param name="Client">Client app.</param>
/// <param name="DeviceName">Device name.</param>
/// <param name="UserName">User name.</param>
/// <param name="RemoteIp">Client address.</param>
/// <param name="DeviceId">Device id.</param>
/// <param name="UsedBps">Bandwidth used by other remote streams.</param>
/// <param name="RemainingBps">Shareable upload left before this stream (null when upload isn't configured).</param>
/// <param name="GrantBps">Grant.</param>
/// <param name="ClientRequestedBps">What the client asked for, if anything.</param>
/// <param name="CapBps">Value written to the request (min of grant and client request).</param>
/// <param name="Reason">Why (a <see cref="Policy.GrantReason"/> name).</param>
/// <param name="Contention">Upload was full.</param>
/// <param name="SlotPressure">Transcode limit reached.</param>
/// <param name="Enforced">False in observe-only / setup mode.</param>
/// <param name="Preempted">Streams stopped (or that would have been stopped).</param>
public sealed record AllocationDecision(
    DateTime TsUtc,
    string DeviceClass,
    string? Client,
    string? DeviceName,
    string? UserName,
    string RemoteIp,
    string DeviceId,
    long UsedBps,
    long? RemainingBps,
    long GrantBps,
    int? ClientRequestedBps,
    int CapBps,
    string Reason,
    bool Contention,
    bool SlotPressure,
    bool Enforced,
    int Preempted);

/// <summary>A stream that was stopped to make room.</summary>
/// <param name="TsUtc">Time.</param>
/// <param name="VictimDeviceId">Stopped device.</param>
/// <param name="VictimUser">Stopped user.</param>
/// <param name="VictimPriority">Stopped user's priority.</param>
/// <param name="FreedBps">Bandwidth freed.</param>
/// <param name="ForDeviceId">Device that got the room.</param>
/// <param name="ForUser">User that got the room.</param>
/// <param name="ForPriority">That user's priority.</param>
public sealed record PreemptionEvent(
    DateTime TsUtc,
    string VictimDeviceId,
    string? VictimUser,
    int VictimPriority,
    long FreedBps,
    string ForDeviceId,
    string? ForUser,
    int ForPriority);

/// <summary>A live remote stream as shown on the dashboard.</summary>
public sealed class StreamStats
{
    /// <summary>Gets the client app.</summary>
    public string? Client { get; init; }

    /// <summary>Gets the device name.</summary>
    public string? DeviceName { get; init; }

    /// <summary>Gets the device class.</summary>
    public string? DeviceClass { get; init; }

    /// <summary>Gets the user name.</summary>
    public string? UserName { get; init; }

    /// <summary>Gets the user's priority.</summary>
    public int Priority { get; init; }

    /// <summary>Gets the client address.</summary>
    public string? RemoteIp { get; init; }

    /// <summary>Gets the play method (DirectPlay / DirectStream / Transcode).</summary>
    public string? PlayMethod { get; init; }

    /// <summary>Gets a value indicating whether the stream is transcoding.</summary>
    public bool IsTranscode { get; init; }

    /// <summary>Gets the current bitrate.</summary>
    public long CurrentBps { get; init; }

    /// <summary>Gets the last grant for this device, if any.</summary>
    public long? GrantedBps { get; init; }

    /// <summary>Gets a value indicating whether the last grant was enforced (false = observe only).</summary>
    public bool? GrantEnforced { get; init; }

    /// <summary>Gets a value indicating whether the stream runs clearly above its grant (client likely ignores server limits).</summary>
    public bool ExceedsGrant { get; init; }

    /// <summary>Gets a value indicating whether playback is paused.</summary>
    public bool IsPaused { get; init; }

    /// <summary>Gets the item name.</summary>
    public string? ItemName { get; init; }

    /// <summary>Gets a value indicating whether playback appears stalled (buffering heuristic).</summary>
    public bool IsStalled { get; init; }
}

/// <summary>Response of <c>GET /AdaptiveBitrate/Stats</c>.</summary>
public sealed class StatsResponse
{
    /// <summary>Gets the effective mode name (<see cref="EnforcementMode"/>).</summary>
    public string Mode { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether the upload bandwidth is configured.</summary>
    public bool UploadConfigured { get; init; }

    /// <summary>Gets the configured upload bandwidth.</summary>
    public long UploadBps { get; init; }

    /// <summary>Gets the effective reserve percentage.</summary>
    public int ReservePercent { get; init; }

    /// <summary>Gets the shareable budget (upload minus reserve), 0 when not configured.</summary>
    public long BudgetBps { get; init; }

    /// <summary>Gets the bandwidth currently used by remote streams.</summary>
    public long UsedBps { get; init; }

    /// <summary>Gets the shareable budget left.</summary>
    public long RemainingBps { get; init; }

    /// <summary>Gets the highest remote usage seen since the server started.</summary>
    public long PeakUsedBps { get; init; }

    /// <summary>Gets when <see cref="PeakUsedBps"/> was seen.</summary>
    public DateTime? PeakUsedUtc { get; init; }

    /// <summary>Gets the number of active video re-encodes.</summary>
    public int ActiveTranscodes { get; init; }

    /// <summary>Gets the transcode limit (0 = unlimited).</summary>
    public int MaxConcurrentTranscodes { get; init; }

    /// <summary>Gets a value indicating whether preemption is enabled.</summary>
    public bool PreemptionEnabled { get; init; }

    /// <summary>Gets a value indicating whether telemetry is enabled.</summary>
    public bool TelemetryEnabled { get; init; }

    /// <summary>Gets configuration problems.</summary>
    public IReadOnlyList<ConfigurationIssue> Issues { get; init; } = [];

    /// <summary>Gets the number of internal failures since start (playback continued each time).</summary>
    public int FailureCount { get; init; }

    /// <summary>Gets the most recent failure message.</summary>
    public string? LastFailure { get; init; }

    /// <summary>Gets when the most recent failure happened.</summary>
    public DateTime? LastFailureUtc { get; init; }

    /// <summary>Gets when an X-Forwarded-For header from an untrusted LAN peer was last seen.</summary>
    public DateTime? UntrustedProxySeenUtc { get; init; }

    /// <summary>Gets the untrusted peer address.</summary>
    public string? UntrustedProxyAddress { get; init; }

    /// <summary>Gets the number of remote PlaybackInfo requests since start.</summary>
    public long RemoteRequests { get; init; }

    /// <summary>Gets the number of local (untouched) PlaybackInfo requests since start.</summary>
    public long LocalRequests { get; init; }

    /// <summary>Gets when statistics collection started.</summary>
    public DateTime SinceUtc { get; init; }

    /// <summary>Gets the live remote streams.</summary>
    public IReadOnlyList<StreamStats> Streams { get; init; } = [];

    /// <summary>Gets recent decisions, oldest first.</summary>
    public IReadOnlyList<AllocationDecision> RecentDecisions { get; init; } = [];

    /// <summary>Gets recent preemptions, oldest first.</summary>
    public IReadOnlyList<PreemptionEvent> RecentPreemptions { get; init; } = [];

    /// <summary>Gets the number of buffering incidents since start (heuristic).</summary>
    public int BufferingIncidents { get; init; }
}
