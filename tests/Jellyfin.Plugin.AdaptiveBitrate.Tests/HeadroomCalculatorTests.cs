using Jellyfin.Plugin.AdaptiveBitrate.Headroom;
using MediaBrowser.Model.Session;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class HeadroomCalculatorTests
{
    [Fact]
    public void IsVideoEncode_false_when_null()
    {
        Assert.False(HeadroomCalculator.IsVideoEncode(null));
    }

    [Fact]
    public void IsVideoEncode_false_when_no_bitrate()
    {
        Assert.False(HeadroomCalculator.IsVideoEncode(new TranscodingInfo { Bitrate = 0, IsVideoDirect = false }));
        Assert.False(HeadroomCalculator.IsVideoEncode(new TranscodingInfo { Bitrate = null, IsVideoDirect = false }));
    }

    [Fact]
    public void IsVideoEncode_false_for_direct_video_remux()
    {
        // Direct-stream/remux copies the video stream (no re-encode), so it must not consume a GPU slot.
        Assert.False(HeadroomCalculator.IsVideoEncode(new TranscodingInfo { Bitrate = 8000000, IsVideoDirect = true }));
    }

    [Fact]
    public void IsVideoEncode_true_when_video_is_reencoded()
    {
        Assert.True(HeadroomCalculator.IsVideoEncode(new TranscodingInfo { Bitrate = 8000000, IsVideoDirect = false }));
    }
}
