namespace SchedularrTV.Core.Publishing;

/// <summary>Whether anyone is currently tuned to a channel on the playout target.</summary>
public interface IChannelViewers
{
    /// <summary>Null when the playout target cannot tell, so callers should assume someone might be.</summary>
    bool? IsWatched(int channelNumber);

    /// <summary>
    /// The channels someone is tuned to right now, for background work that has nothing to do with them to wait for
    /// (so their live encodes get the processor). Channels kept on around the clock are left out: they're encoding
    /// whether anyone watches or not, and waiting for them would mean waiting forever. Null when the playout target
    /// cannot tell; background work then just carries on.
    /// </summary>
    IReadOnlyCollection<int>? TunedIn() => null;
}
