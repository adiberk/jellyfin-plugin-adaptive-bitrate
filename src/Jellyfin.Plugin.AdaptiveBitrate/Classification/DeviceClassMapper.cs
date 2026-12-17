namespace Jellyfin.Plugin.AdaptiveBitrate.Classification;

/// <summary>Maps a client/device name pair to a device class using simple, documented keyword rules.</summary>
public sealed class DeviceClassMapper
{
    private static readonly string[] TvPlatformSignals =
    [
        "android tv", "androidtv", "apple tv", "appletv", "tvos", "kodi", "tizen", "webos", "roku",
        "fire tv", "firetv", "chromecast", "google tv", "shield", "xbox", "playstation",
    ];

    private static readonly string[] TabletSignals = ["ipad", "tablet"];

    private static readonly string[] TvManufacturerSignals = ["samsung tv", "smart tv", "bravia", "vizio", "hisense"];

    private static readonly string[] PhoneSignals = ["iphone", "jellyfin android", "mobile", "ios", "findroid", "streamyfin"];

    private static readonly string[] WebSignals = ["jellyfin web", "firefox", "chrome", "edge", "safari", "opera"];

    /// <summary>Classify a client.</summary>
    /// <param name="client">Client app name.</param>
    /// <param name="device">Device name.</param>
    /// <returns>The device class.</returns>
    public DeviceClass Map(string? client, string? device)
    {
        string haystack = string.Join(' ', client, device);

        if (ContainsAny(haystack, TvPlatformSignals))
        {
            return DeviceClass.Tv;
        }

        if (ContainsAny(haystack, TabletSignals))
        {
            return DeviceClass.Tablet;
        }

        if (MatchesWord(haystack, "lg") || MatchesWord(haystack, "tv") || ContainsAny(haystack, TvManufacturerSignals))
        {
            return DeviceClass.Tv;
        }

        if (ContainsAny(haystack, PhoneSignals))
        {
            return DeviceClass.Phone;
        }

        if (ContainsAny(haystack, WebSignals))
        {
            return DeviceClass.Web;
        }

        return DeviceClass.Unknown;
    }

    private static bool ContainsAny(string haystack, string[] signals)
        => signals.Any(signal => haystack.Contains(signal, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesWord(string haystack, string word)
        => $" {haystack} ".Contains($" {word} ", StringComparison.OrdinalIgnoreCase);
}
