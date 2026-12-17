using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Headroom;
using Jellyfin.Plugin.AdaptiveBitrate.Health;
using Jellyfin.Plugin.AdaptiveBitrate.Network;
using System.Net;

namespace Jellyfin.Plugin.AdaptiveBitrate.Stats;

/// <summary>Assembles the dashboard payload from live sessions, recent decisions, config and health.</summary>
public sealed class StatsReportBuilder
{
    private readonly IAdaptiveBitrateConfig _config;
    private readonly HeadroomCalculator _headroom;
    private readonly StatsService _stats;
    private readonly PluginHealth _health;
    private readonly ConfigurationValidator _validator;
    private readonly DeviceClassMapper _classMapper;
    private readonly StreamHealthEvaluator _streamHealth;
    private readonly ClientIpResolver _clientIpResolver;

    /// <summary>Initializes a new instance of the <see cref="StatsReportBuilder"/> class.</summary>
    /// <param name="config">Config accessor.</param>
    /// <param name="headroom">Live remote streams.</param>
    /// <param name="stats">Decision history.</param>
    /// <param name="health">Health tracker.</param>
    /// <param name="validator">Config validator.</param>
    /// <param name="classMapper">Device class mapper.</param>
    /// <param name="streamHealth">Grant compliance evaluator.</param>
    /// <param name="clientIpResolver">Known-proxy check (clears the proxy warning once fixed).</param>
    public StatsReportBuilder(
        IAdaptiveBitrateConfig config,
        HeadroomCalculator headroom,
        StatsService stats,
        PluginHealth health,
        ConfigurationValidator validator,
        DeviceClassMapper classMapper,
        StreamHealthEvaluator streamHealth,
        ClientIpResolver clientIpResolver)
    {
        _clientIpResolver = clientIpResolver;
        _config = config;
        _headroom = headroom;
        _stats = stats;
        _health = health;
        _validator = validator;
        _classMapper = classMapper;
        _streamHealth = streamHealth;
    }

    /// <summary>Build the current report.</summary>
    /// <returns>The report.</returns>
    public StatsResponse Build()
    {
        PluginConfiguration configuration = _config.Current;

        long used = 0;
        int activeTranscodes = 0;
        var streams = new List<StreamStats>();

        foreach (RemoteStreamSnapshot stream in _headroom.GetActiveRemoteStreams())
        {
            used += stream.CurrentBps;
            if (stream.IsVideoEncode)
            {
                activeTranscodes++;
            }

            AllocationDecision? latest = _stats.LatestFor(stream.DeviceId);
            streams.Add(new StreamStats
            {
                Client = stream.Client,
                DeviceName = stream.DeviceName,
                DeviceClass = latest?.DeviceClass ?? _classMapper.Map(stream.Client, stream.DeviceName).ToString(),
                UserName = stream.UserName,
                Priority = configuration.PriorityForUserId(stream.UserId),
                RemoteIp = stream.RemoteEndPoint,
                PlayMethod = stream.PlayMethod,
                IsTranscode = stream.IsTranscode,
                CurrentBps = stream.CurrentBps,
                GrantedBps = latest?.CapBps,
                GrantEnforced = latest?.Enforced,
                ExceedsGrant = !stream.IsPaused && _streamHealth.ExceedsGrant(stream.CurrentBps, latest?.CapBps),
                IsPaused = stream.IsPaused,
                ItemName = stream.ItemName,
                IsStalled = _stats.IsStalled(stream.DeviceId),
            });
        }

        _stats.ObserveUsage(used);
        long budget = configuration.IsUploadConfigured ? configuration.EffectiveBudgetBps : 0;
        FailureInfo? failure = _health.LastFailure;
        string? untrustedProxy = _health.UntrustedProxyAddress;
        bool proxyStillUntrusted = untrustedProxy is not null
            && IPAddress.TryParse(untrustedProxy, out IPAddress? proxyAddress)
            && !_clientIpResolver.IsTrustedProxy(proxyAddress);

        return new StatsResponse
        {
            Mode = configuration.ResolveMode().ToString(),
            UploadConfigured = configuration.IsUploadConfigured,
            UploadBps = configuration.UploadBudgetBps,
            ReservePercent = configuration.EffectiveReservePercent,
            BudgetBps = budget,
            UsedBps = used,
            RemainingBps = budget - used,
            PeakUsedBps = _stats.PeakUsedBps,
            PeakUsedUtc = _stats.PeakUsedUtc,
            ActiveTranscodes = activeTranscodes,
            MaxConcurrentTranscodes = configuration.MaxConcurrentTranscodes,
            PreemptionEnabled = configuration.EnablePreemption,
            TelemetryEnabled = configuration.EnableTelemetry,
            Issues = _validator.Validate(configuration),
            FailureCount = _health.FailureCount,
            LastFailure = failure?.Message,
            LastFailureUtc = failure?.TsUtc,
            UntrustedProxySeenUtc = proxyStillUntrusted ? _health.UntrustedProxySeenUtc : null,
            UntrustedProxyAddress = proxyStillUntrusted ? untrustedProxy : null,
            RemoteRequests = _health.RemoteRequests,
            LocalRequests = _health.LocalRequests,
            SinceUtc = _health.SinceUtc,
            Streams = streams,
            RecentDecisions = _stats.RecentDecisions(),
            RecentPreemptions = _stats.RecentPreemptions(),
            BufferingIncidents = _stats.BufferingIncidents,
        };
    }
}
