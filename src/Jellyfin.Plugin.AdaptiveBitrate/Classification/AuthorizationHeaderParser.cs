using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.AdaptiveBitrate.Classification;

/// <summary>Client identity as announced in the Jellyfin authorization header.</summary>
/// <param name="Client">Client app name (e.g. "Jellyfin Android TV").</param>
/// <param name="Device">Device name.</param>
/// <param name="DeviceId">Device id.</param>
public readonly record struct ClientDeviceInfo(string? Client, string? Device, string? DeviceId);

/// <summary>Parses <c>Authorization: MediaBrowser Client="…", Device="…", DeviceId="…"</c> headers.</summary>
public sealed partial class AuthorizationHeaderParser
{
    /// <summary>Parse the client identity from request headers.</summary>
    /// <param name="headers">Request headers.</param>
    /// <returns>Client identity (fields null when absent).</returns>
    public ClientDeviceInfo Parse(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        string? header = headers.Authorization.FirstOrDefault()
            ?? headers["X-Emby-Authorization"].FirstOrDefault();

        return header is null ? default : ParseHeader(header);
    }

    /// <summary>Parse a raw header value.</summary>
    /// <param name="header">Header value.</param>
    /// <returns>Client identity.</returns>
    public ClientDeviceInfo ParseHeader(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in KeyValueRegex().Matches(header))
        {
            values[match.Groups["key"].Value] = Uri.UnescapeDataString(match.Groups["value"].Value);
        }

        values.TryGetValue("Client", out string? client);
        values.TryGetValue("Device", out string? device);
        values.TryGetValue("DeviceId", out string? deviceId);

        return new ClientDeviceInfo(client, device, deviceId);
    }

    [GeneratedRegex(@"(?<key>[A-Za-z0-9_]+)\s*=\s*""(?<value>[^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueRegex();
}
