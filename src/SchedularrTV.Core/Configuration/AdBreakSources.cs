namespace SchedularrTV.Core.Configuration;

/// <summary>
/// One folder an ad break draws ads, bumpers or filler from, as a build sees it: everything below
/// <paramref name="Folder"/> except what's below <paramref name="Excluded"/> (folders inside it given another job).
/// </summary>
/// <param name="Seasonal">Clips filed under a month, season, holiday or date folder only play then.</param>
public sealed record AdPoolSource(string Folder, IReadOnlyList<AdSourceMatch> Excluded, bool Seasonal, AdSourceScope? Scope = null,
    AdSeason? Calendar = null)
{
    // Applied before pooling so mixed bumpers never inherit an ad's length limits.
    public TimeSpan? MinAdLength { get; init; }
    public TimeSpan? MaxAdLength { get; init; }
}

public readonly record struct AdSourceMatch(string Path, AdSourceScope? Scope)
{
    public static implicit operator AdSourceMatch(string path) => new(path, null);
    public string Pattern => AdBreakPaths.SourcePattern(Path, Scope);
    public bool Includes(string path) => AdBreakPaths.Includes(Path, Scope, path);
}

/// <summary>One folder of promos, as a build sees it. See <see cref="AdBreakPromo"/> for what the flags mean.</summary>
/// <param name="Type">
/// For a folder of promos sorted by type (<see cref="AdBreakPromoRoot"/>): only clips under a folder named for this
/// promo type count, and that folder isn't read as the show. Null for a folder holding one type only.
/// </param>
/// <param name="Seasonal">
/// When set, folders named for a month, season, holiday or date only count then (and aren't read as the show).
/// </param>
/// <param name="AnyMovieFolder">The show folder holding clips for any movie; null is "Any Movie".</param>
/// <param name="RatingFolders">Show folders holding clips for any programme with certain ratings.</param>
public sealed record PromoFolderSource(
    string Folder,
    IReadOnlyList<AdSourceMatch> Excluded,
    bool PerShow,
    bool AnyShow,
    bool Times,
    bool Days,
    string AnyShowFolder,
    AdPromoType? Type = null,
    SchedularrTV.Core.Temporal.TemporalTagOptions? Seasonal = null,
    string? AnyMovieFolder = null,
    IReadOnlyList<AdPromoRatingFolder>? RatingFolders = null,
    AdSourceScope? Scope = null)
{
    /// <summary>The "any movie" folder's name as used: <see cref="AnyMovieFolder"/>, or "Any Movie".</summary>
    public string AnyMovie => string.IsNullOrWhiteSpace(AnyMovieFolder) ? AdBreakConfig.DefaultAnyMovieFolder : AnyMovieFolder;

    /// <summary>The rating folder named <paramref name="show"/> (as a clip's show is read from its folders), if it's one.</summary>
    public AdPromoRatingFolder? RatingFolder(string? show) =>
        show is null ? null : RatingFolders?.FirstOrDefault(folder => folder.IsComplete && string.Equals(folder.Folder.Trim(), show, StringComparison.OrdinalIgnoreCase));
}
