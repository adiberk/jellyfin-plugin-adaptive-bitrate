using System.Net.Mime;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.AdaptiveBitrate.Api;

/// <summary>Admin-only live statistics for the dashboard on the plugin page.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("AdaptiveBitrate")]
public sealed class StatsController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly StatsReportBuilder _reportBuilder;

    /// <summary>Initializes a new instance of the <see cref="StatsController"/> class.</summary>
    /// <param name="reportBuilder">Report builder.</param>
    public StatsController(StatsReportBuilder reportBuilder)
    {
        _reportBuilder = reportBuilder;
    }

    /// <summary>Current status, live remote streams and recent decisions.</summary>
    /// <returns>JSON <see cref="StatsResponse"/> (PascalCase).</returns>
    [HttpGet("Stats")]
    [Produces(MediaTypeNames.Application.Json)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ContentResult GetStats()
        => Content(JsonSerializer.Serialize(_reportBuilder.Build(), JsonOptions), MediaTypeNames.Application.Json);
}
