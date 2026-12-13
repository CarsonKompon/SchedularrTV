namespace SchedularrTV.Core.Configuration;

/// <summary>Sources are library item IDs or exact library paths. All offsets are measured from file start.</summary>
public sealed class PackageShow
{
    public string? Intro { get; set; }
    public string? Credits { get; set; }
    /// <summary>Last Easy Mode choices. The saved episodes, including manual edits, are what air.</summary>
    public PackageRecipe? Recipe { get; set; }
    public List<PackageEpisode> Episodes { get; set; } = [];
}

public sealed class PackageRecipe
{
    public List<string> SeriesIds { get; set; } = [];
    public int SegmentsPerEpisode { get; set; } = 3;
    /// <summary>When set, group whole segments by runtime instead of count. Includes the wrapper clips.</summary>
    public TimeSpan? TargetDuration { get; set; }
    public int EpisodesPerSeason { get; set; } = 13;
    public bool IncludeSpecials { get; set; }
}

public sealed class PackageEpisode
{
    public int Season { get; set; } = 1;
    public int Number { get; set; } = 1;
    public string? Title { get; set; }
    public string? Intro { get; set; }
    public string? Credits { get; set; }
    public List<PackagePart> Parts { get; set; } = [];
}

public enum PackageIntro { Full, Condensed, Replace, Skip }

public sealed class PackagePart
{
    public string Source { get; set; } = "";
    public string? Title { get; set; }
    public TimeSpan? Start { get; set; }
    public TimeSpan? End { get; set; }
    public PackageIntro Intro { get; set; }
    public TimeSpan? IntroEnd { get; set; }
    public TimeSpan? KeepIntro { get; set; }
    public string? Replacement { get; set; }
    public TimeSpan? CreditsStart { get; set; }
    public bool Link { get; set; }

    // The editor and scheduler use the same checks. File length is known only after library lookup.
    public string? Problem(TimeSpan? duration = null)
    {
        TimeSpan start = Start ?? TimeSpan.Zero;
        TimeSpan? end = End ?? duration;
        if (string.IsNullOrWhiteSpace(Source)) return "Choose a source.";
        if (start < TimeSpan.Zero || end <= start || end > duration) return "The selected range must be inside the source and have positive length.";
        if (CreditsStart <= start || CreditsStart >= end) return "Credits must start inside the selected range.";
        if (Intro == PackageIntro.Full) return null;
        if (IntroEnd is null || IntroEnd <= start || IntroEnd >= (CreditsStart ?? end))
            return "Set the end of the original intro inside the segment, before any credits.";
        if (Intro == PackageIntro.Condensed && (KeepIntro is null || KeepIntro <= TimeSpan.Zero || KeepIntro >= IntroEnd - start))
            return "The retained intro must be shorter than the original and longer than zero.";
        if (Intro == PackageIntro.Replace && string.IsNullOrWhiteSpace(Replacement)) return "Choose a replacement intro.";
        return null;
    }
}
