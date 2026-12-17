using System.Globalization;
using Jellyfin.Plugin.AdaptiveBitrate.Classification;

namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

/// <summary>
/// Checks settings for mistakes a newcomer is likely to make. Nothing here blocks playback: the runtime clamps
/// bad values (see <see cref="PluginConfiguration.FloorFor"/>), and these issues are shown on the dashboard.
/// </summary>
public sealed class ConfigurationValidator
{
    private static readonly DeviceClass[] Classes = [DeviceClass.Tv, DeviceClass.Tablet, DeviceClass.Phone, DeviceClass.Web];

    /// <summary>Validate a configuration.</summary>
    /// <param name="configuration">Configuration to check.</param>
    /// <returns>Issues found (empty when everything looks fine).</returns>
    public IReadOnlyList<ConfigurationIssue> Validate(PluginConfiguration configuration)
    {
        var issues = new List<ConfigurationIssue>();

        if (configuration.UploadBudgetBps < 0)
        {
            issues.Add(Error(nameof(PluginConfiguration.UploadBudgetBps), "Upload bandwidth can't be negative."));
        }
        else if (!configuration.IsUploadConfigured && configuration.Enabled)
        {
            issues.Add(Warning(nameof(PluginConfiguration.UploadBudgetBps), "Upload bandwidth isn't set, so nothing is being capped yet. Enter your server's upload speed to start."));
        }

        if (configuration.ReservePercent is < 0 or > PluginConfiguration.MaxReservePercent)
        {
            issues.Add(Error(nameof(PluginConfiguration.ReservePercent), Format("Reserve must be between 0 and {0}%; using {1}%.", PluginConfiguration.MaxReservePercent, configuration.EffectiveReservePercent)));
        }

        foreach (DeviceClass deviceClass in Classes)
        {
            (string ceilingField, long ceiling, string floorField, long floor) = Limits(configuration, deviceClass);

            if (ceiling <= 0)
            {
                issues.Add(Error(ceilingField, Format("{0} maximum must be greater than 0.", Label(deviceClass))));
                continue;
            }

            if (floor < 0)
            {
                issues.Add(Error(floorField, Format("{0} minimum can't be negative.", Label(deviceClass))));
            }
            else if (floor > ceiling)
            {
                issues.Add(Error(floorField, Format("{0} minimum ({1} Mbps) is above its maximum ({2} Mbps); the maximum is used as the minimum.", Label(deviceClass), Mbps(floor), Mbps(ceiling))));
            }

            if (configuration.IsUploadConfigured && ceiling > configuration.EffectiveBudgetBps)
            {
                issues.Add(Warning(ceilingField, Format("{0} maximum ({1} Mbps) is more than the shareable upload ({2} Mbps); one stream could use everything.", Label(deviceClass), Mbps(ceiling), Mbps(configuration.EffectiveBudgetBps))));
            }
        }

        if (configuration.MaxConcurrentTranscodes < 0)
        {
            issues.Add(Error(nameof(PluginConfiguration.MaxConcurrentTranscodes), "Transcode limit can't be negative (use 0 for unlimited)."));
        }

        if (configuration.EnablePreemption && configuration.PreemptionMinPriorityGap < 1)
        {
            issues.Add(Error(nameof(PluginConfiguration.PreemptionMinPriorityGap), "Priority gap must be at least 1, otherwise equal-priority viewers could stop each other."));
        }

        if (configuration.EnablePreemption && !HasAnyPriorityDifference(configuration))
        {
            issues.Add(Warning(nameof(PluginConfiguration.EnablePreemption), "Preemption is on but every user has the same priority, so it will never trigger. Give important users a higher priority."));
        }

        return issues;
    }

    private static bool HasAnyPriorityDifference(PluginConfiguration configuration)
    {
        foreach (string entry in configuration.UserPriorities ?? [])
        {
            int eq = entry.LastIndexOf('=');
            if (eq > 0 && int.TryParse(entry[(eq + 1)..].Trim(), out int priority) && priority != configuration.DefaultUserPriority)
            {
                return true;
            }
        }

        return false;
    }

    private static (string CeilingField, long Ceiling, string FloorField, long Floor) Limits(PluginConfiguration c, DeviceClass deviceClass)
        => deviceClass switch
        {
            DeviceClass.Tv => (nameof(c.CeilingTvBps), c.CeilingTvBps, nameof(c.FloorTvBps), c.FloorTvBps),
            DeviceClass.Tablet => (nameof(c.CeilingTabletBps), c.CeilingTabletBps, nameof(c.FloorTabletBps), c.FloorTabletBps),
            DeviceClass.Phone => (nameof(c.CeilingPhoneBps), c.CeilingPhoneBps, nameof(c.FloorPhoneBps), c.FloorPhoneBps),
            _ => (nameof(c.CeilingWebBps), c.CeilingWebBps, nameof(c.FloorWebBps), c.FloorWebBps),
        };

    private static string Label(DeviceClass deviceClass) => deviceClass switch
    {
        DeviceClass.Tv => "TV",
        DeviceClass.Tablet => "Tablet",
        DeviceClass.Phone => "Phone",
        _ => "Web browser",
    };

    private static string Mbps(long bps) => (bps / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture);

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    private static ConfigurationIssue Error(string field, string message) => new(IssueSeverity.Error, field, message);

    private static ConfigurationIssue Warning(string field, string message) => new(IssueSeverity.Warning, field, message);
}
