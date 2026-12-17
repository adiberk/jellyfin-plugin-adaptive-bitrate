using Jellyfin.Plugin.AdaptiveBitrate.Admission;
using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Headroom;
using Jellyfin.Plugin.AdaptiveBitrate.Health;
using Jellyfin.Plugin.AdaptiveBitrate.Limits;
using Jellyfin.Plugin.AdaptiveBitrate.Network;
using Jellyfin.Plugin.AdaptiveBitrate.PlaybackInfo;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;
using Jellyfin.Plugin.AdaptiveBitrate.Preemption;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using Jellyfin.Plugin.AdaptiveBitrate.Telemetry;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.AdaptiveBitrate;

/// <summary>Registers the plugin's services with Jellyfin's DI container.</summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Configuration
        serviceCollection.AddSingleton<IAdaptiveBitrateConfig, AdaptiveBitrateConfigProvider>();
        serviceCollection.AddSingleton<ConfigurationValidator>();

        // Pure logic
        serviceCollection.AddSingleton<AuthorizationHeaderParser>();
        serviceCollection.AddSingleton<DeviceClassMapper>();
        serviceCollection.AddSingleton<BitratePolicy>();
        serviceCollection.AddSingleton<PlaybackInfoRequestRewriter>();
        serviceCollection.AddSingleton<StreamHealthEvaluator>();

        // Jellyfin adapters
        serviceCollection.AddSingleton<ClientIpResolver>();
        serviceCollection.AddSingleton<DeviceClassifier>();
        serviceCollection.AddSingleton<RequestUserResolver>();
        serviceCollection.AddSingleton<HeadroomCalculator>();
        serviceCollection.AddSingleton<JellyfinRemoteLimitProvider>();
        serviceCollection.AddSingleton<PreemptionService>();

        // Admission pipeline
        serviceCollection.AddSingleton<PlaybackRequestReader>();
        serviceCollection.AddSingleton<StreamAdmissionService>();

        // Observability
        serviceCollection.AddSingleton<PluginHealth>();
        serviceCollection.AddSingleton<StatsService>();
        serviceCollection.AddSingleton<StatsReportBuilder>();
        serviceCollection.AddSingleton<FlightRecorder>();

        serviceCollection.AddTransient<IStartupFilter, BitrateStartupFilter>();
    }
}
