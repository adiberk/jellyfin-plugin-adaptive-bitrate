using System.Net;
using Jellyfin.Plugin.AdaptiveBitrate.Network;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class ClientIpResolverTests
{
    private static readonly IPAddress Proxy = IPAddress.Parse("172.18.0.2");

    [Fact]
    public void No_forwarded_header_uses_direct_peer()
    {
        ClientAddress r = ClientIpResolver.Resolve(Proxy, null, []);

        Assert.Equal(Proxy, r.Address);
        Assert.False(r.UntrustedForwardedHeader);
    }

    [Fact]
    public void Forwarded_header_from_unknown_peer_is_ignored_and_flagged()
    {
        ClientAddress r = ClientIpResolver.Resolve(Proxy, "203.0.113.9", []);

        Assert.Equal(Proxy, r.Address);
        Assert.True(r.UntrustedForwardedHeader);
    }

    [Theory]
    [InlineData("172.18.0.2")]
    [InlineData("172.18.0.0/16")]
    public void Known_proxy_forwarded_header_is_trusted(string knownProxy)
    {
        ClientAddress r = ClientIpResolver.Resolve(Proxy, "203.0.113.9", [knownProxy]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), r.Address);
        Assert.False(r.UntrustedForwardedHeader);
    }

    [Fact]
    public void Rightmost_non_proxy_hop_wins()
    {
        ClientAddress r = ClientIpResolver.Resolve(Proxy, "198.51.100.1, 203.0.113.9, 172.18.0.3", ["172.18.0.0/16"]);

        Assert.Equal(IPAddress.Parse("203.0.113.9"), r.Address);
    }
}
