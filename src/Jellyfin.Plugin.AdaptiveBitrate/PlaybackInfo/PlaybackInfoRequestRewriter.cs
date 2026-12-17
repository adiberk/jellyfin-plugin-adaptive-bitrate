using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;

namespace Jellyfin.Plugin.AdaptiveBitrate.PlaybackInfo;

/// <summary>Result of rewriting a PlaybackInfo body.</summary>
/// <param name="Body">Rewritten JSON.</param>
/// <param name="CapBps">Streaming cap written (never above what the client asked for).</param>
/// <param name="ClientRequestedBps">What the client itself asked for, if anything.</param>
public sealed record RewriteResult(string Body, int CapBps, int? ClientRequestedBps);

/// <summary>
/// Lowers the bitrate fields of a PlaybackInfo JSON body (DeviceProfile.MaxStreamingBitrate / MaxStaticBitrate
/// and the top-level MaxStreamingBitrate). Only ever lowers; preserves the client's property casing.
/// </summary>
public sealed class PlaybackInfoRequestRewriter
{
    /// <summary>Rewrite a body.</summary>
    /// <param name="body">Original JSON.</param>
    /// <param name="queryMaxStreamingBitrate">Query-string maximum, if any (takes precedence).</param>
    /// <param name="effectiveBps">Grant.</param>
    /// <param name="injectForceTranscode">Whether to add a video-bitrate codec condition.</param>
    /// <param name="result">Rewrite result when successful.</param>
    /// <returns>False when the body isn't a JSON object (leave it alone).</returns>
    public bool TryRewrite(
        string body,
        int? queryMaxStreamingBitrate,
        long effectiveBps,
        bool injectForceTranscode,
        out RewriteResult? result)
    {
        result = null;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return false;
        }

        if (root is not JsonObject document)
        {
            return false;
        }

        bool camelCase = UsesCamelCase(document);

        int? topLevelStreaming = ReadInt32(document, "MaxStreamingBitrate");
        JsonObject? deviceProfile = Find(document, "DeviceProfile") as JsonObject;
        int? profileStreaming = deviceProfile is null ? null : ReadInt32(deviceProfile, "MaxStreamingBitrate");
        int? profileStatic = deviceProfile is null ? null : ReadInt32(deviceProfile, "MaxStaticBitrate");

        int? clientStreaming = queryMaxStreamingBitrate ?? topLevelStreaming ?? profileStreaming;
        int capBps = BitratePolicy.CapToClientRequest(clientStreaming, effectiveBps);
        int staticCapBps = BitratePolicy.CapToClientRequest(profileStatic, effectiveBps);

        bool created = deviceProfile is null;
        deviceProfile ??= new JsonObject();
        SetInt32(deviceProfile, "MaxStreamingBitrate", capBps, camelCase);
        SetInt32(deviceProfile, "MaxStaticBitrate", staticCapBps, camelCase);

        if (injectForceTranscode)
        {
            InjectVideoBitrateCondition(deviceProfile, capBps, camelCase);
        }

        if (topLevelStreaming.HasValue)
        {
            SetInt32(document, "MaxStreamingBitrate", capBps, camelCase);
        }

        if (created)
        {
            document[PropertyName("DeviceProfile", camelCase)] = deviceProfile;
        }

        result = new RewriteResult(document.ToJsonString(), capBps, clientStreaming);
        return true;
    }

    // Adds a "video bitrate must be <= grant" codec condition so a cooperating client that would otherwise
    // direct-stream an over-budget source is forced onto the transcode path.
    private static void InjectVideoBitrateCondition(JsonObject deviceProfile, int capBps, bool camelCase)
    {
        if (capBps <= 0)
        {
            return;
        }

        string codecProfilesKey = FindKey(deviceProfile, "CodecProfiles") ?? PropertyName("CodecProfiles", camelCase);
        if (deviceProfile[codecProfilesKey] is not JsonArray codecProfiles)
        {
            codecProfiles = [];
            deviceProfile[codecProfilesKey] = codecProfiles;
        }

        var condition = new JsonObject
        {
            [PropertyName("Condition", camelCase)] = "LessThanEqual",
            [PropertyName("Property", camelCase)] = "VideoBitrate",
            [PropertyName("Value", camelCase)] = capBps.ToString(CultureInfo.InvariantCulture),
            [PropertyName("IsRequired", camelCase)] = true,
        };

        codecProfiles.Add(new JsonObject
        {
            [PropertyName("Type", camelCase)] = "Video",
            [PropertyName("Conditions", camelCase)] = new JsonArray { condition },
        });
    }

    private static int? ReadInt32(JsonObject parent, string name)
        => Find(parent, name) is JsonValue { } value && value.TryGetValue(out long number)
            ? (int)Math.Clamp(number, 0, int.MaxValue)
            : null;

    private static JsonNode? Find(JsonObject parent, string name)
    {
        string? key = FindKey(parent, name);
        return key is null ? null : parent[key];
    }

    private static void SetInt32(JsonObject parent, string name, int value, bool camelCase)
        => parent[FindKey(parent, name) ?? PropertyName(name, camelCase)] = value;

    private static string? FindKey(JsonObject parent, string name)
    {
        foreach (KeyValuePair<string, JsonNode?> pair in parent)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Key;
            }
        }

        return null;
    }

    private static string PropertyName(string name, bool camelCase)
        => camelCase ? char.ToLowerInvariant(name[0]) + name[1..] : name;

    private static bool UsesCamelCase(JsonObject document)
    {
        foreach (KeyValuePair<string, JsonNode?> pair in document)
        {
            if (pair.Key.Length > 0 && char.IsLetter(pair.Key[0]))
            {
                return char.IsLower(pair.Key[0]);
            }
        }

        return false;
    }
}
