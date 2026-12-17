using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class ConfigurationValidatorTests
{
    private readonly ConfigurationValidator _validator = new();

    private static PluginConfiguration Valid() => new() { UploadBudgetBps = 40_000_000 };

    [Fact]
    public void Defaults_with_upload_set_have_no_issues()
    {
        Assert.Empty(_validator.Validate(Valid()));
    }

    [Fact]
    public void Fresh_install_warns_that_upload_is_not_set()
    {
        ConfigurationIssue issue = Assert.Single(_validator.Validate(new PluginConfiguration()));

        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(nameof(PluginConfiguration.UploadBudgetBps), issue.Field);
    }

    [Fact]
    public void Disabled_plugin_does_not_nag_about_upload()
    {
        Assert.Empty(_validator.Validate(new PluginConfiguration { Enabled = false }));
    }

    [Fact]
    public void Floor_above_ceiling_is_an_error()
    {
        PluginConfiguration config = Valid();
        config.FloorPhoneBps = 9_000_000;
        config.CeilingPhoneBps = 5_000_000;

        ConfigurationIssue issue = Assert.Single(_validator.Validate(config));

        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(nameof(PluginConfiguration.FloorPhoneBps), issue.Field);
    }

    [Fact]
    public void Ceiling_above_shareable_upload_is_a_warning()
    {
        PluginConfiguration config = Valid();
        config.UploadBudgetBps = 10_000_000; // 8.5 Mbps shareable with 15% reserve

        IReadOnlyList<ConfigurationIssue> issues = _validator.Validate(config);

        Assert.Contains(issues, i => i.Field == nameof(PluginConfiguration.CeilingTvBps) && i.Severity == IssueSeverity.Warning);
        Assert.DoesNotContain(issues, i => i.Field == nameof(PluginConfiguration.CeilingPhoneBps));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(91)]
    public void Reserve_out_of_range_is_an_error(int reserve)
    {
        PluginConfiguration config = Valid();
        config.ReservePercent = reserve;

        Assert.Contains(_validator.Validate(config), i => i.Field == nameof(PluginConfiguration.ReservePercent));
    }

    [Fact]
    public void Preemption_without_priority_differences_warns_it_will_never_trigger()
    {
        PluginConfiguration config = Valid();
        config.EnablePreemption = true;

        Assert.Contains(_validator.Validate(config), i => i.Field == nameof(PluginConfiguration.EnablePreemption));

        config.UserPriorities = ["aaaaaaaa-1111-2222-3333-444444444444=5"];
        Assert.DoesNotContain(_validator.Validate(config), i => i.Field == nameof(PluginConfiguration.EnablePreemption));
    }

    [Fact]
    public void Zero_ceiling_is_an_error()
    {
        PluginConfiguration config = Valid();
        config.CeilingWebBps = 0;

        Assert.Contains(_validator.Validate(config), i => i.Field == nameof(PluginConfiguration.CeilingWebBps) && i.Severity == IssueSeverity.Error);
    }
}
