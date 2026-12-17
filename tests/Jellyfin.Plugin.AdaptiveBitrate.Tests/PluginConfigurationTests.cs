using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class PluginConfigurationTests
{
    [Fact]
    public void PriorityForUserId_parses_guid_entries()
    {
        var config = new PluginConfiguration
        {
            DefaultUserPriority = 3,
            UserPriorities = new[]
            {
                "aaaaaaaa-1111-2222-3333-444444444444=10",
                "bbbbbbbb-1111-2222-3333-444444444444=5",
            },
        };

        Assert.Equal(10, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));
        Assert.Equal(5, config.PriorityForUserId("bbbbbbbb-1111-2222-3333-444444444444"));
        Assert.Equal(3, config.PriorityForUserId("cccccccc-1111-2222-3333-444444444444"));
    }

    [Fact]
    public void PriorityForUserId_is_case_insensitive()
    {
        var config = new PluginConfiguration
        {
            DefaultUserPriority = 0,
            UserPriorities = new[] { "AAAAAAAA-1111-2222-3333-444444444444=7" },
        };

        Assert.Equal(7, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));
    }

    [Fact]
    public void PriorityForUserId_falls_back_to_default()
    {
        var config = new PluginConfiguration { DefaultUserPriority = 2 };

        Assert.Equal(2, config.PriorityForUserId("some-guid"));
        Assert.Equal(2, config.PriorityForUserId(null));
        Assert.Equal(2, config.PriorityForUserId("   "));
    }

    [Fact]
    public void PriorityForUserId_tolerates_junk_lines()
    {
        var config = new PluginConfiguration
        {
            DefaultUserPriority = 1,
            UserPriorities = new[]
            {
                "not-a-valid-entry",
                "=42",
                "guid-without-value=",
                "aaaaaaaa-1111-2222-3333-444444444444=9",
                "aaaaaaaa-1111-2222-3333-444444444444=notanumber",
                "aaaaaaaa-1111-2222-3333-444444444444=12",
            },
        };

        Assert.Equal(12, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));
    }

    [Fact]
    public void PriorityForUserId_rebuilds_cache_when_entries_change()
    {
        var config = new PluginConfiguration
        {
            DefaultUserPriority = 0,
            UserPriorities = new[] { "aaaaaaaa-1111-2222-3333-444444444444=4" },
        };

        Assert.Equal(4, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));

        config.UserPriorities = new[] { "aaaaaaaa-1111-2222-3333-444444444444=8" };
        Assert.Equal(8, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));
    }

    [Fact]
    public void PriorityForUserId_matches_n_and_d_guid_formats()
    {
        var config = new PluginConfiguration { UserPriorities = ["aaaaaaaa111122223333444444444444=6"] };

        Assert.Equal(6, config.PriorityForUserId("aaaaaaaa-1111-2222-3333-444444444444"));
    }

    [Fact]
    public void Defaults_are_safe_for_a_fresh_install()
    {
        var config = new PluginConfiguration();

        Assert.True(config.Enabled);
        Assert.False(config.IsUploadConfigured);
        Assert.Equal(EnforcementMode.NeedsSetup, config.ResolveMode()); // nothing enforced until upload is set
        Assert.False(config.EnablePreemption); // opt-in
        Assert.Empty(config.UserPriorities); // priorities inert
        Assert.False(config.EnableTelemetry); // opt-in diagnostics
    }

    [Theory]
    [InlineData(false, 50_000_000, false, EnforcementMode.Disabled)]
    [InlineData(true, 0, false, EnforcementMode.NeedsSetup)]
    [InlineData(true, 0, true, EnforcementMode.NeedsSetup)]
    [InlineData(true, 50_000_000, true, EnforcementMode.ObserveOnly)]
    [InlineData(true, 50_000_000, false, EnforcementMode.Enforcing)]
    public void ResolveMode_covers_all_states(bool enabled, long upload, bool observe, EnforcementMode expected)
    {
        var config = new PluginConfiguration { Enabled = enabled, UploadBudgetBps = upload, ObserveOnly = observe };

        Assert.Equal(expected, config.ResolveMode());
    }

    [Theory]
    [InlineData(50_000_000, 20, 40_000_000)]
    [InlineData(50_000_000, 0, 50_000_000)]
    [InlineData(50_000_000, -5, 50_000_000)]
    [InlineData(50_000_000, 150, 5_000_000)]
    public void EffectiveBudget_applies_clamped_reserve(long upload, int reserve, long expected)
    {
        var config = new PluginConfiguration { UploadBudgetBps = upload, ReservePercent = reserve };

        Assert.Equal(expected, config.EffectiveBudgetBps);
    }

    [Fact]
    public void Floor_above_ceiling_is_clamped_to_ceiling()
    {
        var config = new PluginConfiguration { CeilingPhoneBps = 4_000_000, FloorPhoneBps = 9_000_000 };

        Assert.Equal(4_000_000, config.FloorFor(DeviceClass.Phone));
    }

    [Fact]
    public void Unknown_devices_are_uncapped_per_device_when_not_treated_as_web()
    {
        var config = new PluginConfiguration { TreatUnknownAsWeb = false };

        Assert.Equal(PluginConfiguration.UnlimitedBudgetBps, config.CeilingFor(DeviceClass.Unknown));
        Assert.Equal(0, config.FloorFor(DeviceClass.Unknown));
    }
}
