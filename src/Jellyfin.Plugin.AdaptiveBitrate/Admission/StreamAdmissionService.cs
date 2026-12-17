using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Headroom;
using Jellyfin.Plugin.AdaptiveBitrate.Health;
using Jellyfin.Plugin.AdaptiveBitrate.Limits;
using Jellyfin.Plugin.AdaptiveBitrate.PlaybackInfo;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;
using Jellyfin.Plugin.AdaptiveBitrate.Preemption;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using Jellyfin.Plugin.AdaptiveBitrate.Telemetry;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Admission;

/// <summary>
/// Decides the cap for one remote PlaybackInfo request and records the decision. In observe-only / setup mode
/// the decision is recorded as "would cap" and the request is left untouched.
/// </summary>
public sealed class StreamAdmissionService
{
    private readonly IAdaptiveBitrateConfig _config;
    private readonly INetworkManager _networkManager;
    private readonly DeviceClassifier _classifier;
    private readonly DeviceClassMapper _classMapper;
    private readonly RequestUserResolver _userResolver;
    private readonly HeadroomCalculator _headroom;
    private readonly JellyfinRemoteLimitProvider _limits;
    private readonly BitratePolicy _policy;
    private readonly PlaybackInfoRequestRewriter _rewriter;
    private readonly PreemptionService _preemption;
    private readonly StatsService _stats;
    private readonly FlightRecorder _recorder;
    private readonly PluginHealth _health;
    private readonly ILogger<StreamAdmissionService> _logger;

    /// <summary>Initializes a new instance of the <see cref="StreamAdmissionService"/> class.</summary>
    /// <param name="config">Config accessor.</param>
    /// <param name="networkManager">Jellyfin network manager (LAN definition).</param>
    /// <param name="classifier">Device classifier.</param>
    /// <param name="classMapper">Device class mapper (for other streams).</param>
    /// <param name="userResolver">User resolver.</param>
    /// <param name="headroom">Live remote streams.</param>
    /// <param name="limits">Jellyfin's own remote limits.</param>
    /// <param name="policy">Allocation policy.</param>
    /// <param name="rewriter">Body rewriter.</param>
    /// <param name="preemption">Preemption executor.</param>
    /// <param name="stats">Dashboard history.</param>
    /// <param name="recorder">Telemetry.</param>
    /// <param name="health">Health tracker.</param>
    /// <param name="logger">Logger.</param>
    public StreamAdmissionService(
        IAdaptiveBitrateConfig config,
        INetworkManager networkManager,
        DeviceClassifier classifier,
        DeviceClassMapper classMapper,
        RequestUserResolver userResolver,
        HeadroomCalculator headroom,
        JellyfinRemoteLimitProvider limits,
        BitratePolicy policy,
        PlaybackInfoRequestRewriter rewriter,
        PreemptionService preemption,
        StatsService stats,
        FlightRecorder recorder,
        PluginHealth health,
        ILogger<StreamAdmissionService> logger)
    {
        _config = config;
        _networkManager = networkManager;
        _classifier = classifier;
        _classMapper = classMapper;
        _userResolver = userResolver;
        _headroom = headroom;
        _limits = limits;
        _policy = policy;
        _rewriter = rewriter;
        _preemption = preemption;
        _stats = stats;
        _recorder = recorder;
        _health = health;
        _logger = logger;
    }

    /// <summary>Evaluate a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>What to change on the request (nothing unless enforcing).</returns>
    public AdmissionOutcome Admit(PlaybackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        PluginConfiguration configuration = _config.Current;
        EnforcementMode mode = configuration.ResolveMode();
        if (mode == EnforcementMode.Disabled)
        {
            return AdmissionOutcome.PassThrough;
        }

        // "Remote" is whatever Jellyfin itself considers outside the LAN (Dashboard → Networking).
        bool isLocal = _networkManager.IsInLocalNetwork(request.ClientAddress);
        _health.CountRequest(isLocal);
        if (isLocal)
        {
            if (request.UntrustedForwardedHeader)
            {
                _health.RecordUntrustedForwardedHeader(request.ClientAddress);
            }

            return AdmissionOutcome.PassThrough;
        }

        bool enforce = mode == EnforcementMode.Enforcing;
        string deviceId = request.Device.DeviceId ?? string.Empty;
        DeviceClass deviceClass = _classifier.Classify(request.Device);
        RequestUser user = _userResolver.Resolve(request);
        int priority = configuration.PriorityForUserId(user.UserId?.ToString());
        long? jellyfinLimit = _limits.GetRemoteLimitBps(user.UserId);

        (List<ActiveStream> others, int activeTranscodes) = CollectOtherStreams(deviceId, configuration);
        AllocationResult allocation = _policy.ComputeAllocation(deviceClass, priority, others, activeTranscodes, configuration, jellyfinLimit);
        _stats.ObserveUsage(allocation.UsedBps);

        if (enforce && allocation.Preemptions.Count > 0)
        {
            allocation = ExecutePreemption(allocation, deviceClass, deviceId, user.UserName, priority, configuration, jellyfinLimit);
        }

        string? rewrittenBody = null;
        int capBps = BitratePolicy.CapToClientRequest(request.QueryMaxStreamingBitrate, allocation.GrantBps);
        int? clientRequested = request.QueryMaxStreamingBitrate;
        if (request.Body is not null
            && _rewriter.TryRewrite(request.Body, request.QueryMaxStreamingBitrate, allocation.GrantBps, allocation.InjectForceTranscode, out RewriteResult? rewrite)
            && rewrite is not null)
        {
            rewrittenBody = rewrite.Body;
            capBps = rewrite.CapBps;
            clientRequested = rewrite.ClientRequestedBps;
        }

        int? queryCap = request.QueryMaxStreamingBitrate.HasValue
            ? BitratePolicy.CapToClientRequest(request.QueryMaxStreamingBitrate, allocation.GrantBps)
            : null;

        if (rewrittenBody is null && queryCap is null)
        {
            _logger.LogDebug("AdaptiveBitrate: PlaybackInfo had nothing to cap (no parseable body or bitrate query)");
            return AdmissionOutcome.PassThrough;
        }

        Record(request, configuration, deviceClass, user, priority, allocation, clientRequested, capBps, enforce, activeTranscodes);

        return enforce ? new AdmissionOutcome(rewrittenBody, queryCap) : AdmissionOutcome.PassThrough;
    }

    private (List<ActiveStream> Others, int ActiveTranscodes) CollectOtherStreams(string deviceId, PluginConfiguration configuration)
    {
        var others = new List<ActiveStream>();
        int activeTranscodes = 0;
        foreach (RemoteStreamSnapshot s in _headroom.GetActiveRemoteStreams())
        {
            if (deviceId.Length > 0 && string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (s.IsVideoEncode)
            {
                activeTranscodes++;
            }

            others.Add(new ActiveStream(
                s.SessionId,
                s.DeviceId,
                s.UserName,
                configuration.PriorityForUserId(s.UserId),
                _classMapper.Map(s.Client, s.DeviceName),
                s.CurrentBps,
                s.IsTranscode));
        }

        return (others, activeTranscodes);
    }

    private AllocationResult ExecutePreemption(
        AllocationResult allocation,
        DeviceClass deviceClass,
        string deviceId,
        string? userName,
        int priority,
        PluginConfiguration configuration,
        long? jellyfinLimit)
    {
        try
        {
            IReadOnlyList<PreemptionTarget> acted = _preemption.Preempt(allocation.Preemptions, configuration.PreemptionCooldownSeconds, deviceId, userName, priority);
            long freed = acted.Sum(t => t.FreedBps);
            _recorder.RecordPreemption(acted, deviceId, userName, priority);

            // Recompute from what was actually freed (cooldown-skipped victims free nothing).
            return _policy.ApplyActualPreemption(allocation, deviceClass, freed, configuration, jellyfinLimit) with { Preemptions = acted };
        }
#pragma warning disable CA1031 // Fail-safe: a preemption failure must not prevent capping.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _health.RecordFailure(ex);
            _logger.LogError(ex, "AdaptiveBitrate: preemption failed; continuing with cap");
            return _policy.ApplyActualPreemption(allocation, deviceClass, 0, configuration, jellyfinLimit) with { Preemptions = [] };
        }
    }

    private void Record(
        PlaybackRequest request,
        PluginConfiguration configuration,
        DeviceClass deviceClass,
        RequestUser user,
        int priority,
        AllocationResult allocation,
        int? clientRequested,
        int capBps,
        bool enforce,
        int activeTranscodes)
    {
        string deviceId = request.Device.DeviceId ?? string.Empty;
        long? remaining = configuration.IsUploadConfigured ? allocation.RemainingBps : null;

        _stats.RecordDecision(new AllocationDecision(
            DateTime.UtcNow,
            deviceClass.ToString(),
            request.Device.Client,
            request.Device.Device,
            user.UserName,
            request.ClientAddress.ToString(),
            deviceId,
            allocation.UsedBps,
            remaining,
            allocation.GrantBps,
            clientRequested,
            capBps,
            allocation.Reason.ToString(),
            allocation.Contention,
            allocation.SlotPressure,
            enforce,
            allocation.Preemptions.Count));

        _recorder.RecordDecision(new DecisionTelemetry(
            user.UserName,
            deviceId,
            deviceClass.ToString(),
            priority,
            configuration.IsUploadConfigured ? configuration.EffectiveBudgetBps : 0,
            allocation.UsedBps,
            remaining ?? 0,
            allocation.GrantBps,
            capBps,
            allocation.Reason.ToString(),
            allocation.Contention,
            allocation.SlotPressure,
            activeTranscodes,
            allocation.Preemptions.Count,
            enforce));

        _recorder.ScheduleReconcile(deviceId, user.UserName, capBps, enforce);

        _logger.LogInformation(
            "AdaptiveBitrate: {Action} {DeviceClass} user={User} device={DeviceId} cap={CapMbps:0.#} Mbps reason={Reason} used={UsedMbps:0.#} Mbps preempted={Preempted}",
            enforce ? "capped" : "would cap (observe only)",
            deviceClass,
            user.UserName,
            deviceId,
            capBps / 1e6,
            allocation.Reason,
            allocation.UsedBps / 1e6,
            allocation.Preemptions.Count);
    }
}
