using System.Globalization;
using System.Xml.Linq;

namespace Jellyfin.Plugin.AdaptiveBitrate.Configuration;

/// <summary>
/// Carries settings over from pre-release builds, which stored them in <c>AdaptiveBitrate.xml</c> with an absolute
/// <c>ReserveBps</c> instead of <see cref="PluginConfiguration.ReservePercent"/>. Pure XML transform.
/// </summary>
public sealed class LegacyConfigurationMigrator
{
    /// <summary>File name used by pre-release builds (assembly was named AdaptiveBitrate).</summary>
    public const string LegacyFileName = "AdaptiveBitrate.xml";

    /// <summary>Convert a pre-release configuration document into the current shape.</summary>
    /// <param name="legacyXml">Contents of the pre-release file.</param>
    /// <returns>Migrated XML, or null when the input isn't a usable configuration document.</returns>
    public string? Migrate(string legacyXml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(legacyXml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        XElement? root = document.Root;
        if (root is null)
        {
            return null;
        }

        XNamespace ns = root.Name.Namespace;
        if (root.Element(ns + nameof(PluginConfiguration.ReservePercent)) is null)
        {
            // Pre-release builds treated UploadBudgetBps as the already-reduced usable budget; keep that meaning by converting
            // any absolute reserve to a percentage (0 when there was none) instead of applying the new 15% default.
            long budget = ReadLong(root.Element(ns + nameof(PluginConfiguration.UploadBudgetBps)));
            long reserve = ReadLong(root.Element(ns + "ReserveBps"));
            int percent = budget > 0 && reserve > 0
                ? (int)Math.Clamp(Math.Round(reserve * 100d / budget), 0, PluginConfiguration.MaxReservePercent)
                : 0;
            root.Add(new XElement(ns + nameof(PluginConfiguration.ReservePercent), percent.ToString(CultureInfo.InvariantCulture)));
        }

        // Telemetry was on by default in pre-release builds; an explicit value in the file is kept as-is by the serializer.
        foreach (string obsolete in (string[])["ReserveBps", "WeightTv", "WeightTablet", "WeightPhone", "WeightWeb", "PreferDirectPlay"])
        {
            root.Element(ns + obsolete)?.Remove();
        }

        return document.Declaration is null
            ? document.ToString()
            : document.Declaration + Environment.NewLine + document;
    }

    private static long ReadLong(XElement? element)
        => element is not null && long.TryParse(element.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
}
