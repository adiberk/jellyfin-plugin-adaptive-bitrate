using System.Net;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AdaptiveBitrate.Network;

/// <summary>Result of resolving the real client address.</summary>
/// <param name="Address">Client address used for the LAN check.</param>
/// <param name="UntrustedForwardedHeader">True when X-Forwarded-For was present but ignored because the peer isn't a Known Proxy.</param>
public readonly record struct ClientAddress(IPAddress Address, bool UntrustedForwardedHeader);

/// <summary>
/// Works out the real client IP the same way Jellyfin does: X-Forwarded-For is only trusted when the direct
/// peer is listed under Dashboard → Networking → Known proxies. Our middleware runs before Jellyfin's own
/// forwarded-headers handling, which is why this is needed at all.
/// </summary>
public sealed class ClientIpResolver
{
    private readonly IConfigurationManager _configurationManager;

    /// <summary>Initializes a new instance of the <see cref="ClientIpResolver"/> class.</summary>
    /// <param name="configurationManager">Server configuration (for Known proxies).</param>
    public ClientIpResolver(IConfigurationManager configurationManager)
    {
        _configurationManager = configurationManager;
    }

    /// <summary>Resolve the client address for a request.</summary>
    /// <param name="context">HTTP context.</param>
    /// <returns>Resolved address.</returns>
    public ClientAddress Resolve(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IPAddress direct = context.GetNormalizedRemoteIP();
        string? forwardedFor = context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        return Resolve(direct, forwardedFor, _configurationManager.GetNetworkConfiguration().KnownProxies);
    }

    /// <summary>True when the address is currently listed under Known proxies.</summary>
    /// <param name="address">Address to check.</param>
    /// <returns>Whether it's trusted.</returns>
    public bool IsTrustedProxy(IPAddress address)
        => IsKnownProxy(address, _configurationManager.GetNetworkConfiguration().KnownProxies);

    /// <summary>Pure resolution logic (exposed for tests).</summary>
    /// <param name="direct">Direct peer address.</param>
    /// <param name="forwardedFor">X-Forwarded-For header value, if any.</param>
    /// <param name="knownProxies">Jellyfin's Known proxies (IPs or CIDR ranges).</param>
    /// <returns>Resolved address.</returns>
    internal static ClientAddress Resolve(IPAddress direct, string? forwardedFor, IReadOnlyList<string> knownProxies)
    {
        if (string.IsNullOrWhiteSpace(forwardedFor))
        {
            return new ClientAddress(direct, false);
        }

        if (!IsKnownProxy(direct, knownProxies))
        {
            return new ClientAddress(direct, true);
        }

        foreach (string hop in forwardedFor.Split(',').Reverse())
        {
            string candidate = hop.Trim();
            if (IPAddress.TryParse(candidate, out IPAddress? address) && !IsKnownProxy(address, knownProxies))
            {
                return new ClientAddress(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, false);
            }
        }

        return new ClientAddress(direct, false);
    }

    private static bool IsKnownProxy(IPAddress address, IReadOnlyList<string> knownProxies)
    {
        foreach (string entry in knownProxies)
        {
            if (IPAddress.TryParse(entry, out IPAddress? proxy) && proxy.Equals(address))
            {
                return true;
            }

            if (IPNetwork.TryParse(entry, out IPNetwork network) && network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }
}
