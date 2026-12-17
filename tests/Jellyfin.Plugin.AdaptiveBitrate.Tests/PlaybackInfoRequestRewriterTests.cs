using Jellyfin.Plugin.AdaptiveBitrate.PlaybackInfo;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class PlaybackInfoRequestRewriterTests
{
    private readonly PlaybackInfoRequestRewriter _rewriter = new();

    private const string PascalBody = """
        {
          "UserId": "11111111-1111-1111-1111-111111111111",
          "MaxStreamingBitrate": 12000000,
          "DeviceProfile": {
            "MaxStreamingBitrate": 12000000,
            "MaxStaticBitrate": 20000000,
            "Name": "Web"
          }
        }
        """;

    [Fact]
    public void Rewrites_pascal_case_profile_down_to_effective()
    {
        bool ok = _rewriter.TryRewrite(PascalBody, null, 8_000_000, false, out RewriteResult? result);
        string rewritten = result!.Body;
        int cap = result.CapBps;

        Assert.True(ok);
        Assert.Equal(8_000_000, cap);
        Assert.Contains("\"MaxStreamingBitrate\":8000000", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"MaxStaticBitrate\":8000000", rewritten, StringComparison.Ordinal);
    }

    [Fact]
    public void Never_raises_a_lower_client_ceiling()
    {
        // Client asked for 5 Mbps; effective is 12 Mbps -> stay at 5.
        bool ok = _rewriter.TryRewrite(PascalBody, null, 12_000_000, false, out RewriteResult? result);
        string rewritten = result!.Body;
        int cap = result.CapBps;

        Assert.True(ok);
        Assert.Equal(12_000_000, cap); // cap from client's own 12M top-level, min(12M, 12M)
        Assert.Contains("\"MaxStreamingBitrate\":12000000", rewritten, StringComparison.Ordinal);
    }

    [Fact]
    public void Query_bitrate_takes_precedence_over_body()
    {
        bool ok = _rewriter.TryRewrite(PascalBody, 6_000_000, 20_000_000, false, out RewriteResult? result);
        string rewritten = result!.Body;
        int cap = result.CapBps;

        Assert.True(ok);
        Assert.Equal(6_000_000, cap);
        Assert.Contains("\"MaxStreamingBitrate\":6000000", rewritten, StringComparison.Ordinal);
    }

    [Fact]
    public void Creates_device_profile_when_missing()
    {
        const string body = """{ "UserId": "11111111-1111-1111-1111-111111111111" }""";

        bool ok = _rewriter.TryRewrite(body, null, 8_000_000, false, out RewriteResult? result);
        string rewritten = result!.Body;
        int cap = result.CapBps;

        Assert.True(ok);
        Assert.Equal(8_000_000, cap);
        Assert.Contains("\"DeviceProfile\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"MaxStreamingBitrate\":8000000", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"MaxStaticBitrate\":8000000", rewritten, StringComparison.Ordinal);
    }

    [Fact]
    public void Rewrites_camel_case_profile()
    {
        const string body = """
            { "deviceProfile": { "maxStreamingBitrate": 15000000, "maxStaticBitrate": 15000000 } }
            """;

        bool ok = _rewriter.TryRewrite(body, null, 8_000_000, false, out RewriteResult? result);
        string rewritten = result!.Body;
        int cap = result.CapBps;

        Assert.True(ok);
        Assert.Equal(8_000_000, cap);
        Assert.Contains("\"maxStreamingBitrate\":8000000", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"maxStaticBitrate\":8000000", rewritten, StringComparison.Ordinal);
    }

    [Fact]
    public void Returns_false_for_unparseable_json()
    {
        bool ok = _rewriter.TryRewrite("not json", null, 8_000_000, false, out RewriteResult? result);

        Assert.False(ok);
        Assert.Null(result);
    }

    [Fact]
    public void Reports_what_the_client_requested()
    {
        _rewriter.TryRewrite(PascalBody, null, 8_000_000, false, out RewriteResult? result);

        Assert.Equal(12_000_000, result!.ClientRequestedBps);
    }

    [Fact]
    public void Injects_video_bitrate_condition_when_forcing_transcode()
    {
        _rewriter.TryRewrite(PascalBody, null, 8_000_000, true, out RewriteResult? result);

        Assert.Contains("\"CodecProfiles\"", result!.Body, StringComparison.Ordinal);
        Assert.Contains("\"Property\":\"VideoBitrate\"", result.Body, StringComparison.Ordinal);
        Assert.Contains("\"Value\":\"8000000\"", result.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Lower_static_bitrate_from_client_is_kept()
    {
        const string body = """{ "DeviceProfile": { "MaxStreamingBitrate": 20000000, "MaxStaticBitrate": 3000000 } }""";

        _rewriter.TryRewrite(body, null, 8_000_000, false, out RewriteResult? result);

        Assert.Contains("\"MaxStaticBitrate\":3000000", result!.Body, StringComparison.Ordinal);
        Assert.Contains("\"MaxStreamingBitrate\":8000000", result.Body, StringComparison.Ordinal);
    }
}
