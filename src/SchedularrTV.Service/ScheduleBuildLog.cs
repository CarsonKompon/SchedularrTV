using System.Text;
using System.Text.RegularExpressions;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.Service.Hosting;

namespace SchedularrTV.Service;

/// <summary>A small, shareable history. Never retain schedules, exception objects or raw provider logs.</summary>
internal sealed partial class ScheduleBuildLog(TimeProvider clock)
{
    private const int MaxBytes = 64 * 1024;
    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private static readonly string Header = $"SchedularrTV {AppRuntime.Version} · Schedule builds · UTC · oldest first\n";
    private int _bytes = Encoding.UTF8.GetByteCount(Header);

    public string Snapshot()
    {
        lock (_gate)
        {
            return Header + (_lines.Count == 0 ? "No builds recorded since startup.\n" : string.Concat(_lines));
        }
    }

    public void Write(string message)
    {
        lock (_gate)
        {
            string line = $"{clock.GetUtcNow():yyyy-MM-dd HH:mm:ss}  {message}\n";
            _lines.Enqueue(line);
            _bytes += Encoding.UTF8.GetByteCount(line);
            while (_bytes > MaxBytes) _bytes -= Encoding.UTF8.GetByteCount(_lines.Dequeue());
        }
    }

    // Exception messages from providers can contain request URLs, credentials or absolute paths.
    public void Failure(string stage, Exception ex)
    {
        var root = ex.GetBaseException();
        string status = root is HttpRequestException { StatusCode: { } code } ? $" HTTP {(int)code}" : "";
        Write($"ERROR {stage}: {root.GetType().Name}{status}");
    }

    public void Channel(ChannelConfig channel, ChannelSchedule schedule, TimeSpan elapsed)
    {
        int programmes = 0, stacked = 0, shortEpisodes = 0;
        ScheduleEntry? shortest = null;
        foreach (var entry in schedule.Entries)
        {
            if (entry.Kind != ScheduleEntryKind.Program || entry.IsSlotIntro || entry.IsSlotOutro || entry.SegmentNumber > 1)
                continue;
            programmes++;
            if (entry.ContinuesSlot) stacked++;
            if (entry.Item is { Kind: MediaKind.Episode } item && item.Duration < TimeSpan.FromMinutes(1))
            {
                shortEpisodes++;
                if (shortest is null || item.Duration < shortest.Item!.Duration) shortest = entry;
            }
        }

        string label = $"#{channel.Number} {Clean(channel.Name, 60)}";
        int warnings = schedule.Diagnostics.Count(d => d.Level >= DiagnosticLevel.Warning);
        Write($"{label} {elapsed.TotalSeconds:0.00}s | grid={channel.PadToNearest?.ToString("g") ?? "off"} " +
            $"stack={channel.StackToFill == true} midroll={channel.MidRoll?.Mode ?? MidRollMode.None} archive={schedule.ArchiveFollowEnabled} | " +
            $"entries={schedule.Entries.Count} programmes={programmes} stacked={stacked} padding={schedule.TotalPadding:g} warnings/errors={warnings}");
        if (shortest?.Item is { } episode)
            Write($"  #{channel.Number} {shortEpisodes} episode(s) under 1m; shortest {episode.Duration:g} at {shortest.Start.UtcDateTime:u} " +
                $"{Clean(episode.SeriesName, 60)} S{episode.SeasonNumber:D2}E{episode.EpisodeNumber:D2} {Clean(episode.Title, 80)}");

        if (warnings == 0) return;
        var errorsFirst = schedule.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error)
            .Concat(schedule.Diagnostics.Where(d => d.Level == DiagnosticLevel.Warning));
        foreach (var diagnostic in errorsFirst.DistinctBy(d => d.Message).Take(3))
            Write($"  #{channel.Number} {diagnostic.Level} {diagnostic.At?.UtcDateTime.ToString("u")} {Clean(diagnostic.Message, 300)}");
    }

    // Omit the rest of a diagnostic at the first path or credential, including paths with spaces.
    [GeneratedRegex(@"(?i)\w+://|[a-z]:[\\/]|\\\\|(?<!\S)/\S|['""]/\S|(?:api[-_ ]?key|token|password|authorization|secret)\s*[:=]")]
    private static partial Regex PrivateData();

    private static string Clean(string? text, int limit)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string value = text.Length > limit ? text[..limit] + "…" : text;
        var match = PrivateData().Match(value);
        if (match.Success) value = value[..match.Index] + "[redacted]";
        return value.Replace('\r', ' ').Replace('\n', ' ');
    }
}
