using System.Collections.Concurrent;
using System.Net;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Stats;

public sealed class StatsService
{
    private const int MaxDecisions = 100;
    private const int MaxPreemptions = 50;
    private const int StallThresholdEvents = 3;

    private readonly INetworkManager _networkManager;
    private readonly ILogger<StatsService> _logger;
    private readonly Lock _gate = new();
    private readonly Queue<AllocationDecision> _recent = new();
    private readonly Queue<PreemptionEvent> _preemptions = new();
    private readonly ConcurrentDictionary<string, AllocationDecision> _latestByDevice = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, StallState> _stalls = new(StringComparer.OrdinalIgnoreCase);
    private int _bufferingIncidents;
    private long _peakUsedBps;
    private DateTime? _peakUsedUtc;

    public StatsService(ISessionManager sessionManager, INetworkManager networkManager, ILogger<StatsService> logger)
    {
        _networkManager = networkManager;
        _logger = logger;
        sessionManager.PlaybackProgress += OnPlaybackProgress;
    }

    public void RecordDecision(AllocationDecision decision)
    {
        lock (_gate)
        {
            _recent.Enqueue(decision);
            while (_recent.Count > MaxDecisions)
            {
                _recent.Dequeue();
            }
        }

        _latestByDevice[decision.DeviceId] = decision;
    }

    public IReadOnlyList<AllocationDecision> RecentDecisions()
    {
        lock (_gate)
        {
            return _recent.ToArray();
        }
    }

    public void RecordPreemption(PreemptionEvent preemption)
    {
        lock (_gate)
        {
            _preemptions.Enqueue(preemption);
            while (_preemptions.Count > MaxPreemptions)
            {
                _preemptions.Dequeue();
            }
        }
    }

    public IReadOnlyList<PreemptionEvent> RecentPreemptions()
    {
        lock (_gate)
        {
            return _preemptions.ToArray();
        }
    }

    public AllocationDecision? LatestFor(string deviceId)
        => _latestByDevice.TryGetValue(deviceId, out AllocationDecision? decision) ? decision : null;

    public int BufferingIncidents => Volatile.Read(ref _bufferingIncidents);

    /// <summary>Gets the highest remote usage observed since start.</summary>
    public long PeakUsedBps
    {
        get
        {
            lock (_gate)
            {
                return _peakUsedBps;
            }
        }
    }

    /// <summary>Gets when <see cref="PeakUsedBps"/> was observed.</summary>
    public DateTime? PeakUsedUtc
    {
        get
        {
            lock (_gate)
            {
                return _peakUsedUtc;
            }
        }
    }

    /// <summary>Feed a sample of total remote usage (helps admins estimate their upload).</summary>
    /// <param name="usedBps">Total bitrate of active remote streams.</param>
    public void ObserveUsage(long usedBps)
    {
        lock (_gate)
        {
            if (usedBps > _peakUsedBps)
            {
                _peakUsedBps = usedBps;
                _peakUsedUtc = DateTime.UtcNow;
            }
        }
    }

    public bool IsStalled(string deviceId)
        => _stalls.TryGetValue(deviceId, out StallState? state) && state.Stalled;

    private void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
    {
        if (e.IsAutomated || e.IsPaused || string.IsNullOrEmpty(e.DeviceId) || !IsRemote(e))
        {
            return;
        }

        StallState state = _stalls.GetOrAdd(e.DeviceId, _ => new StallState());
        long? position = e.PlaybackPositionTicks;

        if (position.HasValue && state.LastPosition.HasValue && position.Value <= state.LastPosition.Value)
        {
            state.Consecutive++;
            if (state.Consecutive >= StallThresholdEvents && !state.Counted)
            {
                state.Counted = true;
                state.Stalled = true;
                int total = Interlocked.Increment(ref _bufferingIncidents);
                _logger.LogDebug("AdaptiveBitrate: buffering incident for {DeviceId} (total {Total})", e.DeviceId, total);
            }
        }
        else
        {
            state.Consecutive = 0;
            state.Counted = false;
            state.Stalled = false;
            if (position.HasValue)
            {
                state.LastPosition = position.Value;
            }
        }
    }

    private bool IsRemote(PlaybackProgressEventArgs e)
    {
        IPAddress? address = TryParseAddress(e.Session?.RemoteEndPoint);
        return address is null || !_networkManager.IsInLocalNetwork(address);
    }

    private static IPAddress? TryParseAddress(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return null;
        }

        if (IPEndPoint.TryParse(endpoint, out IPEndPoint? ipEndPoint))
        {
            return ipEndPoint.Address;
        }

        return IPAddress.TryParse(endpoint, out IPAddress? address) ? address : null;
    }

    private sealed class StallState
    {
        public long? LastPosition { get; set; }

        public int Consecutive { get; set; }

        public bool Counted { get; set; }

        public bool Stalled { get; set; }
    }
}
