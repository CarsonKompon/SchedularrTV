using SchedularrTV.Core.Configuration;

namespace SchedularrTV.Service.Import;

/// <summary>
/// Turns another app's watermarks and graphics elements into a channel's own settings as it's imported. Registered by
/// the plugin that shows them (Overlays); with none installed, they can't be kept.
/// </summary>
public interface IImportedGraphicsHandler
{
    /// <summary>
    /// Sets <paramref name="channel"/> up to show <paramref name="source"/>'s graphics. <paramref name="logoFile"/> is
    /// the source channel's logo on this computer, for a watermark that shows it. Returns how many were brought over
    /// and what didn't come over as it was.
    /// </summary>
    Task<(int Added, IReadOnlyList<string> Notes)> ApplyAsync(ChannelConfig channel, ImportedChannel source, string? logoFile,
        CancellationToken cancellationToken = default);
}
