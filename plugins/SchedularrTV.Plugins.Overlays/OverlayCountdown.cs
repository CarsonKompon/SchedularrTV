using SchedularrTV.Core.Scheduling;

namespace SchedularrTV.Overlays;

/// <summary>All times are relative to the playout entry, not when the scheduler or viewer starts.</summary>
public sealed record OverlayCountdown(long TargetMs, long DurationMs, GraphicsTiming[] Windows)
{
    public const string Premiere = "premiere";

    public static bool Used(Overlay overlay) => overlay.Kind == OverlayKinds.Design &&
        overlay.Layers.Any(layer => layer.Kind == OverlayLayerKinds.Text &&
            layer.Text?.Contains("{countdown}", StringComparison.Ordinal) == true);

    public static double Hours(Overlay overlay) =>
        overlay.CountdownHours is double hours && double.IsFinite(hours) ? Math.Clamp(hours, 0.01, 168) : 1;

    public static string Format(double seconds, bool minutesOnly)
    {
        long left = (long)Math.Ceiling(Math.Max(0, seconds));
        return minutesOnly ? $"{left / 60:00}:{left % 60:00}" : $"{left / 3600:00}:{left / 60 % 60:00}:{left % 60:00}";
    }

    // One reverse pass per channel, only when a countdown is in use. A mid-roll return isn't a new airing.
    public static (ScheduleEntry? Next, ScheduleEntry? Premiere)[] Targets(IReadOnlyList<ScheduleEntry> entries)
    {
        var result = new (ScheduleEntry?, ScheduleEntry?)[entries.Count];
        ScheduleEntry? next = null, premiere = null;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            result[i] = (next, premiere);
            ScheduleEntry entry = entries[i];
            if (entry.Kind != ScheduleEntryKind.Program || entry.Item is null || entry.IsSlotIntro || entry.IsSlotOutro
                || entry.ContinuesSlot || entry.SegmentNumber > 1) continue;
            next = entry;
            if (entry.IsPremiere) premiere = entry;
        }
        return result;
    }

    /// <summary>Intersect normal on-air slots with the lead time, even when it starts midway through a programme.</summary>
    public static OverlayContention.Candidate? Clip(OverlayContention.Candidate candidate, ScheduleEntry entry, ScheduleEntry? target)
    {
        if (target is null) return null;
        long until = (long)(target.Start - entry.Start).TotalMilliseconds;
        long begin = until - (long)TimeSpan.FromHours(Hours(candidate.Overlay)).TotalMilliseconds;
        long length = (long)entry.Duration.TotalMilliseconds;
        if (until <= 0 || begin >= length) return null;

        List<(Overlay Rule, OverlayShowing Showing)> clipped = [];
        foreach (var (from, to) in OverlayContention.Windows(candidate, entry).OrderBy(w => w.From))
        {
            long start = Math.Max(begin, from), end = Math.Min(until, to);
            if (end <= start) continue;
            if (clipped.Count > 0 && clipped[^1].Showing.Timing is { } last && start <= last.PhaseMs + last.VisibleMs)
            {
                start = last.PhaseMs;
                end = Math.Max(end, start + last.VisibleMs);
                clipped.RemoveAt(clipped.Count - 1);
            }
            long fade = Math.Clamp((long)(candidate.Overlay.FadeSeconds * 1000), 0, (end - start) / 3);
            clipped.Add((candidate.Overlay, new(new(false, length + 1000, start, fade, end - start - 2 * fade))));
        }
        if (clipped.Count == 0) return null;
        var plan = new OverlayCountdown(until, length, [.. clipped.Select(c => c.Showing.Timing!)]);
        return candidate with { Rules = clipped, Countdown = plan, Target = target };
    }

    public static void SetTokens(Dictionary<string, string> tokens, Overlay design, string title, double remaining)
    {
        tokens["countdown_title"] = title;
        tokens["countdown_label"] = design.CountdownTarget == Premiere ? "NEW EPISODE" : "UP NEXT";
        tokens["countdown"] = Format(remaining, design.CountdownMinutesOnly == true);
    }
}
