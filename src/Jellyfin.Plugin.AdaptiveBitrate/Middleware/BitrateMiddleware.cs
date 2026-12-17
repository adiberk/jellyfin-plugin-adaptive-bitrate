using Jellyfin.Plugin.AdaptiveBitrate.Admission;
using Jellyfin.Plugin.AdaptiveBitrate.Health;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Middleware;

/// <summary>
/// ASP.NET Core middleware in front of Jellyfin's pipeline. Only touches PlaybackInfo requests, and is fail-safe:
/// any exception is logged, surfaced on the dashboard, and the original request continues unchanged.
/// </summary>
public sealed class BitrateMiddleware
{
    private readonly RequestDelegate _next;
    private readonly PlaybackRequestReader _reader;
    private readonly StreamAdmissionService _admission;
    private readonly PluginHealth _health;
    private readonly ILogger<BitrateMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="BitrateMiddleware"/> class.</summary>
    /// <param name="next">Next middleware.</param>
    /// <param name="reader">HTTP adapter.</param>
    /// <param name="admission">Admission logic.</param>
    /// <param name="health">Health tracker.</param>
    /// <param name="logger">Logger.</param>
    public BitrateMiddleware(
        RequestDelegate next,
        PlaybackRequestReader reader,
        StreamAdmissionService admission,
        PluginHealth health,
        ILogger<BitrateMiddleware> logger)
    {
        _next = next;
        _reader = reader;
        _admission = admission;
        _health = health;
        _logger = logger;
    }

    /// <summary>Process a request.</summary>
    /// <param name="context">HTTP context.</param>
    /// <returns>A task.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_reader.IsPlaybackInfoRequest(context.Request))
        {
            await TryAdmitAsync(context).ConfigureAwait(false);
        }

        await _next(context).ConfigureAwait(false);
    }

    private async Task TryAdmitAsync(HttpContext context)
    {
        try
        {
            PlaybackRequest request = await _reader.ReadAsync(context).ConfigureAwait(false);
            AdmissionOutcome outcome = _admission.Admit(request);
            _reader.Apply(context.Request, outcome);
        }
#pragma warning disable CA1031 // Fail-safe by design: playback must never break because of this plugin.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _health.RecordFailure(ex);
            _logger.LogError(ex, "AdaptiveBitrate: failed to evaluate PlaybackInfo; request passed through unchanged");
            if (context.Request.Body.CanSeek)
            {
                context.Request.Body.Position = 0;
            }
        }
    }
}
