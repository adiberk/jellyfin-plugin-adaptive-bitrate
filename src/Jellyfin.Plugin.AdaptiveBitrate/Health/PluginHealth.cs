using System.Net;

namespace Jellyfin.Plugin.AdaptiveBitrate.Health;

/// <summary>Snapshot of the most recent internal failure.</summary>
/// <param name="TsUtc">When it happened.</param>
/// <param name="Message">Exception type and message (no stack trace).</param>
public sealed record FailureInfo(DateTime TsUtc, string Message);

/// <summary>
/// Tracks things the admin should know about but that must never affect playback: swallowed exceptions,
/// and signs that "remote" detection is misconfigured (e.g. an untrusted reverse proxy). Thread-safe singleton.
/// </summary>
public sealed class PluginHealth
{
    private readonly Lock _gate = new();
    private FailureInfo? _lastFailure;
    private int _failureCount;
    private DateTime? _untrustedProxySeenUtc;
    private string? _untrustedProxyAddress;
    private long _remoteRequests;
    private long _localRequests;

    /// <summary>Gets the time the plugin started collecting statistics.</summary>
    public DateTime SinceUtc { get; } = DateTime.UtcNow;

    /// <summary>Gets the number of failures since start.</summary>
    public int FailureCount => Volatile.Read(ref _failureCount);

    /// <summary>Gets the most recent failure, if any.</summary>
    public FailureInfo? LastFailure
    {
        get
        {
            lock (_gate)
            {
                return _lastFailure;
            }
        }
    }

    /// <summary>Gets when a forwarded header arrived from a LAN address that isn't a Known Proxy (null if never).</summary>
    public DateTime? UntrustedProxySeenUtc
    {
        get
        {
            lock (_gate)
            {
                return _untrustedProxySeenUtc;
            }
        }
    }

    /// <summary>Gets the address that sent the untrusted forwarded header.</summary>
    public string? UntrustedProxyAddress
    {
        get
        {
            lock (_gate)
            {
                return _untrustedProxyAddress;
            }
        }
    }

    /// <summary>Gets the number of PlaybackInfo requests classified as remote since start.</summary>
    public long RemoteRequests => Interlocked.Read(ref _remoteRequests);

    /// <summary>Gets the number of PlaybackInfo requests classified as local (left untouched) since start.</summary>
    public long LocalRequests => Interlocked.Read(ref _localRequests);

    /// <summary>Record a swallowed exception.</summary>
    /// <param name="exception">The exception.</param>
    public void RecordFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Interlocked.Increment(ref _failureCount);
        lock (_gate)
        {
            _lastFailure = new FailureInfo(DateTime.UtcNow, exception.GetType().Name + ": " + exception.Message);
        }
    }

    /// <summary>Record that a request carried X-Forwarded-For from a LAN peer that isn't a Known Proxy.</summary>
    /// <param name="peer">The direct peer address.</param>
    public void RecordUntrustedForwardedHeader(IPAddress peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        lock (_gate)
        {
            _untrustedProxySeenUtc = DateTime.UtcNow;
            _untrustedProxyAddress = peer.ToString();
        }
    }

    /// <summary>Count a PlaybackInfo request by network location.</summary>
    /// <param name="isLocal">True for LAN requests.</param>
    public void CountRequest(bool isLocal)
    {
        if (isLocal)
        {
            Interlocked.Increment(ref _localRequests);
        }
        else
        {
            Interlocked.Increment(ref _remoteRequests);
        }
    }
}
