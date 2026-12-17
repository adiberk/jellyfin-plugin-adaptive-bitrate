using System.Net;
using System.Text;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Health;
using Jellyfin.Plugin.AdaptiveBitrate.Middleware;
using Jellyfin.Plugin.AdaptiveBitrate.Stats;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

/// <summary>
/// Drives the real middleware through the plugin's real DI registrations, with Jellyfin's services mocked.
/// Verifies the end-to-end request rewrite and the safety properties (LAN untouched, observe-only, fail-safe).
/// </summary>
public sealed class MiddlewareIntegrationTests : IDisposable
{
    private const string Lan = "192.0.2.10";      // treated as LAN by the mocked network manager
    private const string Remote = "203.0.113.50"; // public client
    private const string PhoneHeader = "MediaBrowser Client=\"Jellyfin Android\", Device=\"Pixel\", DeviceId=\"phone-1\", Version=\"1\", Token=\"x\"";
    private const string Body = """{"UserId":"aaaaaaaa-1111-2222-3333-444444444444","DeviceProfile":{"MaxStreamingBitrate":40000000,"MaxStaticBitrate":40000000}}""";

    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "abr-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeConfig _config = new();
    private readonly NetworkConfiguration _network = new();
    private readonly ServerConfiguration _server = new();
    private readonly Mock<INetworkManager> _networkManager = new();
    private readonly Mock<IUserManager> _userManager = new();
    private readonly ServiceProvider _services;

    public MiddlewareIntegrationTests()
    {
        _config.Current = new PluginConfiguration { UploadBudgetBps = 50_000_000, ReservePercent = 0 };
        _networkManager.Setup(n => n.IsInLocalNetwork(It.IsAny<IPAddress>()))
            .Returns<IPAddress>(ip => ip.ToString().StartsWith("192.0.2.", StringComparison.Ordinal) || ip.ToString().StartsWith("172.18.", StringComparison.Ordinal));

        var sessions = new Mock<ISessionManager>();
        sessions.SetupGet(s => s.Sessions).Returns([]);

        var serverConfig = new Mock<IServerConfigurationManager>();
        serverConfig.Setup(c => c.GetConfiguration("network")).Returns(_network);
        serverConfig.SetupGet(c => c.Configuration).Returns(_server);

        var paths = new Mock<IApplicationPaths>();
        paths.SetupGet(p => p.DataPath).Returns(_dataDir);

        var collection = new ServiceCollection();
        new PluginServiceRegistrator().RegisterServices(collection, Mock.Of<IServerApplicationHost>());
        collection.AddSingleton<IAdaptiveBitrateConfig>(_config);
        collection.AddSingleton(_networkManager.Object);
        collection.AddSingleton(sessions.Object);
        collection.AddSingleton(_userManager.Object);
        collection.AddSingleton(serverConfig.Object);
        collection.AddSingleton<IConfigurationManager>(serverConfig.Object);
        collection.AddSingleton(paths.Object);
        collection.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        collection.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        _services = collection.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        if (Directory.Exists(_dataDir))
        {
            Directory.Delete(_dataDir, true);
        }
    }

    [Fact]
    public async Task Remote_phone_request_is_capped_to_phone_maximum()
    {
        (string body, _) = await SendAsync(Remote);

        Assert.Contains("\"MaxStreamingBitrate\":5000000", body, StringComparison.Ordinal);
        Assert.Contains("\"MaxStaticBitrate\":5000000", body, StringComparison.Ordinal);
        AllocationDecision decision = Assert.Single(Stats.RecentDecisions());
        Assert.True(decision.Enforced);
        Assert.Equal("Phone", decision.DeviceClass);
        Assert.Equal(40_000_000, decision.ClientRequestedBps);
    }

    [Fact]
    public async Task Lan_request_is_untouched_and_not_recorded()
    {
        (string body, _) = await SendAsync(Lan);

        Assert.Equal(Body, body);
        Assert.Empty(Stats.RecentDecisions());
        Assert.Equal(1, Health.LocalRequests);
    }

    [Fact]
    public async Task Observe_only_records_but_does_not_rewrite()
    {
        _config.Current.ObserveOnly = true;

        (string body, _) = await SendAsync(Remote);

        Assert.Equal(Body, body);
        AllocationDecision decision = Assert.Single(Stats.RecentDecisions());
        Assert.False(decision.Enforced);
        Assert.Equal(5_000_000, decision.CapBps);
    }

    [Fact]
    public async Task Missing_upload_setting_never_enforces()
    {
        _config.Current.UploadBudgetBps = 0;

        (string body, _) = await SendAsync(Remote);

        Assert.Equal(Body, body);
        Assert.False(Assert.Single(Stats.RecentDecisions()).Enforced);
    }

    [Fact]
    public async Task Disabled_plugin_does_nothing()
    {
        _config.Current.Enabled = false;

        (string body, _) = await SendAsync(Remote);

        Assert.Equal(Body, body);
        Assert.Equal(0, Health.RemoteRequests + Health.LocalRequests);
    }

    [Fact]
    public async Task Internal_failure_lets_playback_continue_and_is_reported()
    {
        _networkManager.Setup(n => n.IsInLocalNetwork(It.IsAny<IPAddress>())).Throws(new InvalidOperationException("boom"));

        (string body, bool nextCalled) = await SendAsync(Remote);

        Assert.True(nextCalled);
        Assert.Equal(Body, body);
        Assert.Equal(1, Health.FailureCount);
        Assert.Contains("boom", Health.LastFailure!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jellyfin_per_user_remote_limit_is_respected()
    {
        var user = new User("viewer", "provider", "reset") { RemoteClientBitrateLimit = 3_000_000 };
        _userManager.Setup(u => u.GetUserById(Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444"))).Returns(user);

        (string body, _) = await SendAsync(Remote);

        Assert.Contains("\"MaxStreamingBitrate\":3000000", body, StringComparison.Ordinal);
        Assert.Equal("JellyfinLimit", Assert.Single(Stats.RecentDecisions()).Reason);
    }

    [Fact]
    public async Task Jellyfin_server_wide_remote_limit_is_respected()
    {
        _server.RemoteClientBitrateLimit = 2_000_000;

        (string body, _) = await SendAsync(Remote);

        Assert.Contains("\"MaxStreamingBitrate\":2000000", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Untrusted_reverse_proxy_is_detected()
    {
        (string body, _) = await SendAsync("172.18.0.2", forwardedFor: Remote);

        Assert.Equal(Body, body); // seen as LAN, so untouched (same as Jellyfin itself would treat it)
        Assert.NotNull(Health.UntrustedProxySeenUtc);
    }

    [Fact]
    public async Task Known_proxy_forwarded_client_is_treated_as_remote()
    {
        _network.KnownProxies = ["172.18.0.2"];

        (string body, _) = await SendAsync("172.18.0.2", forwardedFor: Remote);

        Assert.Contains("\"MaxStreamingBitrate\":5000000", body, StringComparison.Ordinal);
        Assert.Null(Health.UntrustedProxySeenUtc);
    }

    [Fact]
    public async Task Other_endpoints_are_not_touched()
    {
        (string body, _) = await SendAsync(Remote, path: "/Items/abc/Similar");

        Assert.Equal(Body, body);
        Assert.Equal(0, Health.RemoteRequests);
    }

    [Fact]
    public async Task Get_request_query_bitrate_is_lowered()
    {
        var context = NewContext(Remote, "GET", "/Items/abc/PlaybackInfo", null);
        context.Request.QueryString = new QueryString("?maxStreamingBitrate=40000000&userId=x");
        string? seenQuery = null;
        var middleware = ActivatorUtilities.CreateInstance<BitrateMiddleware>(_services, (RequestDelegate)(ctx =>
        {
            seenQuery = ctx.Request.QueryString.Value;
            return Task.CompletedTask;
        }));

        await middleware.InvokeAsync(context);

        Assert.Contains("maxStreamingBitrate=5000000", seenQuery, StringComparison.Ordinal);
    }

    [Fact]
    public void Stats_report_shows_mode_issues_and_failures()
    {
        _config.Current.UploadBudgetBps = 0;
        Health.RecordFailure(new InvalidOperationException("x"));

        StatsResponse report = _services.GetRequiredService<StatsReportBuilder>().Build();

        Assert.Equal("NeedsSetup", report.Mode);
        Assert.False(report.UploadConfigured);
        Assert.Contains(report.Issues, i => i.Field == nameof(PluginConfiguration.UploadBudgetBps));
        Assert.Equal(1, report.FailureCount);
    }

    [Fact]
    public async Task Proxy_warning_clears_once_the_proxy_is_trusted()
    {
        await SendAsync("172.18.0.2", forwardedFor: Remote);
        Assert.NotNull(_services.GetRequiredService<StatsReportBuilder>().Build().UntrustedProxyAddress);

        _network.KnownProxies = ["172.18.0.2"];

        Assert.Null(_services.GetRequiredService<StatsReportBuilder>().Build().UntrustedProxyAddress);
    }

    private StatsService Stats => _services.GetRequiredService<StatsService>();

    private PluginHealth Health => _services.GetRequiredService<PluginHealth>();

    private static DefaultHttpContext NewContext(string peer, string method, string path, string? body)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers.Authorization = PhoneHeader;
        if (body is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
            context.Request.ContentType = "application/json";
        }

        return context;
    }

    private async Task<(string Body, bool NextCalled)> SendAsync(string peer, string? forwardedFor = null, string path = "/Items/abc/PlaybackInfo")
    {
        DefaultHttpContext context = NewContext(peer, "POST", path, Body);
        if (forwardedFor is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        string seen = string.Empty;
        bool nextCalled = false;
        var middleware = ActivatorUtilities.CreateInstance<BitrateMiddleware>(_services, (RequestDelegate)(async ctx =>
        {
            nextCalled = true;
            using var reader = new StreamReader(ctx.Request.Body);
            seen = await reader.ReadToEndAsync();
        }));

        await middleware.InvokeAsync(context);
        return (seen, nextCalled);
    }

    private sealed class FakeConfig : IAdaptiveBitrateConfig
    {
        public PluginConfiguration Current { get; set; } = new();
    }
}
