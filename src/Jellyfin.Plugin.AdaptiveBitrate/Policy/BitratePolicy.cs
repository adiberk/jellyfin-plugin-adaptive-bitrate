using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;

namespace Jellyfin.Plugin.AdaptiveBitrate.Policy;

/// <summary>Why a stream got the grant it got (shown on the dashboard).</summary>
public enum GrantReason
{
    /// <summary>Plenty of room: the device type's maximum applies.</summary>
    DeviceMaximum = 0,

    /// <summary>Limited by what's left of the shared upload.</summary>
    SharedUpload = 1,

    /// <summary>Upload is full: admitted at the device type's minimum.</summary>
    MinimumGuaranteed = 2,

    /// <summary>Jellyfin's own server or per-user remote limit is lower than ours.</summary>
    JellyfinLimit = 3,
}

/// <summary>One active remote stream, as seen by the allocator (everyone except the incoming request).</summary>
/// <param name="SessionId">Jellyfin session id.</param>
/// <param name="DeviceId">Device id.</param>
/// <param name="UserName">User name, if known.</param>
/// <param name="Priority">User priority.</param>
/// <param name="DeviceClass">Device class.</param>
/// <param name="CurrentBps">Current bitrate.</param>
/// <param name="IsTranscode">Whether the stream is transcoding.</param>
public sealed record ActiveStream(
    string SessionId,
    string DeviceId,
    string? UserName,
    int Priority,
    DeviceClass DeviceClass,
    long CurrentBps,
    bool IsTranscode);

/// <summary>A stream chosen to be stopped so a higher-priority stream can get room.</summary>
/// <param name="SessionId">Victim session id.</param>
/// <param name="DeviceId">Victim device id.</param>
/// <param name="UserName">Victim user name.</param>
/// <param name="Priority">Victim priority.</param>
/// <param name="FreedBps">Bandwidth expected to be freed.</param>
public sealed record PreemptionTarget(
    string SessionId,
    string DeviceId,
    string? UserName,
    int Priority,
    long FreedBps);

/// <summary>Outcome of an allocation.</summary>
/// <param name="GrantBps">Maximum bitrate granted to the incoming stream.</param>
/// <param name="Reason">Why the grant is what it is.</param>
/// <param name="UsedBps">Bandwidth used by the other remote streams.</param>
/// <param name="RemainingBps">Shareable budget minus <paramref name="UsedBps"/> (before preemption).</param>
/// <param name="Contention">True when the upload was too full to give even the minimum.</param>
/// <param name="SlotPressure">True when the transcode limit was reached.</param>
/// <param name="InjectForceTranscode">True when a video-bitrate condition should be injected.</param>
/// <param name="Preemptions">Planned preemptions (empty unless opted in).</param>
public sealed record AllocationResult(
    long GrantBps,
    GrantReason Reason,
    long UsedBps,
    long RemainingBps,
    bool Contention,
    bool SlotPressure,
    bool InjectForceTranscode,
    IReadOnlyList<PreemptionTarget> Preemptions);

/// <summary>
/// The allocation rules, as a pure class: given the incoming stream and every other active remote stream,
/// decide the cap. No I/O, no Jellyfin services — everything it needs is passed in.
/// </summary>
public sealed class BitratePolicy
{
    /// <summary>Allocation for a single stream given only the bandwidth already in use.</summary>
    /// <param name="deviceClass">Incoming device class.</param>
    /// <param name="usedRemoteBps">Bandwidth used by other remote streams.</param>
    /// <param name="configuration">Settings.</param>
    /// <returns>The allocation.</returns>
    public AllocationResult ComputeAllocation(DeviceClass deviceClass, long usedRemoteBps, PluginConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        long remaining = configuration.EffectiveBudgetBps - usedRemoteBps;
        (long grant, GrantReason reason) = Grant(deviceClass, remaining, configuration, null);
        return new AllocationResult(grant, reason, usedRemoteBps, remaining, reason == GrantReason.MinimumGuaranteed, false, false, []);
    }

    /// <summary>
    /// Context-aware allocation: grant, whether to force a transcode, and an (opt-in) preemption plan.
    /// </summary>
    /// <param name="deviceClass">Incoming device class.</param>
    /// <param name="incomingPriority">Incoming user's priority.</param>
    /// <param name="others">Every other active remote stream.</param>
    /// <param name="activeTranscodes">Number of active video re-encodes among <paramref name="others"/>.</param>
    /// <param name="configuration">Settings.</param>
    /// <param name="jellyfinLimitBps">Jellyfin's own remote limit for this user, if any.</param>
    /// <returns>The allocation.</returns>
    public AllocationResult ComputeAllocation(
        DeviceClass deviceClass,
        int incomingPriority,
        IReadOnlyList<ActiveStream> others,
        int activeTranscodes,
        PluginConfiguration configuration,
        long? jellyfinLimitBps = null)
    {
        ArgumentNullException.ThrowIfNull(others);
        ArgumentNullException.ThrowIfNull(configuration);

        long ceiling = configuration.CeilingFor(deviceClass);
        long floor = configuration.FloorFor(deviceClass);

        long used = 0;
        foreach (ActiveStream s in others)
        {
            used += s.CurrentBps;
        }

        long remaining = configuration.EffectiveBudgetBps - used;
        bool contention = remaining < floor;
        long available = remaining;

        IReadOnlyList<PreemptionTarget> preemptions = [];

        // Preemption: only on genuine starvation, only if opted in, only against strictly-lower-priority streams.
        if (configuration.EnablePreemption && contention)
        {
            preemptions = PlanPreemption(incomingPriority, others, ceiling, remaining, configuration);
            foreach (PreemptionTarget t in preemptions)
            {
                available += t.FreedBps;
            }

            contention = available < floor;
        }

        (long grant, GrantReason reason) = Grant(deviceClass, available, configuration, jellyfinLimitBps);

        // GPU protection: under transcode-slot pressure, don't force cooperating clients to transcode.
        bool slotPressure = configuration.MaxConcurrentTranscodes > 0
            && activeTranscodes >= configuration.MaxConcurrentTranscodes;

        bool injectForceTranscode = configuration.ForceTranscodeOnOverflow && contention && !slotPressure;

        return new AllocationResult(grant, reason, used, remaining, contention, slotPressure, injectForceTranscode, preemptions);
    }

    /// <summary>
    /// Recompute the grant from the room actually freed by preemption (some planned victims may be skipped by
    /// cooldown, freeing nothing).
    /// </summary>
    /// <param name="planned">The planned allocation.</param>
    /// <param name="deviceClass">Incoming device class.</param>
    /// <param name="actuallyFreedBps">Bandwidth freed by the preemptions that really happened.</param>
    /// <param name="configuration">Settings.</param>
    /// <param name="jellyfinLimitBps">Jellyfin's own remote limit for this user, if any.</param>
    /// <returns>The adjusted allocation.</returns>
    public AllocationResult ApplyActualPreemption(
        AllocationResult planned,
        DeviceClass deviceClass,
        long actuallyFreedBps,
        PluginConfiguration configuration,
        long? jellyfinLimitBps = null)
    {
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(configuration);
        long available = planned.RemainingBps + actuallyFreedBps;
        (long grant, GrantReason reason) = Grant(deviceClass, available, configuration, jellyfinLimitBps);
        return planned with { GrantBps = grant, Reason = reason, Contention = available < configuration.FloorFor(deviceClass) };
    }

    /// <summary>The value actually sent to Jellyfin: never above what the client itself asked for.</summary>
    /// <param name="clientRequestedBps">Client's requested maximum, if any.</param>
    /// <param name="effectiveBps">Our grant.</param>
    /// <returns>The cap in bps (fits an int, as Jellyfin's DTOs require).</returns>
    public static int CapToClientRequest(int? clientRequestedBps, long effectiveBps)
    {
        long cap = Math.Max(0, effectiveBps);
        if (clientRequestedBps is int requested && requested > 0 && requested < cap)
        {
            cap = requested;
        }

        return (int)Math.Min(cap, int.MaxValue);
    }

    private static (long Grant, GrantReason Reason) Grant(DeviceClass deviceClass, long available, PluginConfiguration configuration, long? jellyfinLimitBps)
    {
        long ceiling = configuration.CeilingFor(deviceClass);
        long floor = configuration.FloorFor(deviceClass);

        (long grant, GrantReason reason) = available < floor
            ? (floor, GrantReason.MinimumGuaranteed)
            : available < ceiling
                ? (available, GrantReason.SharedUpload)
                : (ceiling, GrantReason.DeviceMaximum);

        if (jellyfinLimitBps is long limit && limit > 0 && limit < grant)
        {
            return (limit, GrantReason.JellyfinLimit);
        }

        return (grant, reason);
    }

    private static IReadOnlyList<PreemptionTarget> PlanPreemption(
        int incomingPriority,
        IReadOnlyList<ActiveStream> others,
        long incomingCeiling,
        long remaining,
        PluginConfiguration configuration)
    {
        // Free enough to lift the incoming stream to its ceiling in one shot (so we don't preempt again soon).
        long need = incomingCeiling - remaining;
        if (others.Count == 0 || need <= 0)
        {
            return [];
        }

        // Victims must be strictly lower priority than the incoming stream (by at least the configured gap, min 1).
        // This inherently protects the top-priority user. Lowest priority first, then the biggest consumer.
        int threshold = incomingPriority - Math.Max(1, configuration.PreemptionMinPriorityGap);

        var victims = new List<PreemptionTarget>();
        long freed = 0;

        foreach (ActiveStream c in others
            .Where(s => s.Priority <= threshold)
            .OrderBy(s => s.Priority)
            .ThenByDescending(s => s.CurrentBps))
        {
            if (freed >= need)
            {
                break;
            }

            long reclaimable = c.CurrentBps - configuration.FloorFor(c.DeviceClass);
            if (reclaimable <= 0)
            {
                continue;
            }

            victims.Add(new PreemptionTarget(c.SessionId, c.DeviceId, c.UserName, c.Priority, reclaimable));
            freed += reclaimable;
        }

        return victims;
    }
}
