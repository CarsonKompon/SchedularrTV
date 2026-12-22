using SchedularrTV.Core.Configuration;

namespace SchedularrTV.Core.Scheduling;

public static class MirrorChannels
{
    public static bool IsActive(this SchedulerConfig config, ChannelConfig channel) =>
        channel.Disabled != true && (channel.MirrorOf is null || config.Channels.Any(c =>
            c.Disabled != true && c.MirrorOf is null && string.Equals(c.Id, channel.MirrorOf, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<TimeSpan> Delays(SchedulerConfig config, ChannelConfig source) =>
        config.Channels.Where(c => c.Disabled != true && string.Equals(c.MirrorOf, source.Id, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.MirrorDelay ?? TimeSpan.Zero);

    public static TimeSpan Lookback(this SchedulerConfig config, ChannelConfig source) =>
        Delays(config, source).Where(d => d > TimeSpan.Zero).DefaultIfEmpty().Max();

    public static TimeSpan Lookahead(this SchedulerConfig config, ChannelConfig source) =>
        -Delays(config, source).Where(d => d < TimeSpan.Zero).DefaultIfEmpty().Min();

    // Expand only after planning: a mirror never advances playback cursors or rolls its own breaks.
    public static IReadOnlyList<ChannelSchedule> Expand(SchedulerConfig config, IReadOnlyList<ChannelSchedule> schedules)
    {
        var sources = schedules.ToDictionary(s => s.ChannelId, StringComparer.OrdinalIgnoreCase);
        List<ChannelSchedule> result = [];
        foreach (var channel in config.Channels.Where(config.IsActive))
        {
            if (sources.TryGetValue(channel.MirrorOf ?? channel.Id, out var source))
                result.Add(channel.MirrorOf is null ? source : Shift(source, channel));
        }
        return result;
    }

    public static ChannelSchedule Shift(ChannelSchedule source, ChannelConfig channel)
    {
        TimeSpan delay = channel.MirrorDelay ?? TimeSpan.Zero;
        ScheduleEntry ShiftEntry(ScheduleEntry entry) => entry with
        {
            Start = entry.Start + delay,
            GeneratedTargetAt = entry.GeneratedTargetAt + delay,
            Fallback = entry.Fallback?.Select(ShiftEntry).ToArray()
        };

        return source with
        {
            ChannelId = channel.Id, ChannelName = channel.Name, ChannelNumber = channel.Number,
            ChannelTvgId = channel.TvgId, ChannelLogo = channel.Logo, ChannelGroup = channel.Group,
            Start = source.Start + delay, End = source.End + delay,
            Entries = source.Entries.Select(ShiftEntry).ToArray(),
            Diagnostics = source.Diagnostics.Select(d => d with { At = d.At + delay }).ToArray(),
            ArchiveDays = source.ArchiveDays.Select(day => day with
            {
                Start = day.Start + delay, End = day.End + delay,
                Blocks = day.Blocks.Select(b => b with { Start = b.Start + delay, End = b.End + delay }).ToArray()
            }).ToArray()
        };
    }
}
