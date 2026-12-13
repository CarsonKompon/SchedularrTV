using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;

namespace SchedularrTV.Service.Editor;

/// <summary>Easy Mode makes ordinary editable package episodes, never a live rule that could undo edits.</summary>
public sealed class PackageGenerator
{
    public sealed record Series(string Id, string Name, IReadOnlyList<MediaItem> Episodes)
    {
        public TimeSpan AverageDuration { get; } = TimeSpan.FromTicks((long)Episodes.Average(e => e.Duration.Ticks));
    }
    public IReadOnlyDictionary<string, Series> Shows { get; }

    public PackageGenerator(IReadOnlyList<MediaItem> items)
    {
        Shows = VersionCollapser.Collapse(items, null)
            .Where(i => i.Kind == MediaKind.Episode && i.Duration > TimeSpan.Zero && !string.IsNullOrWhiteSpace(i.SeriesName))
            .GroupBy(i => i.SeriesId ?? i.SeriesName!, StringComparer.Ordinal)
            .Select(g => new Series(g.Key, g.First().SeriesName!, g.OrderBy(i => i.SeasonNumber)
                .ThenBy(i => i.EpisodeNumber).ThenBy(i => i.SortKey, StringComparer.Ordinal).ToList()))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(s => s.Id, StringComparer.Ordinal);
    }

    private LinkedList<Queue<MediaItem>> Rotation(PackageRecipe recipe)
    {
        LinkedList<Queue<MediaItem>> rotation = new();
        foreach (string id in recipe.SeriesIds.Distinct(StringComparer.Ordinal))
        {
            if (!Shows.TryGetValue(id, out var show)) continue;
            var episodes = new Queue<MediaItem>(show.Episodes.Where(i => recipe.IncludeSpecials || i.SeasonNumber != 0));
            if (episodes.Count > 0) rotation.AddLast(episodes);
        }
        return rotation;
    }

    private static MediaItem Take(LinkedList<Queue<MediaItem>> rotation, LinkedListNode<Queue<MediaItem>> node)
    {
        rotation.Remove(node);
        var item = node.Value.Dequeue();
        if (node.Value.Count > 0) rotation.AddLast(node);
        return item;
    }

    public IEnumerable<MediaItem> Lineup(PackageRecipe recipe)
    {
        var rotation = Rotation(recipe);
        while (rotation.First is { } next) yield return Take(rotation, next);
    }

    private IEnumerable<MediaItem[]> ByDuration(PackageRecipe recipe, TimeSpan budget)
    {
        var rotation = Rotation(recipe);
        while (rotation.First is { } first)
        {
            // Always give the next series its turn, even if it needs an episode to itself.
            List<MediaItem> batch = [Take(rotation, first)];
            TimeSpan remaining = budget - batch[0].Duration;
            while (remaining > TimeSpan.Zero && rotation.First is { } next)
            {
                // Keep the rotation when it fits. Otherwise look at each show's next episode
                // without skipping ahead within a series. A deferred show keeps its place.
                if (next.Value.Peek().Duration > remaining)
                {
                    LinkedListNode<Queue<MediaItem>>? best = null;
                    TimeSpan error = remaining;
                    for (var node = next; node is not null; node = node.Next)
                    {
                        TimeSpan difference = (remaining - node.Value.Peek().Duration).Duration();
                        if (difference < error || difference == error && node.Value.Peek().Duration <= remaining)
                        {
                            error = difference;
                            best = node;
                            if (error == TimeSpan.Zero) break;
                        }
                    }
                    if (best is null) break;
                    next = best;
                }
                var item = Take(rotation, next);
                batch.Add(item);
                remaining -= item.Duration;
            }
            yield return batch.ToArray();
        }
    }

    public List<PackageEpisode> Generate(PackageRecipe recipe, TimeSpan wrapperDuration = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(recipe.EpisodesPerSeason, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(wrapperDuration, TimeSpan.Zero);
        IEnumerable<MediaItem[]> batches;
        if (recipe.TargetDuration is { } target)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(target, TimeSpan.Zero);
            batches = ByDuration(recipe, target - wrapperDuration);
        }
        else
        {
            batches = Lineup(recipe).Chunk(recipe.SegmentsPerEpisode);
        }
        return batches.Select((batch, index) => new PackageEpisode
        {
            Season = index / recipe.EpisodesPerSeason + 1,
            Number = index % recipe.EpisodesPerSeason + 1,
            Parts = [.. batch.Select(item => new PackagePart { Source = item.Id })]
        }).ToList();
    }
}
