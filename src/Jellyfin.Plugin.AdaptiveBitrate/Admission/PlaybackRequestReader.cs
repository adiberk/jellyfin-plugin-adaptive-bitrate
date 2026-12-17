using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Network;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace Jellyfin.Plugin.AdaptiveBitrate.Admission;

/// <summary>HTTP adapter: recognises PlaybackInfo requests, reads them into a <see cref="PlaybackRequest"/>, and applies outcomes.</summary>
public sealed partial class PlaybackRequestReader
{
    /// <summary>Bodies larger than this are not parsed (pass through untouched).</summary>
    public const long MaxBodyBytes = 1_000_000;

    private readonly ClientIpResolver _clientIpResolver;
    private readonly AuthorizationHeaderParser _headerParser;

    /// <summary>Initializes a new instance of the <see cref="PlaybackRequestReader"/> class.</summary>
    /// <param name="clientIpResolver">Client IP resolver.</param>
    /// <param name="headerParser">Authorization header parser.</param>
    public PlaybackRequestReader(ClientIpResolver clientIpResolver, AuthorizationHeaderParser headerParser)
    {
        _clientIpResolver = clientIpResolver;
        _headerParser = headerParser;
    }

    /// <summary>True for <c>GET|POST /Items/{id}/PlaybackInfo</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>Whether the plugin should look at it.</returns>
    public bool IsPlaybackInfoRequest(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (HttpMethods.IsPost(request.Method) || HttpMethods.IsGet(request.Method))
            && request.Path.HasValue
            && PlaybackInfoPathRegex().IsMatch(request.Path.Value!);
    }

    /// <summary>Read a PlaybackInfo request. The body stream is left rewound for the next handler.</summary>
    /// <param name="context">HTTP context.</param>
    /// <returns>The detached request.</returns>
    public async Task<PlaybackRequest> ReadAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        HttpRequest request = context.Request;
        ClientAddress address = _clientIpResolver.Resolve(context);
        string? body = HttpMethods.IsPost(request.Method) ? await ReadBodyAsync(request).ConfigureAwait(false) : null;

        return new PlaybackRequest(
            address.Address,
            address.UntrustedForwardedHeader,
            _headerParser.Parse(request.Headers),
            body,
            int.TryParse(QueryValue(request, "maxStreamingBitrate"), out int bitrate) ? bitrate : null,
            QueryValue(request, "userId"),
            body is null ? null : ReadUserIdFromBody(body));
    }

    /// <summary>Apply an admission outcome to the request before it reaches Jellyfin.</summary>
    /// <param name="request">The request.</param>
    /// <param name="outcome">What to change.</param>
    public void Apply(HttpRequest request, AdmissionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(outcome);

        if (outcome.RewrittenBody is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(outcome.RewrittenBody);
            request.Body = new MemoryStream(bytes);
            request.ContentLength = bytes.Length;
        }

        if (outcome.QueryCapBps is int cap)
        {
            Dictionary<string, StringValues> query = QueryHelpers.ParseQuery(request.QueryString.Value);
            string? key = query.Keys.FirstOrDefault(k => string.Equals(k, "maxStreamingBitrate", StringComparison.OrdinalIgnoreCase));
            if (key is not null)
            {
                query[key] = cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
                request.QueryString = QueryString.Create(query);
            }
        }
    }

    private static string? QueryValue(HttpRequest request, string name)
    {
        foreach (KeyValuePair<string, StringValues> pair in request.Query)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                string? value = pair.Value.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string? ReadUserIdFromBody(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject document)
            {
                return null;
            }

            foreach (KeyValuePair<string, JsonNode?> pair in document)
            {
                if (string.Equals(pair.Key, "UserId", StringComparison.OrdinalIgnoreCase)
                    && pair.Value is JsonValue value
                    && value.TryGetValue(out string? id))
                {
                    return id;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static async Task<string?> ReadBodyAsync(HttpRequest request)
    {
        if (request.ContentLength is <= 0 or > MaxBodyBytes)
        {
            return null;
        }

        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
        string body = await reader.ReadToEndAsync().ConfigureAwait(false);
        request.Body.Position = 0;
        return body;
    }

    [GeneratedRegex(@"^/Items/[^/]+/PlaybackInfo$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaybackInfoPathRegex();
}
