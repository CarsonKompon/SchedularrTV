using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Query;

namespace SchedularrTV.Core.Scheduling;

/// <summary>Assembles virtual episodes. Keep the edits on the item until playout so ordering,
/// gap fitting, mid-rolls and the guide all see the same programme and runtime.</summary>
public sealed class PackageLibrary
{
    private readonly Dictionary<string, MediaItem> _sources = new(StringComparer.Ordinal);

    public PackageLibrary(IEnumerable<MediaItem> items)
    {
        foreach (var item in items)
        {
            _sources[item.Id] = item;
            if (item.Path is { Length: > 0 } path) _sources.TryAdd(path, item);
        }
    }

    public MediaItem? Find(string? key) => key is null ? null : _sources.GetValueOrDefault(key);

    private MediaItem Require(string key) => Find(key) is { Duration.Ticks: > 0 } item
        ? item : throw new InvalidDataException($"Missing source or unknown duration: {key}");

    private void Append(List<MediaSlice> slices, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        var source = Require(key);
        slices.Add(new(source, TimeSpan.Zero, source.Duration));
    }

    private string Cut(PackagePart part, List<MediaSlice> body, List<MediaSlice> credits)
    {
        if (string.IsNullOrWhiteSpace(part.Source)) throw new InvalidDataException("Choose a source for each segment.");
        var source = Require(part.Source);
        if (part.Problem(source.Duration) is { } error) throw new InvalidDataException($"{source.Title}: {error}");
        TimeSpan start = part.Start ?? TimeSpan.Zero;
        TimeSpan end = part.End ?? source.Duration;
        if (part.Intro != PackageIntro.Full)
        {
            if (part.Intro == PackageIntro.Condensed) body.Add(new(source, start, part.KeepIntro!.Value));
            if (part.Intro == PackageIntro.Replace) Append(body, part.Replacement);
            start = part.IntroEnd!.Value;
        }
        if (part.CreditsStart is { } at)
        {
            credits.Add(new(source, at, end - at));
            end = at;
        }
        body.Add(new(source, start, end - start));
        return string.IsNullOrWhiteSpace(part.Title) ? source.Title : part.Title;
    }

    public MediaItem Episode(string name, PackageShow show, PackageEpisode episode)
    {
        List<MediaSlice> slices = [], credits = [];
        List<string> features = [];
        Append(slices, episode.Intro ?? show.Intro);
        foreach (var part in episode.Parts)
        {
            string title = Cut(part, slices, credits);
            if (!part.Link) features.Add(title);
        }
        slices.AddRange(credits);
        Append(slices, episode.Credits ?? show.Credits);
        string lineup = string.Join(" / ", features);
        return Create(name, episode, slices, string.IsNullOrWhiteSpace(episode.Title) ? lineup : episode.Title, lineup);
    }

    private static MediaItem Create(string name, PackageEpisode episode, List<MediaSlice> slices,
        string title, string overview, int? part = null)
    {
        string series = $"package:{name}";
        string id = $"{series}:{episode.Season}:{episode.Number}";
        return new MediaItem
        {
            Id = part is null ? id : $"{id}:part:{part}",
            SeriesId = series, SeriesName = name, SeasonNumber = episode.Season, EpisodeNumber = episode.Number,
            Kind = MediaKind.Episode, Title = title, Overview = overview,
            Duration = TimeSpan.FromTicks(slices.Sum(slice => slice.Duration.Ticks)),
            Slices = slices, PackagePartNumber = part,
            Attributes = new Dictionary<string, string> { [part is null ? "package" : "package_segments"] = name }
        };
    }

    public IReadOnlyList<MediaItem> Build(string name, PackageShow show, bool segments, Action<string> warn)
    {
        List<MediaItem> items = [];
        foreach (var episode in show.Episodes)
        {
            string label = $"{name} S{episode.Season}E{episode.Number}";
            if (!segments)
            {
                try { items.Add(Episode(name, show, episode)); }
                catch (InvalidDataException ex) { warn($"{label} skipped: {ex.Message}"); }
                continue;
            }

            // Standalone features keep their own closing credits, but no wrapper or linking material.
            for (int i = 0; i < episode.Parts.Count; i++)
            {
                var part = episode.Parts[i];
                if (part.Link) continue;
                try
                {
                    List<MediaSlice> slices = [], credits = [];
                    string title = Cut(part, slices, credits);
                    slices.AddRange(credits);
                    items.Add(Create(name, episode, slices, title, label, i + 1));
                }
                catch (InvalidDataException ex) { warn($"{label} part {i + 1} skipped: {ex.Message}"); }
            }
        }
        return items;
    }

    // Only explicit package selectors opt in; an ordinary library-wide query must never
    // start playing virtual episodes just because someone created a wrapper.
    internal static IEnumerable<FieldExpression> Requests(QueryExpression expression) => expression switch
    {
        FieldExpression { Field: "package" or "package_segments" } field => [field],
        AndExpression all => all.Operands.SelectMany(Requests),
        OrExpression any => any.Operands.SelectMany(Requests),
        _ => []
    };
}
