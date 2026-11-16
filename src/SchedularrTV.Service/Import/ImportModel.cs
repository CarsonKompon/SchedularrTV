namespace SchedularrTV.Service.Import;

/// <summary>Where an import comes from.</summary>
public enum ImportSource
{
    ErsatzTv,
    Tunarr
}

/// <summary>How the other app played a set of programmes, as near as SchedularrTV has it.</summary>
public enum ImportedOrder
{
    /// <summary>Not said: the importer picks (season and episode order for a show, shuffled otherwise).</summary>
    Default,
    Chronological,
    SeasonEpisode,
    Shuffle,
    Random
}

/// <summary>
/// One programme as the other app knows it: its media server's id (when it came from Jellyfin), its file, and enough of
/// its metadata to find it another way (by show, season and episode, or a film's title and year).
/// </summary>
public sealed record ImportedMedia(
    string? JellyfinId,
    string? Path,
    string Title,
    string? Show = null,
    string? ShowJellyfinId = null,
    int? Season = null,
    int? Episode = null,
    bool IsMovie = false,
    int? Year = null,
    TimeSpan Duration = default);

/// <summary>What a slot or rotation plays, from the other app.</summary>
public enum ImportedContentKind
{
    /// <summary>A whole show (optionally some of its seasons).</summary>
    Show,

    /// <summary>A list of particular programmes (a collection, a custom show, single films or episodes).</summary>
    Items,

    /// <summary>Every film.</summary>
    AllMovies,

    /// <summary>Several of the others together (a multi-collection).</summary>
    Group,

    /// <summary>Something that can't be brought over (a smart collection's search, a playlist): noted, then skipped.</summary>
    Unsupported
}

public sealed class ImportedContent
{
    public ImportedContentKind Kind { get; init; }

    /// <summary>What the other app called it (a show's title, a collection's name).</summary>
    public string Name { get; init; } = string.Empty;

    public string? ShowJellyfinId { get; init; }

    public List<int> Seasons { get; init; } = [];

    public List<ImportedMedia> Items { get; init; } = [];

    public List<ImportedContent> Children { get; init; } = [];

    public ImportedOrder Order { get; init; }

    /// <summary>How often it comes up in a rotation, relative to the rest.</summary>
    public double Weight { get; set; } = 1;

    /// <summary>A collection to keep under this name (an ErsatzTV collection, a Tunarr custom show), shared by the channels using it.</summary>
    public string? CollectionName { get; init; }

    /// <summary>For <see cref="ImportedContentKind.Unsupported"/>: why.</summary>
    public string? Problem { get; init; }

    /// <summary>The same content with another weight (a shared collection is used by many items, each its own way).</summary>
    public ImportedContent WithWeight(double weight) => new()
    {
        Kind = Kind, Name = Name, ShowJellyfinId = ShowJellyfinId, Seasons = Seasons, Items = Items, Children = Children, Order = Order,
        CollectionName = CollectionName, Problem = Problem, Weight = weight
    };

    /// <summary>The same content played another way.</summary>
    public ImportedContent WithOrder(ImportedOrder order) => new()
    {
        Kind = Kind, Name = Name, ShowJellyfinId = ShowJellyfinId, Seasons = Seasons, Items = Items, Children = Children, Order = order,
        CollectionName = CollectionName, Problem = Problem, Weight = Weight
    };

    public static ImportedContent ForShow(string title, string? jellyfinId = null, IEnumerable<int>? seasons = null, ImportedOrder order = ImportedOrder.Default) =>
        new() { Kind = ImportedContentKind.Show, Name = title, ShowJellyfinId = jellyfinId, Seasons = [.. seasons ?? []], Order = order };

    public static ImportedContent Unsupported(string name, string problem) => new() { Kind = ImportedContentKind.Unsupported, Name = name, Problem = problem };
}

/// <summary>A time in the day (or week) the other app always played something at, until the next one.</summary>
/// <param name="Days">The days it's on; empty for every day.</param>
/// <param name="Length">How long it runs when the other app said; else until the next slot.</param>
public sealed record ImportedSlot(TimeSpan Start, ImportedContent Content, IReadOnlyList<DayOfWeek> Days, TimeSpan? Length = null);

/// <summary>One of the other app's channels.</summary>
public sealed class ImportedChannel
{
    public required string SourceId { get; init; }

    public required string Name { get; init; }

    /// <summary>Its number; a fractional ErsatzTV number (5.1) is rounded down.</summary>
    public int Number { get; init; }

    public string? Group { get; init; }

    /// <summary>Its logo: a web address, or a file on this computer.</summary>
    public string? Logo { get; init; }

    /// <summary>Played at set times.</summary>
    public List<ImportedSlot> Slots { get; } = [];

    /// <summary>Played round and round (between the slots, or all day without any).</summary>
    public List<ImportedContent> Rotation { get; } = [];

    /// <summary>Played in the breaks (an ErsatzTV filler preset, a Tunarr filler list).</summary>
    public List<ImportedMedia> Filler { get; } = [];

    /// <summary>
    /// The watermarks and graphics elements the other app showed over it (ErsatzTV only), shared with
    /// <see cref="ImportedSchedule.Graphics"/>. Brought over as overlays only when asked for.
    /// </summary>
    public List<ImportedGraphic> Graphics { get; } = [];

    /// <summary>What didn't come over of its graphics as they were, in words (shown only when they're kept).</summary>
    public List<string> GraphicsNotes { get; } = [];

    /// <summary>What didn't come over as it was, in words.</summary>
    public List<string> Notes { get; } = [];
}

/// <summary>Everything read from the other app.</summary>
public sealed class ImportedSchedule
{
    public required ImportSource Source { get; init; }

    public required string From { get; init; }

    public List<ImportedChannel> Channels { get; } = [];

    /// <summary>Every watermark and graphics element the other app has, used by a channel or not (ErsatzTV only).</summary>
    public List<ImportedGraphic> Graphics { get; } = [];

    public List<string> Warnings { get; } = [];
}

/// <summary>What an imported graphic draws.</summary>
public enum ImportedGraphicKind
{
    /// <summary>A picture (or animated picture) at a corner or edge: an ErsatzTV watermark or image element.</summary>
    Picture,

    /// <summary>Text in a box: an ErsatzTV text element.</summary>
    Text,

    /// <summary>A video with transparency: an ErsatzTV motion element.</summary>
    Video,

    /// <summary>Something that can't be brought over (a subtitle or script element): noted, then skipped.</summary>
    Unsupported
}

/// <summary>
/// One of ErsatzTV's watermarks or graphics elements, as plainly as SchedularrTV needs it to make an overlay: what it
/// shows, where, how big, how see-through, and when.
/// </summary>
public sealed class ImportedGraphic
{
    /// <summary>Unique in its database: <c>watermark:3</c>, <c>element:7</c>.</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }

    /// <summary>What it was in ErsatzTV, in words ("Watermark", "Text element"…).</summary>
    public required string Source { get; init; }

    public ImportedGraphicKind Kind { get; init; }

    /// <summary>True for a watermark (a screen bug), false for a graphics element.</summary>
    public bool IsWatermark { get; init; }

    /// <summary>The picture or video on this computer; null when it's the channel's logo or couldn't be found.</summary>
    public string? File { get; set; }

    /// <summary>Shows the channel's logo rather than a file of its own.</summary>
    public bool UsesChannelLogo { get; init; }

    /// <summary>One of the overlay anchors: <c>bottom_right</c>, <c>top_center</c>…</summary>
    public string Anchor { get; set; } = "bottom_right";

    /// <summary>Width as a percent of the picture's; null for the file's own size.</summary>
    public double? WidthPercent { get; set; }

    public double MarginXPercent { get; set; }

    public double MarginYPercent { get; set; }

    /// <summary>0 to 100.</summary>
    public double Opacity { get; set; } = 100;

    /// <summary>Kept inside the programme's picture when it's letterboxed or pillarboxed.</summary>
    public bool InsidePicture { get; set; }

    /// <summary>Off in ErsatzTV (a watermark whose mode is None).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Shown every <see cref="EveryMinutes"/> by the clock for <see cref="DurationSeconds"/>, rather than all the time.</summary>
    public bool Intermittent { get; set; }

    public double EveryMinutes { get; set; } = 15;

    public double DurationSeconds { get; set; } = 15;

    /// <summary>Comes in this long after the programme starts (a motion element's start), rather than all the time.</summary>
    public double? StartSeconds { get; set; }

    /// <summary>A video starts over when it runs out; false holds its last frame.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>Higher draws on top.</summary>
    public int ZIndex { get; set; }

    // --- Text ---

    /// <summary>May hold the overlay tokens ({title}, {episode}, {year}, {channel}).</summary>
    public string? Text { get; set; }

    public string? FontFamily { get; set; }

    /// <summary>In pixels of a 1920×1080 picture.</summary>
    public float? FontSize { get; set; }

    public int? FontWeight { get; set; }

    public bool Italic { get; set; }

    /// <summary>#rrggbb.</summary>
    public string? Color { get; set; }

    /// <summary>left, center or right.</summary>
    public string Align { get; set; } = "left";

    public bool WordWrap { get; set; }

    /// <summary>A halo round the letters, as an outline.</summary>
    public string? OutlineColor { get; set; }

    public float? OutlineWidth { get; set; }

    /// <summary>For <see cref="ImportedGraphicKind.Unsupported"/>: why.</summary>
    public string? Problem { get; set; }

    /// <summary>What didn't come over exactly, in words.</summary>
    public List<string> Notes { get; } = [];
}
