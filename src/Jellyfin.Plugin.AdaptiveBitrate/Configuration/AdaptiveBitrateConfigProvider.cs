using MediaBrowser.Common.Plugins;

namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

public sealed class AdaptiveBitrateConfigProvider : IAdaptiveBitrateConfig
{
    private readonly IPluginManager _pluginManager;
    private readonly Lock _gate = new();
    private Plugin? _plugin;

    public AdaptiveBitrateConfigProvider(IPluginManager pluginManager)
    {
        _pluginManager = pluginManager;
    }

    public PluginConfiguration Current => ResolvePlugin().Configuration;

    private Plugin ResolvePlugin()
    {
        if (_plugin is not null)
        {
            return _plugin;
        }

        lock (_gate)
        {
            _plugin ??= _pluginManager.Plugins
                .Select(local => local.Instance)
                .OfType<Plugin>()
                .FirstOrDefault()
                ?? throw new InvalidOperationException("Adaptive Bitrate plugin instance is not loaded.");

            return _plugin;
        }
    }
}
