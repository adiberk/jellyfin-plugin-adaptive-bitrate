using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.AdaptiveBitrate.Limits;

/// <summary>
/// Reads Jellyfin's own remote bitrate limits (server-wide "Internet streaming bitrate limit" and the per-user
/// limit) so decisions and the dashboard reflect them. The plugin only ever lowers the client's request, so the
/// server still applies these limits afterwards; this just keeps our numbers honest.
/// </summary>
public sealed class JellyfinRemoteLimitProvider
{
    private readonly IServerConfigurationManager _serverConfiguration;
    private readonly IUserManager _userManager;

    /// <summary>Initializes a new instance of the <see cref="JellyfinRemoteLimitProvider"/> class.</summary>
    /// <param name="serverConfiguration">Server configuration.</param>
    /// <param name="userManager">User manager.</param>
    public JellyfinRemoteLimitProvider(IServerConfigurationManager serverConfiguration, IUserManager userManager)
    {
        _serverConfiguration = serverConfiguration;
        _userManager = userManager;
    }

    /// <summary>Lowest of the server-wide and per-user remote limits, or null when neither is set.</summary>
    /// <param name="userId">User id, if known.</param>
    /// <returns>Limit in bps, or null.</returns>
    public long? GetRemoteLimitBps(Guid? userId)
    {
        int server = _serverConfiguration.Configuration.RemoteClientBitrateLimit;
        int? user = userId is Guid id && id != Guid.Empty ? _userManager.GetUserById(id)?.RemoteClientBitrateLimit : null;
        return Combine(server, user);
    }

    /// <summary>Combine limits where 0/null means "no limit".</summary>
    /// <param name="serverLimit">Server-wide limit in bps (0 = none).</param>
    /// <param name="userLimit">Per-user limit in bps (null/0 = none).</param>
    /// <returns>Effective limit in bps, or null.</returns>
    internal static long? Combine(int serverLimit, int? userLimit)
    {
        long? result = serverLimit > 0 ? serverLimit : null;
        if (userLimit is int u && u > 0 && (result is null || u < result))
        {
            result = u;
        }

        return result;
    }
}
