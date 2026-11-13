using SchedularrTV.GeneratedPromos;

namespace SchedularrTV.CreditSqueeze;

/// <summary>Sound between a squeeze's layers.</summary>
public static class SqueezeAudio
{
    /// <summary>How long a ducked sound takes to dip, ending as the other sound starts, and to come back after it.</summary>
    public static readonly TimeSpan Ramp = TimeSpan.FromSeconds(0.3);

    /// <summary>
    /// <paramref name="levels"/> (null: full volume throughout) lowered to <paramref name="duckTo"/> of themselves while
    /// any of <paramref name="others"/> plays, easing down just before each starts and back up after it ends. Points
    /// are in the squeeze's time, as the levels are. Unchanged when nothing else plays.
    /// </summary>
    public static IReadOnlyList<PromoLevel>? Duck(IReadOnlyList<PromoLevel>? levels, IReadOnlyList<(TimeSpan From, TimeSpan To)> others, double duckTo,
        TimeSpan duration)
    {
        double total = duration.TotalSeconds, ramp = Ramp.TotalSeconds, floor = Math.Clamp(duckTo, 0, 1);
        var spans = others
            .Select(other => (From: Math.Clamp(other.From.TotalSeconds, 0, total), To: Math.Clamp(other.To.TotalSeconds, 0, total)))
            .Where(span => span.To > span.From)
            .ToList();
        if (spans.Count == 0 || floor >= 1)
        {
            return levels;
        }

        var points = (levels ?? []).OrderBy(point => point.At).ToList();
        SortedSet<double> times = [0, total];
        foreach (PromoLevel point in points)
        {
            times.Add(Math.Round(point.At.TotalSeconds, 4));
        }

        foreach (var (from, to) in spans)
        {
            foreach (double time in (double[])[from - ramp, from, to, to + ramp])
            {
                if (time >= 0 && time <= total)
                {
                    times.Add(Math.Round(time, 4));
                }
            }
        }

        double Factor(double time) => spans.Aggregate(1.0, (level, span) => Math.Min(level,
            time <= span.From - ramp || time >= span.To + ramp ? 1
            : time < span.From ? 1 - (1 - floor) * (time - (span.From - ramp)) / ramp
            : time <= span.To ? floor
            : floor + (1 - floor) * (time - span.To) / ramp));

        List<PromoLevel> ducked = [.. times.Select(time => new PromoLevel(TimeSpan.FromSeconds(time), Math.Clamp(Base(points, time) * Factor(time), 0, 1)))];

        // Points in the middle of a flat stretch say nothing.
        List<PromoLevel> kept = [];
        for (int index = 0; index < ducked.Count; index++)
        {
            bool flat = index > 0 && index < ducked.Count - 1
                && Math.Abs(ducked[index - 1].Level - ducked[index].Level) < 0.0005
                && Math.Abs(ducked[index + 1].Level - ducked[index].Level) < 0.0005;
            if (!flat)
            {
                kept.Add(ducked[index]);
            }
        }

        return kept;
    }

    /// <summary>The level the points give at <paramref name="time"/>: straight lines between them, held past either end.</summary>
    private static double Base(IReadOnlyList<PromoLevel> points, double time)
    {
        if (points.Count == 0)
        {
            return 1;
        }

        if (time <= points[0].At.TotalSeconds)
        {
            return points[0].Level;
        }

        for (int index = 1; index < points.Count; index++)
        {
            double at = points[index].At.TotalSeconds;
            if (time <= at)
            {
                double before = points[index - 1].At.TotalSeconds;
                return at - before < 1e-9 ? points[index].Level
                    : points[index - 1].Level + (points[index].Level - points[index - 1].Level) * (time - before) / (at - before);
            }
        }

        return points[^1].Level;
    }
}
