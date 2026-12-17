using System.Net;
using Jellyfin.Plugin.AdaptiveBitrate.Classification;

namespace Jellyfin.Plugin.AdaptiveBitrate.Admission;

/// <summary>Everything the admission logic needs from a PlaybackInfo request, detached from HTTP.</summary>
/// <param name="ClientAddress">Resolved client address.</param>
/// <param name="UntrustedForwardedHeader">True when X-Forwarded-For was ignored (peer not a Known Proxy).</param>
/// <param name="Device">Client identity from the authorization header.</param>
/// <param name="Body">Raw JSON body (POST), or null.</param>
/// <param name="QueryMaxStreamingBitrate">The <c>maxStreamingBitrate</c> query value, if any.</param>
/// <param name="QueryUserId">The <c>userId</c> query value, if any.</param>
/// <param name="BodyUserId">The <c>UserId</c> body value, if any.</param>
public sealed record PlaybackRequest(
    IPAddress ClientAddress,
    bool UntrustedForwardedHeader,
    ClientDeviceInfo Device,
    string? Body,
    int? QueryMaxStreamingBitrate,
    string? QueryUserId,
    string? BodyUserId);

/// <summary>What the middleware should change on the request.</summary>
/// <param name="RewrittenBody">New body, or null to leave the body alone.</param>
/// <param name="QueryCapBps">New <c>maxStreamingBitrate</c> query value, or null to leave it alone.</param>
public sealed record AdmissionOutcome(string? RewrittenBody, int? QueryCapBps)
{
    /// <summary>Gets an outcome that leaves the request untouched.</summary>
    public static AdmissionOutcome PassThrough { get; } = new(null, null);
}
