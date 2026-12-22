using System.Globalization;
using SchedularrTV.Core.Temporal;

namespace SchedularrTV.Core.Configuration;

public enum AdSeasonPeriod { Month, Season, Holiday, Weekday, Date, Range }

/// <summary>A group of commercials with an explicit calendar rule, independent of folder names.</summary>
public sealed class AdSeason
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public AdSeasonPeriod Period { get; set; }
    public int Month { get; set; } = 1;
    public string Season { get; set; } = "Winter";
    public string? Holiday { get; set; }
    public DayOfWeek Weekday { get; set; }
    public string? Start { get; set; }
    public string? End { get; set; }
    public bool Yearly { get; set; } = true;
    public List<AdBreakSource> Sources { get; set; } = [];

    public static IReadOnlyList<HolidayDefinition> Holidays(TemporalTagOptions options) =>
        options.Holidays.Count > 0 ? options.Holidays : TemporalTagOptions.DefaultHolidays;

    private static bool Read(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public string? Problem() => Period switch
    {
        AdSeasonPeriod.Month when Month is < 1 or > 12 => "Choose a month.",
        AdSeasonPeriod.Holiday when string.IsNullOrWhiteSpace(Holiday) => "Choose a holiday.",
        AdSeasonPeriod.Date or AdSeasonPeriod.Range when !Read(Start, out _) => "Choose a start date.",
        AdSeasonPeriod.Range when !Read(End, out _) => "Choose an end date.",
        AdSeasonPeriod.Range when !Yearly && string.CompareOrdinal(End, Start) < 0 => "The end date must be on or after the start date.",
        _ => null
    };

    public bool Matches(DateTimeOffset moment, TemporalTagOptions options)
    {
        if (!Enabled) return false;
        switch (Period)
        {
            case AdSeasonPeriod.Month: return moment.Month == Month;
            case AdSeasonPeriod.Weekday: return moment.DayOfWeek == Weekday;
            case AdSeasonPeriod.Season:
                return string.Equals(TemporalTagResolver.GetSeason(moment.Month), Season, StringComparison.OrdinalIgnoreCase);
            case AdSeasonPeriod.Holiday:
                return Holidays(options).Any(h => string.Equals(h.Name, Holiday, StringComparison.OrdinalIgnoreCase)
                    && TemporalTagResolver.IsWithin(h, moment.Date));
            case AdSeasonPeriod.Date:
            case AdSeasonPeriod.Range:
                if (!Read(Start, out var first)) return false;
                var last = first;
                if (Period == AdSeasonPeriod.Range && !Read(End, out last)) return false;
                var date = DateOnly.FromDateTime(moment.Date);
                if (!Yearly) return date >= first && date <= last;
                // Compare month/day directly so a February 29 rule only fires on leap days.
                static int Key(DateOnly day) => day.Month * 100 + day.Day;
                int from = Key(first), to = Key(last), today = Key(date);
                return from <= to ? today >= from && today <= to : today >= from || today <= to;
            default: return false;
        }
    }

    public string Describe()
    {
        string Label(string? value) => Read(value, out var date)
            ? date.ToString(Yearly ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture) : "…";
        return Period switch
        {
            AdSeasonPeriod.Month when Month is >= 1 and <= 12 => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Month),
            AdSeasonPeriod.Season => Season,
            AdSeasonPeriod.Holiday => Holiday ?? "Holiday",
            AdSeasonPeriod.Weekday => $"Every {Weekday}",
            AdSeasonPeriod.Date => Label(Start),
            AdSeasonPeriod.Range => $"{Label(Start)} – {Label(End)}",
            _ => "Season"
        };
    }
}
