using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Limits;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class SmallComponentTests
{
    [Theory]
    [InlineData(0, null, null)]
    [InlineData(0, 0, null)]
    [InlineData(8_000_000, null, 8_000_000L)]
    [InlineData(0, 4_000_000, 4_000_000L)]
    [InlineData(8_000_000, 4_000_000, 4_000_000L)]
    [InlineData(4_000_000, 8_000_000, 4_000_000L)]
    public void Jellyfin_limits_combine_to_the_lowest_set_value(int server, int? user, long? expected)
    {
        Assert.Equal(expected, JellyfinRemoteLimitProvider.Combine(server, user));
    }

    [Theory]
    [InlineData(10_000_000, null, false)]
    [InlineData(10_000_000, 0L, false)]
    [InlineData(11_900_000, 10_000_000L, false)]
    [InlineData(12_100_000, 10_000_000L, true)]
    public void Exceeds_grant_uses_tolerance(long current, long? grant, bool expected)
    {
        Assert.Equal(expected, new StreamHealthEvaluator().ExceedsGrant(current, grant));
    }

    [Fact]
    public void Authorization_header_is_parsed()
    {
        ClientDeviceInfo info = new AuthorizationHeaderParser().ParseHeader(
            "MediaBrowser Client=\"Jellyfin Android TV\", Device=\"Living%20Room\", DeviceId=\"abc123\", Version=\"1.0\", Token=\"t\"");

        Assert.Equal("Jellyfin Android TV", info.Client);
        Assert.Equal("Living Room", info.Device);
        Assert.Equal("abc123", info.DeviceId);
    }
}
