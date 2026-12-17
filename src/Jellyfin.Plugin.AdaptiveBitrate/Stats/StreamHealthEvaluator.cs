namespace Jellyfin.Plugin.AdaptiveBitrate.Stats;

/// <summary>Judges whether a live stream respects the grant it was given.</summary>
public sealed class StreamHealthEvaluator
{
    /// <summary>Actual bitrate may exceed the grant by this factor before we call it "ignored" (bitrates fluctuate).</summary>
    public const double ToleranceFactor = 1.2;

    /// <summary>True when the stream runs clearly above its grant.</summary>
    /// <param name="currentBps">Actual bitrate.</param>
    /// <param name="grantBps">Grant, if any.</param>
    /// <returns>Whether the grant is exceeded.</returns>
    public bool ExceedsGrant(long currentBps, long? grantBps)
        => grantBps is long grant && grant > 0 && currentBps > grant * ToleranceFactor;
}
