namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

/// <summary>What the plugin currently does with remote playback requests.</summary>
public enum EnforcementMode
{
    /// <summary>Plugin switched off: requests pass through untouched and nothing is recorded.</summary>
    Disabled = 0,

    /// <summary>Upload bandwidth not entered yet: decisions are recorded as "would cap" but never applied.</summary>
    NeedsSetup = 1,

    /// <summary>Dry run chosen by the admin: decisions are recorded but never applied.</summary>
    ObserveOnly = 2,

    /// <summary>Caps are applied to remote streams.</summary>
    Enforcing = 3,
}
