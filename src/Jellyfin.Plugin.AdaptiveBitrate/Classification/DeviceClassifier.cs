using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AdaptiveBitrate.Classification;

/// <summary>Classifies the requesting device from its announced identity, falling back to its Jellyfin session.</summary>
public sealed class DeviceClassifier
{
    private readonly ISessionManager _sessionManager;
    private readonly DeviceClassMapper _mapper;
    private readonly ILogger<DeviceClassifier> _logger;

    /// <summary>Initializes a new instance of the <see cref="DeviceClassifier"/> class.</summary>
    /// <param name="sessionManager">Session manager.</param>
    /// <param name="mapper">Keyword mapper.</param>
    /// <param name="logger">Logger.</param>
    public DeviceClassifier(ISessionManager sessionManager, DeviceClassMapper mapper, ILogger<DeviceClassifier> logger)
    {
        _sessionManager = sessionManager;
        _mapper = mapper;
        _logger = logger;
    }

    /// <summary>Classify a device.</summary>
    /// <param name="info">Identity from the authorization header.</param>
    /// <returns>The device class.</returns>
    public DeviceClass Classify(ClientDeviceInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.Client) || !string.IsNullOrWhiteSpace(info.Device))
        {
            return _mapper.Map(info.Client, info.Device);
        }

        if (!string.IsNullOrWhiteSpace(info.DeviceId))
        {
            SessionInfo? session = _sessionManager.Sessions.FirstOrDefault(
                s => string.Equals(s.DeviceId, info.DeviceId, StringComparison.OrdinalIgnoreCase));

            if (session is not null)
            {
                return _mapper.Map(session.Client, session.DeviceName);
            }
        }

        _logger.LogDebug("AdaptiveBitrate: could not classify device; falling back to Unknown");
        return DeviceClass.Unknown;
    }
}
