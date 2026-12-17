using Jellyfin.Plugin.AdaptiveBitrate.Middleware;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using Jellyfin.Plugin.AdaptiveBitrate.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.AdaptiveBitrate;

/// <summary>Inserts <see cref="BitrateMiddleware"/> ahead of Jellyfin's pipeline (before routing, so the body can be rewritten).</summary>
public sealed class BitrateStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            // Resolve eagerly so the playback-progress subscription and the sampling timer start with the server.
            _ = app.ApplicationServices.GetService<StatsService>();
            _ = app.ApplicationServices.GetService<FlightRecorder>();
            app.UseMiddleware<BitrateMiddleware>();
            next(app);
        };
}
