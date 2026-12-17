using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class DeviceClassMapperTests
{
    [Theory]
    [InlineData("Jellyfin Android TV", "SHIELD", DeviceClass.Tv)]
    [InlineData("Jellyfin Android", "Pixel 8", DeviceClass.Phone)]
    [InlineData("Jellyfin iOS", "iPhone", DeviceClass.Phone)]
    [InlineData("Jellyfin iOS", "iPad", DeviceClass.Tablet)]
    [InlineData("Jellyfin Web", "Firefox", DeviceClass.Web)]
    [InlineData("Jellyfin Android", "Samsung Galaxy Tablet", DeviceClass.Tablet)]
    [InlineData("Kodi", "Living Room", DeviceClass.Tv)]
    [InlineData("Jellyfin Roku", "Roku Ultra", DeviceClass.Tv)]
    [InlineData("", "Samsung TV", DeviceClass.Tv)]
    [InlineData("", "LG OLED", DeviceClass.Tv)]
    [InlineData("Jellyfin Android", "Samsung Galaxy S23", DeviceClass.Phone)]
    [InlineData("Jellyfin Web", "Chrome", DeviceClass.Web)]
    [InlineData("Swiftfin tvOS", "Apple TV", DeviceClass.Tv)]
    [InlineData("Jellyfin Media Player", "Living Room TV", DeviceClass.Tv)]
    [InlineData("Infuse-Direct", "Device", DeviceClass.Unknown)]
    [InlineData("something-unrecognized", "mystery-box", DeviceClass.Unknown)]
    public void Map_returns_expected_class(string client, string device, DeviceClass expected)
    {
        Assert.Equal(expected, new DeviceClassMapper().Map(client, device));
    }

    [Fact]
    public void Map_prefers_tv_over_phone_when_client_is_android_tv()
    {
        Assert.Equal(DeviceClass.Tv, new DeviceClassMapper().Map("Jellyfin Android TV", "SHIELD"));
    }

    [Fact]
    public void Map_handles_nulls()
    {
        Assert.Equal(DeviceClass.Unknown, new DeviceClassMapper().Map(null, null));
    }
}
