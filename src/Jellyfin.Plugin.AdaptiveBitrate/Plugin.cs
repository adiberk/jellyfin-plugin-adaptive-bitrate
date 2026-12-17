using System.Text;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.AdaptiveBitrate;

/// <summary>Plugin entry point: identity, configuration storage and the config page.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Display name.</summary>
    public const string PluginName = "Adaptive Bitrate";

    /// <summary>Stable plugin id (also used by the config page and repository manifest).</summary>
    public static readonly Guid PluginGuid = Guid.Parse("8fad7992-f26f-488a-a2bc-7609b6617954");

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Server paths.</param>
    /// <param name="xmlSerializer">Server XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        ImportLegacyConfiguration(applicationPaths, new LegacyConfigurationMigrator());
    }

    /// <inheritdoc />
    public override string Name => PluginName;

    /// <inheritdoc />
    public override Guid Id => PluginGuid;

    /// <inheritdoc />
    public override string Description => "Caps each remote stream's bitrate by device type and the server's live upload headroom.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EnableInMainMenu = true,
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
        };
    }

    // One-time carry-over of pre-release settings (stored under the old assembly name). Never blocks plugin load.
    private void ImportLegacyConfiguration(IApplicationPaths applicationPaths, LegacyConfigurationMigrator migrator)
    {
        try
        {
            string legacyPath = Path.Combine(applicationPaths.PluginConfigurationsPath, LegacyConfigurationMigrator.LegacyFileName);
            if (File.Exists(ConfigurationFilePath) || !File.Exists(legacyPath))
            {
                return;
            }

            string? migrated = migrator.Migrate(File.ReadAllText(legacyPath));
            if (migrated is not null)
            {
                File.WriteAllText(ConfigurationFilePath, migrated, new UTF8Encoding(false));
            }
        }
#pragma warning disable CA1031 // Migration is best-effort; defaults are a safe fallback.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Fall back to defaults; the dashboard prompts for setup.
        }
    }
}
