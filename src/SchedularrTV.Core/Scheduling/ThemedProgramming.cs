using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Ordering;

namespace SchedularrTV.Core.Scheduling;

/// <summary>Build one continuous window per theme, not a run of daily blocks. A late movie can
/// cross midnight inside Shark Week, but cannot run into the following regular schedule.</summary>
internal static class ThemedProgramming
{
    public static string Scope(ChannelTheme? theme) => theme is null
        ? "shared" : $"theme:{DeterministicRandom.Hash(theme.Name.Trim().ToUpperInvariant()):x16}";

    public static async Task<List<BlockOccurrence>> WindowsAsync(ScheduleBuildSession session,
        DateTimeOffset start, DateTimeOffset end, List<ScheduleDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        List<BlockOccurrence> windows = [];
        var themes = session.Channel.Themes;
        if (themes.Count == 0) return windows;
        TimeZoneInfo zone = session.TimeZone;
        int firstYear = TimeZoneInfo.ConvertTime(start, zone).Year - 1; // an annual range can cross New Year
        int lastYear = TimeZoneInfo.ConvertTime(end, zone).Year;
        for (int index = 0; index < themes.Count; index++)
        {
            var theme = themes[index];
            if (!theme.Enabled || theme.FirstDay() is not { } first) continue;
            int firstRun = theme.Yearly ? Math.Max(first.Year, firstYear) : first.Year;
            // A week containing a January date can begin in December of the previous year.
            int lastRun = theme.Yearly ? lastYear + (theme.Period == ThemePeriod.Week ? 1 : 0) : first.Year;
            for (int year = firstRun; year <= lastRun; year++)
            {
                if (theme.In(year) is not { } dates) continue;
                var from = TimelineBuilder.ToOffset(dates.Start.ToDateTime(TimeOnly.MinValue), zone);
                var until = TimelineBuilder.ToOffset(dates.End.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
                if (from >= end || until <= start) continue;

                var sequence = await session.GetSequenceAsync(theme.Programming, Scope(theme), cancellationToken).ConfigureAwait(false);
                if (sequence is null || !sequence.Pool.Any(item => item.Duration > TimeSpan.Zero && item.Duration <= until - from))
                {
                    diagnostics.Add(new ScheduleDiagnostic(DiagnosticLevel.Warning, from < start ? start : from,
                        $"Theme '{theme.Name}' has no playable matches. Using the next available schedule."));
                    continue;
                }
                var block = new BlockConfig { Name = theme.Name.Trim(), Shows = [theme.Programming] };
                windows.Add(new BlockOccurrence(block, from, until, int.MaxValue - 1 - index) { Theme = theme });
            }
        }
        return windows;
    }
}
