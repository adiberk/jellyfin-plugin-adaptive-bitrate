using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

/// <summary>
/// Persisted plugin settings. Bitrates are stored in bits per second; the config page shows Mbps.
/// Property names are part of the on-disk format (PascalCase XML) — rename only with a migration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Budget used for "what would happen" decisions while the upload bandwidth is not configured.</summary>
    public const long UnlimitedBudgetBps = long.MaxValue / 4;

    /// <summary>Highest reserve percentage honoured; more than this would leave almost nothing to share.</summary>
    public const int MaxReservePercent = 90;

    /// <summary>Gets or sets a value indicating whether the plugin does anything at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether decisions are only recorded ("dry run"), never applied.</summary>
    public bool ObserveOnly { get; set; }

    /// <summary>Gets or sets the server's total upload bandwidth in bps. 0 = not configured yet (nothing is enforced).</summary>
    public long UploadBudgetBps { get; set; }

    /// <summary>Gets or sets the share of the upload kept free for everything else on the network (0–90).</summary>
    public int ReservePercent { get; set; } = 15;

    public long CeilingTvBps { get; set; } = 15_000_000;

    public long CeilingTabletBps { get; set; } = 8_000_000;

    public long CeilingPhoneBps { get; set; } = 5_000_000;

    public long CeilingWebBps { get; set; } = 8_000_000;

    public long FloorTvBps { get; set; } = 4_000_000;

    public long FloorTabletBps { get; set; } = 3_000_000;

    public long FloorPhoneBps { get; set; } = 1_500_000;

    public long FloorWebBps { get; set; } = 2_000_000;

    /// <summary>Gets or sets a value indicating whether unrecognised clients get the Web limits (otherwise only the shared budget applies).</summary>
    public bool TreatUnknownAsWeb { get; set; } = true;

    /// <summary>Gets or sets the number of simultaneous video re-encodes above which forced transcodes stop. 0 = unlimited.</summary>
    public int MaxConcurrentTranscodes { get; set; } = 5;

    /// <summary>Gets or sets a value indicating whether a "video bitrate ≤ grant" condition is injected when the upload is full.</summary>
    public bool ForceTranscodeOnOverflow { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a lower-priority stream may be stopped to make room (opt-in).</summary>
    public bool EnablePreemption { get; set; }

    /// <summary>Gets or sets how far below the arriving stream's priority a stream must be to be stopped.</summary>
    public int PreemptionMinPriorityGap { get; set; } = 1;

    /// <summary>Gets or sets the minimum number of seconds between two preemptions of the same device.</summary>
    public int PreemptionCooldownSeconds { get; set; } = 300;

    /// <summary>Gets or sets the priority of users not listed in <see cref="UserPriorities"/>.</summary>
    public int DefaultUserPriority { get; set; }

    /// <summary>Gets or sets per-user priority entries, each "userId=NN" (case-insensitive GUID). Higher = more important.</summary>
#pragma warning disable CA1819 // XML-serialised configuration requires an array.
    public string[] UserPriorities { get; set; } = [];
#pragma warning restore CA1819

    /// <summary>Gets or sets a value indicating whether decisions are written to a local JSONL diagnostics log.</summary>
    public bool EnableTelemetry { get; set; }

    /// <summary>Gets or sets the number of days daily diagnostics files are kept. 0 = forever.</summary>
    public int TelemetryRetentionDays { get; set; } = 14;

    /// <summary>Gets or sets the delay, in seconds, before a stream's actual bitrate is compared with its grant.</summary>
    public int TelemetryReconcileDelaySeconds { get; set; } = 10;

    private Dictionary<string, int>? _priorityByUserId;
    private string? _priorityCacheKey;

    /// <summary>Gets a value indicating whether the admin has entered an upload bandwidth.</summary>
    [JsonIgnore]
    [XmlIgnore]
    public bool IsUploadConfigured => UploadBudgetBps > 0;

    /// <summary>Gets the reserve percentage clamped to a safe range.</summary>
    [JsonIgnore]
    [XmlIgnore]
    public int EffectiveReservePercent => Math.Clamp(ReservePercent, 0, MaxReservePercent);

    /// <summary>Gets the bandwidth shared between remote streams: upload minus reserve (or "unlimited" while not configured).</summary>
    [JsonIgnore]
    [XmlIgnore]
    public long EffectiveBudgetBps => IsUploadConfigured
        ? UploadBudgetBps * (100 - EffectiveReservePercent) / 100
        : UnlimitedBudgetBps;

    /// <summary>Resolve what the plugin should currently do with remote PlaybackInfo requests.</summary>
    /// <returns>The effective enforcement mode.</returns>
    public EnforcementMode ResolveMode()
    {
        if (!Enabled)
        {
            return EnforcementMode.Disabled;
        }

        if (!IsUploadConfigured)
        {
            return EnforcementMode.NeedsSetup;
        }

        return ObserveOnly ? EnforcementMode.ObserveOnly : EnforcementMode.Enforcing;
    }

    /// <summary>Per-class ceiling (bps), never negative.</summary>
    /// <param name="deviceClass">Device class.</param>
    /// <returns>Ceiling in bps.</returns>
    public long CeilingFor(DeviceClass deviceClass) => Math.Max(0, deviceClass switch
    {
        DeviceClass.Tv => CeilingTvBps,
        DeviceClass.Tablet => CeilingTabletBps,
        DeviceClass.Phone => CeilingPhoneBps,
        DeviceClass.Unknown when !TreatUnknownAsWeb => UnlimitedBudgetBps,
        _ => CeilingWebBps,
    });

    /// <summary>Per-class floor (bps). Never above the class ceiling, so a misconfigured floor can't raise a cap.</summary>
    /// <param name="deviceClass">Device class.</param>
    /// <returns>Floor in bps.</returns>
    public long FloorFor(DeviceClass deviceClass)
    {
        long floor = deviceClass switch
        {
            DeviceClass.Tv => FloorTvBps,
            DeviceClass.Tablet => FloorTabletBps,
            DeviceClass.Phone => FloorPhoneBps,
            DeviceClass.Unknown when !TreatUnknownAsWeb => 0,
            _ => FloorWebBps,
        };

        return Math.Clamp(floor, 0, CeilingFor(deviceClass));
    }

    /// <summary>Resolve a user's priority from <see cref="UserPriorities"/>; unknown users get <see cref="DefaultUserPriority"/>.</summary>
    /// <param name="userId">User id (GUID string), or null.</param>
    /// <returns>The priority.</returns>
    public int PriorityForUserId(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return DefaultUserPriority;
        }

        Dictionary<string, int> map = GetPriorityMap();
        if (map.TryGetValue(userId, out int priority))
        {
            return priority;
        }

        // Accept both "N" and "D" GUID formats regardless of how the entry was written.
        return Guid.TryParse(userId, out Guid parsed) && map.TryGetValue(parsed.ToString("D"), out priority)
            ? priority
            : DefaultUserPriority;
    }

    private Dictionary<string, int> GetPriorityMap()
    {
        string key = UserPriorities is null ? string.Empty : string.Join('|', UserPriorities);
        if (_priorityByUserId is not null && string.Equals(_priorityCacheKey, key, StringComparison.Ordinal))
        {
            return _priorityByUserId;
        }

        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in UserPriorities ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            int eq = entry.LastIndexOf('=');
            if (eq <= 0 || eq >= entry.Length - 1)
            {
                continue;
            }

            string id = entry[..eq].Trim();
            if (!int.TryParse(entry[(eq + 1)..].Trim(), out int priority))
            {
                continue;
            }

            map[id] = priority;
            if (Guid.TryParse(id, out Guid parsed))
            {
                map[parsed.ToString("D")] = priority;
            }
        }

        _priorityByUserId = map;
        _priorityCacheKey = key;
        return map;
    }
}
