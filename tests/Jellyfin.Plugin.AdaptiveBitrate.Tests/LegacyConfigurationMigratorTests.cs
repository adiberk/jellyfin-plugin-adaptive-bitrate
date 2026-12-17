using System.Xml.Linq;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class LegacyConfigurationMigratorTests
{
    private const string Legacy = """
        <?xml version="1.0" encoding="utf-8"?>
        <PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
          <Enabled>true</Enabled>
          <UploadBudgetBps>50000000</UploadBudgetBps>
          <ReserveBps>5000000</ReserveBps>
          <WeightTv>4</WeightTv>
          <PreferDirectPlay>true</PreferDirectPlay>
          <EnableTelemetry>true</EnableTelemetry>
        </PluginConfiguration>
        """;

    private readonly LegacyConfigurationMigrator _migrator = new();

    [Fact]
    public void Converts_absolute_reserve_to_percentage_and_drops_obsolete_fields()
    {
        XElement root = XDocument.Parse(_migrator.Migrate(Legacy)!).Root!;

        Assert.Equal("10", root.Element("ReservePercent")!.Value);
        Assert.Null(root.Element("ReserveBps"));
        Assert.Null(root.Element("WeightTv"));
        Assert.Null(root.Element("PreferDirectPlay"));
        Assert.Equal("50000000", root.Element("UploadBudgetBps")!.Value);
        Assert.Equal("true", root.Element("EnableTelemetry")!.Value);
    }

    [Fact]
    public void Missing_reserve_becomes_zero_percent_to_keep_1x_behaviour()
    {
        const string xml = "<PluginConfiguration><UploadBudgetBps>45000000</UploadBudgetBps></PluginConfiguration>";

        XElement root = XDocument.Parse(_migrator.Migrate(xml)!).Root!;

        Assert.Equal("0", root.Element("ReservePercent")!.Value);
    }

    [Fact]
    public void Existing_reserve_percent_is_left_alone()
    {
        const string xml = "<PluginConfiguration><ReservePercent>25</ReservePercent></PluginConfiguration>";

        Assert.Equal("25", XDocument.Parse(_migrator.Migrate(xml)!).Root!.Element("ReservePercent")!.Value);
    }

    [Fact]
    public void Garbage_returns_null()
    {
        Assert.Null(_migrator.Migrate("not xml"));
    }
}
