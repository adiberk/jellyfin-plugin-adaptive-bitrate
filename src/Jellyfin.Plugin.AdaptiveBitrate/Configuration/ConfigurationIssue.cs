namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

/// <summary>How serious a configuration problem is.</summary>
public enum IssueSeverity
{
    /// <summary>Works, but probably not what the admin intended.</summary>
    Warning = 0,

    /// <summary>Invalid value; a safe substitute is used at runtime.</summary>
    Error = 1,
}

/// <summary>One configuration problem, phrased for the admin.</summary>
/// <param name="Severity">Severity.</param>
/// <param name="Field">Name of the offending setting (PascalCase), or empty for general issues.</param>
/// <param name="Message">Plain-language explanation and fix.</param>
public sealed record ConfigurationIssue(IssueSeverity Severity, string Field, string Message);
