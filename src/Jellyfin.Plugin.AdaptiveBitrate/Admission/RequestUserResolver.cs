using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.AdaptiveBitrate.Admission;

/// <summary>Who is asking: user id and display name.</summary>
/// <param name="UserId">User id, if resolved.</param>
/// <param name="UserName">User name, if resolved.</param>
public readonly record struct RequestUser(Guid? UserId, string? UserName);

/// <summary>
/// Resolves the user behind a PlaybackInfo request. Our middleware runs before Jellyfin authenticates the
/// request, so the server-side session for the device is preferred over ids the client puts in the URL/body.
/// </summary>
public sealed class RequestUserResolver
{
    private readonly ISessionManager _sessionManager;
    private readonly IUserManager _userManager;

    /// <summary>Initializes a new instance of the <see cref="RequestUserResolver"/> class.</summary>
    /// <param name="sessionManager">Session manager.</param>
    /// <param name="userManager">User manager.</param>
    public RequestUserResolver(ISessionManager sessionManager, IUserManager userManager)
    {
        _sessionManager = sessionManager;
        _userManager = userManager;
    }

    /// <summary>Resolve the requesting user.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The user (fields null when unknown).</returns>
    public RequestUser Resolve(PlaybackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? deviceId = request.Device.DeviceId;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            SessionInfo? session = _sessionManager.Sessions.FirstOrDefault(
                s => s.UserId != Guid.Empty && string.Equals(s.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (session is not null)
            {
                return new RequestUser(session.UserId, session.UserName);
            }
        }

        foreach (string? candidate in (string?[])[request.QueryUserId, request.BodyUserId])
        {
            if (Guid.TryParse(candidate, out Guid id) && id != Guid.Empty)
            {
                return new RequestUser(id, _userManager.GetUserById(id)?.Username);
            }
        }

        return default;
    }
}
