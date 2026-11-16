using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Query;
using SchedularrTV.Service.Editor;

namespace SchedularrTV.Service.Import;

/// <summary>What an import added: channels, the overlays brought over with them, and what didn't come over as it was.</summary>
public sealed record ImportOutcome(int Channels, int Overlays, IReadOnlyList<string> Notes);

/// <summary>
/// Brings another app's channels into the schedule: reads ErsatzTV's or Tunarr's database, works out each channel
/// against the library, and adds the chosen ones (with their shared collections and logos) to the editor's working
/// copy, ready to save.
/// </summary>
public sealed class ChannelImporter(
    ConfigEditor editor,
    IMediaLibrary library,
    LogoStore logos,
    ILogger<ChannelImporter> logger,
    IEnumerable<IImportedGraphicsHandler> graphicsHandlers)
{
    private readonly IReadOnlyList<IImportedGraphicsHandler> _graphicsHandlers = [.. graphicsHandlers];

    /// <summary>Whether something installed (the Overlays plugin) can keep ErsatzTV's watermarks and graphics elements.</summary>
    public bool CanKeepGraphics => _graphicsHandlers.Count > 0;

    /// <summary>The first place the app keeps its data that exists on this computer, if any.</summary>
    public static string? Find(ImportSource source) =>
        (source == ImportSource.ErsatzTv ? ErsatzTvImporter.LikelyPaths() : TunarrImporter.LikelyPaths())
        .FirstOrDefault(path => File.Exists(source == ImportSource.ErsatzTv ? ErsatzTvImporter.ResolvePath(path) : TunarrImporter.ResolvePath(path)));

    /// <summary>Reads the app's channels. Throws when the file isn't there or isn't its database.</summary>
    public ImportedSchedule Read(ImportSource source, string path)
    {
        ImportedSchedule schedule = source == ImportSource.ErsatzTv ? ErsatzTvImporter.Read(path.Trim().Trim('"')) : TunarrImporter.Read(path.Trim().Trim('"'));
        logger.LogInformation("Read {Count} channel(s) from {Source} at {Path}.", schedule.Channels.Count, source, schedule.From);
        return schedule;
    }

    /// <summary>Each channel worked out against the library as it is now (which is read first, when it hasn't been).</summary>
    public async Task<ImportPlan> PlanAsync(ImportedSchedule schedule, IEnumerable<string>? onlyChannels = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<MediaItem> items = await library.SearchAsync(QueryExpression.All, cancellationToken).ConfigureAwait(false);
        return new ImportTranslator(items).Plan(schedule, editor.Working, onlyChannels);
    }

    /// <summary>
    /// Adds the plan's channels (the ones with something to play) and the collections they use to the editor, copying
    /// logo files in with the app's own (served from <paramref name="baseUri"/>). Returns how many channels were added.
    /// </summary>
    public async Task<int> ApplyAsync(ImportPlan plan, string baseUri, CancellationToken cancellationToken = default) =>
        (await ApplyAsync(plan, baseUri, keepGraphics: false, cancellationToken).ConfigureAwait(false)).Channels;

    /// <summary>
    /// As <see cref="ApplyAsync(ImportPlan, string, CancellationToken)"/>; with <paramref name="keepGraphics"/>, each
    /// channel's watermarks and graphics elements come too, as overlays (when the Overlays plugin is installed).
    /// </summary>
    public async Task<ImportOutcome> ApplyAsync(ImportPlan plan, string baseUri, bool keepGraphics, CancellationToken cancellationToken = default)
    {
        SchedulerConfig working = editor.Working;
        int overlays = 0;
        List<string> notes = [];
        HashSet<string> used = new(plan.Channels.Where(channel => channel.Channel is not null)
            .SelectMany(channel => Collections(channel.Channel!)), StringComparer.OrdinalIgnoreCase);
        foreach ((string key, ContentSelector collection) in plan.Collections)
        {
            if (used.Contains(key))
            {
                working.GlobalCollections[key] = collection;
            }
        }

        int added = 0;
        foreach (ImportedChannelPlan channel in plan.Channels)
        {
            if (channel.Channel is not { } config)
            {
                continue;
            }

            if (channel.LogoFile is { } file)
            {
                try
                {
                    await using FileStream content = File.OpenRead(file);
                    config.Logo = await logos.SaveAsync(config.Id, file + Extension(file), content, baseUri, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    logger.LogWarning("Couldn't bring over {Channel}'s logo from {File}: {Message}", config.Name, file, ex.Message);
                }
            }

            if (keepGraphics && channel.Source.Graphics.Count > 0)
            {
                (int count, IReadOnlyList<string> said) = await KeepGraphicsAsync(config, channel, cancellationToken).ConfigureAwait(false);
                overlays += count;
                notes.AddRange(said.Select(note => $"{config.Name}: {note}"));
            }

            working.Channels.Add(config);
            added++;
        }

        if (added > 0)
        {
            editor.MarkDirty();
        }

        return new ImportOutcome(added, overlays, notes);
    }

    private async Task<(int Added, IReadOnlyList<string> Notes)> KeepGraphicsAsync(ChannelConfig config, ImportedChannelPlan channel, CancellationToken cancellationToken)
    {
        if (_graphicsHandlers.Count == 0)
        {
            return (0, ["Its watermarks and graphics elements weren't kept: install the Overlays plugin to bring them over."]);
        }

        // The source's own logo file (not the copy just made, which is served by address), for watermarks that show it.
        string? logo = channel.LogoFile ?? (channel.Source.Logo is { } source && File.Exists(source) ? source : null);
        int added = 0;
        List<string> notes = [.. channel.Source.GraphicsNotes];
        foreach (IImportedGraphicsHandler handler in _graphicsHandlers)
        {
            try
            {
                (int count, IReadOnlyList<string> said) = await handler.ApplyAsync(config, channel.Source, logo, cancellationToken).ConfigureAwait(false);
                added += count;
                notes.AddRange(said);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                logger.LogWarning("Couldn't bring over {Channel}'s graphics: {Message}", config.Name, ex.Message);
                notes.Add($"Its graphics couldn't be brought over: {ex.Message}");
            }
        }

        return (added, notes);
    }

    private static IEnumerable<string> Collections(ChannelConfig channel) =>
        new[] { channel.BaseRotation }.Concat(channel.Blocks.SelectMany(block => block.Shows)).Select(selector => selector?.Collection).OfType<string>();

    /// <summary>
    /// The extension to add to a picture ErsatzTV cached under a hash with no extension (its first bytes say which it
    /// is); empty when the file already has one.
    /// </summary>
    public static string Extension(string file)
    {
        if (Path.GetExtension(file) is { Length: > 1 } known && known.Length <= 5)
        {
            return string.Empty;
        }

        Span<byte> head = stackalloc byte[12];
        using FileStream stream = File.OpenRead(file);
        int read = stream.Read(head);
        return read >= 4 && head[0] == 0x89 && head[1] == 0x50 ? ".png"
            : read >= 3 && head[0] == 0xFF && head[1] == 0xD8 ? ".jpg"
            : read >= 3 && head[0] == 0x47 && head[1] == 0x49 ? ".gif"
            : read >= 12 && head[8] == 0x57 && head[9] == 0x45 ? ".webp"
            : ".png";
    }
}
