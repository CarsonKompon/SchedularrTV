using System.Globalization;

namespace SchedularrTV.Core.Configuration;

public enum ThemePeriod { Day, Week, Month, Range, Days }

/// <summary>Calendar dates are local to the channel. The first occurrence also sets the earliest year.</summary>
public sealed class ChannelTheme
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public ThemePeriod Period { get; set; }
    public string Start { get; set; } = "";
    /// <summary>For a week: null contains Start; 1–5 or -1 selects a Sunday in the chosen month.</summary>
    public int? WeekOfMonth { get; set; }
    public string? End { get; set; }
    public int? Days { get; set; }
    public bool Yearly { get; set; } = true;
    public bool KeepAnchors { get; set; }
    public ContentSelector Programming { get; set; } = new();

    public DateOnly? FirstDay()
    {
        bool month = Period == ThemePeriod.Month || Period == ThemePeriod.Week && WeekOfMonth.HasValue;
        string date = month && Start.Length == 7 ? $"{Start}-01" : Start;
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || day.Year == 9999) return null;
        return month ? new DateOnly(day.Year, day.Month, 1) : day;
    }

    private DateOnly? LastDay() =>
        DateOnly.TryParseExact(End, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
            && end < DateOnly.MaxValue ? end : null;

    public string? DateProblem()
    {
        if (FirstDay() is not { } first) return "Choose a valid start date (yyyy-MM-dd, or yyyy-MM for a month).";
        if (WeekOfMonth.HasValue && (Period != ThemePeriod.Week || WeekOfMonth is not (-1 or >= 1 and <= 5)))
            return "Week of month requires a week and a number from 1 to 5, or -1 for the last week.";
        if (Period == ThemePeriod.Week && !Yearly && WeekStart(first) is null)
            return "This month has no such week. Choose another week or month.";
        if (Period == ThemePeriod.Days && Days is not (>= 1 and <= 365)) return "Choose between 1 and 365 days.";
        if (Period == ThemePeriod.Range)
        {
            if (LastDay() is not { } end) return "Choose a valid end date (yyyy-MM-dd).";
            if (end < first) return "The last day must be on or after the first day.";
            if (Yearly && end >= first.AddYears(1)) return "An annual range must end before its next start. Choose Once for a longer event.";
        }
        return null;
    }

    // As with holidays, the week containing a date starts on the preceding or same Sunday.
    // Numbered weeks belong to the month of their Sunday, even if Saturday is in the next month.
    private DateOnly? WeekStart(DateOnly date)
    {
        if (WeekOfMonth is >= 1 and <= 5)
        {
            DateOnly sunday = date.AddDays((7 - (int)date.DayOfWeek) % 7 + 7 * (WeekOfMonth.Value - 1));
            return sunday.Month == date.Month ? sunday : null;
        }
        if (WeekOfMonth == -1) date = date.AddMonths(1).AddDays(-1);
        if (date.DayNumber < (int)date.DayOfWeek) return null;
        return date.AddDays(-(int)date.DayOfWeek);
    }

    /// <summary>Inclusive calendar range. A February 29 start only runs in leap years.</summary>
    public (DateOnly Start, DateOnly End)? In(int year)
    {
        if (FirstDay() is not { } first || year < first.Year || year > 9998 || (!Yearly && year != first.Year)
            || first.Day > DateTime.DaysInMonth(year, first.Month)) return null;
        DateOnly start = new(year, first.Month, first.Day);
        if (Period == ThemePeriod.Week)
            return WeekStart(start) is { } sunday ? (sunday, sunday.AddDays(6)) : null;
        if (Period == ThemePeriod.Range)
        {
            if (DateProblem() is not null) return null;
            var end = LastDay()!.Value.AddYears(year - first.Year);
            return end < DateOnly.MaxValue ? (start, end) : null;
        }
        if (Period == ThemePeriod.Days && Days is not (>= 1 and <= 365)) return null;
        return (start, Period switch
        {
            ThemePeriod.Days => start.AddDays(Days!.Value - 1),
            ThemePeriod.Month => start.AddMonths(1).AddDays(-1),
            _ => start
        });
    }
}
