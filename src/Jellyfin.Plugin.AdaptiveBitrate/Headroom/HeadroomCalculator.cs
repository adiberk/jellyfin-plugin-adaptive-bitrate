using System.Net;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;

namespace Jellyfin.Plugin.AdaptiveBitrate.Headroom;

public sealed record RemoteStreamSnapshot(
    string SessionId,
    string DeviceId,
    string? DeviceName,
    string? Client,
    string? UserId,
    string? UserName,
    string? RemoteEndPoint,
    string? ItemName,
    long CurrentBps,
    long SourceBps,
    bool IsTranscode,
    bool IsVideoEncode,
    bool IsPaused,
    string? PlayMethod);

public sealed class HeadroomCalculator
{
    private readonly ISessionManager _sessionManager;
    private readonly INetworkManager _networkManager;

    public HeadroomCalculator(ISessionManager sessionManager, INetworkManager networkManager)
    {
        _sessionManager = sessionManager;
        _networkManager = networkManager;
    }

    public IReadOnlyList<RemoteStreamSnapshot> GetActiveRemoteStreams()
    {
        var streams = new List<RemoteStreamSnapshot>();

        foreach (SessionInfo session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is not { } item || item.MediaType != MediaType.Video)
            {
                continue;
            }

            if (!IsRemote(session))
            {
                continue;
            }

            TranscodingInfo? transcoding = session.TranscodingInfo;
            bool isTranscode = transcoding?.Bitrate is int and > 0;
            bool isVideoEncode = IsVideoEncode(transcoding);
            long sourceBps = SourceBitrateBps(item);

            streams.Add(new RemoteStreamSnapshot(
                session.Id,
                session.DeviceId,
                session.DeviceName,
                session.Client,
                session.UserId.ToString(),
                session.UserName,
                session.RemoteEndPoint,
                item.Name,
                EstimateSessionBitrateBps(session, item),
                sourceBps,
                isTranscode,
                isVideoEncode,
                session.PlayState?.IsPaused ?? false,
                session.PlayState?.PlayMethod?.ToString()));
        }

        return streams;
    }

    /// <summary>True when video is genuinely being re-encoded (excludes direct-play and direct-stream/remux where video is copied).</summary>
    internal static bool IsVideoEncode(TranscodingInfo? info)
        => info is not null && info.Bitrate is int and > 0 && !info.IsVideoDirect;

    private bool IsRemote(SessionInfo session)
    {
        IPAddress? address = TryParseAddress(session.RemoteEndPoint);
        return address is null || !_networkManager.IsInLocalNetwork(address);
    }

    private static long EstimateSessionBitrateBps(SessionInfo session, BaseItemDto item)
    {
        if (session.TranscodingInfo?.Bitrate is int transcoded and > 0)
        {
            return transcoded;
        }

        return SourceBitrateBps(item);
    }

    private static long SourceBitrateBps(BaseItemDto item)
    {
        long direct = 0;
        foreach (MediaStream stream in item.MediaStreams ?? [])
        {
            if (stream.Type == MediaStreamType.Video && stream.BitRate is int bitrate and > 0)
            {
                direct += bitrate;
            }
        }

        return direct;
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
}
