using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.Providers.ErsatzTv;
using Xunit;

namespace SchedularrTV.Core.Tests;

public class ThemedProgrammingTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset March24 = new(2027, 3, 24, 0, 0, 0, TimeSpan.Zero);
    private static readonly MediaItem[] Media =
    [
        TestMedia.Episode("Regular", 1, 1, Hour), TestMedia.Episode("Regular", 1, 2, Hour),
        TestMedia.Episode("Shark Files", 1, 1, Hour), TestMedia.Episode("Shark Files", 1, 2, Hour),
        new() { Id = "movie", Title = "Chase", Duration = Hour, Kind = MediaKind.Movie, Genres = ["Action"] }
    ];

    private static ChannelConfig Channel(params ChannelTheme[] themes) => new()
    {
        Id = "test", Name = "Test", Number = 1, Themes = [.. themes],
        BaseRotation = new() { Query = "show:'Regular'", Order = PlaybackOrder.SeasonEpisode }
    };

    private static Task<ChannelSchedule> Build(ChannelConfig channel, DateTimeOffset from, int hours) =>
        new SchedulingEngine(new FakeMediaLibrary(Media), new InMemoryPlaybackStateStore())
            .BuildAsync(new SchedulerConfig { Channels = [channel] }, channel, from, from.AddHours(hours));

    [Fact]
    public async Task Annual_action_day_replaces_a_regular_block_and_resumes_the_normal_sequence()
    {
        var config = SchedulerConfigLoader.Parse("""
            global_collections:
              action:
                query: "genre:'Action'"
            channels:
              - id: test
                name: Test
                number: 1
                base_rotation:
                  query: "show:'Regular'"
                  order: season_episode
                themes:
                  - name: Action Day
                    period: day
                    start: "2026-03-24"
                    yearly: true
                    programming:
                      collection: action
                blocks:
                  - name: Evening
                    time: "19:00"
                    end_time: "21:00"
                    shows:
                      - query: "show:'Shark Files'"
            """);
        config = SchedulerConfigLoader.Parse(SchedulerConfigLoader.Serialize(config));
        Assert.Empty(SchedulerConfigLoader.Validate(config).Errors);
        var channel = config.Channels.Single();
        var schedule = await new SchedulingEngine(new FakeMediaLibrary(Media), new InMemoryPlaybackStateStore())
            .BuildAsync(config, channel, March24 - Hour, March24.AddHours(25));
        Assert.Equal(26, schedule.Entries.Count);
        Assert.Equal("Regular-s01e01", schedule.Entries.First().Item?.Id);
        Assert.Equal("Regular-s01e02", schedule.Entries.Last().Item?.Id);
        Assert.All(schedule.Entries.Skip(1).Take(24), item =>
        {
            Assert.Equal("movie", item.Item?.Id);
            Assert.Equal("Action Day", item.BlockName);
        });
        string guide = XmltvPublisher.BuildFragment(schedule, GuideMode.Programs);
        Assert.Contains(">Action Day</category>", guide);
        Assert.Contains(">Chase</title>", guide);
    }

    [Fact]
    public async Task A_theme_using_the_same_pool_keeps_separate_progress_across_builds()
    {
        var theme = new ChannelTheme
        {
            Name = "Marathon", Start = "2027-03-24",
            Programming = new() { Query = "show:'Regular'", Order = PlaybackOrder.SeasonEpisode }
        };
        var channel = Channel(theme);
        var config = new SchedulerConfig { Channels = [channel] };
        var state = new InMemoryPlaybackStateStore();
        async Task<int?> EpisodeAt(DateTimeOffset at)
        {
            var engine = new SchedulingEngine(new FakeMediaLibrary(Media), state);
            var schedule = await engine.BuildAsync(config, channel, at, at + Hour);
            return Assert.Single(schedule.Entries).Item!.EpisodeNumber;
        }

        Assert.Equal(1, await EpisodeAt(March24 - Hour));
        Assert.Equal(1, await EpisodeAt(March24));
        Assert.Equal(2, await EpisodeAt(March24 + Hour));
        Assert.Equal(2, await EpisodeAt(March24.AddDays(1)));
    }

    [Fact]
    public async Task One_time_week_crosses_new_year_and_ends_at_channel_midnight()
    {
        var channel = Channel(new ChannelTheme
        {
            Name = "Shark Week", Period = ThemePeriod.Week, Start = "2026-12-29", Yearly = false,
            Programming = new() { Query = "(kind == 'Episode' OR kind == 'Movie') AND (title:'shark' OR plot:'shark' OR show CONTAINS 'shark' OR tag:'shark')" }
        });
        channel.TimeZone = "America/New_York";
        // Tuesday Dec 29 falls in the week of Sunday Dec 27 through Saturday Jan 2.
        var end = new DateTimeOffset(2027, 1, 3, 5, 0, 0, TimeSpan.Zero);
        var schedule = await Build(channel, end - Hour, 2);
        Assert.Equal(["Shark Files", "Regular"], schedule.Entries.Select(e => e.Item?.SeriesName));
        Assert.Equal(end, schedule.Entries[1].Start);
        Assert.Equal("Regular", Assert.Single((await Build(channel, end.AddYears(1) - Hour, 1)).Entries).Item?.SeriesName);
    }

    [Fact]
    public async Task Week_of_recomputes_sunday_each_year_even_when_a_january_date_starts_in_december()
    {
        var theme = new ChannelTheme
        {
            Name = "New Year", Period = ThemePeriod.Week, Start = "2027-01-01",
            Programming = new() { Query = "kind == 'Movie'" }
        };
        Assert.Equal((new DateOnly(2026, 12, 27), new DateOnly(2027, 1, 2)), theme.In(2027)!.Value);
        Assert.Equal((new DateOnly(2027, 12, 26), new DateOnly(2028, 1, 1)), theme.In(2028)!.Value);
        var schedule = await Build(Channel(theme), new DateTimeOffset(2026, 12, 26, 23, 0, 0, TimeSpan.Zero), 2);
        Assert.Equal(["base rotation", "New Year"], schedule.Entries.Select(e => e.Source));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 9)]
    [InlineData(3, 16)]
    [InlineData(4, 23)]
    [InlineData(5, 30)]
    [InlineData(-1, 30)]
    public void Numbered_weeks_count_sundays_in_the_selected_month(int ordinal, int day)
    {
        var theme = new ChannelTheme { Period = ThemePeriod.Week, Start = "2028-07", WeekOfMonth = ordinal };
        DateOnly sunday = new(2028, 7, day);
        Assert.Equal((sunday, sunday.AddDays(6)), theme.In(2028)!.Value);
        theme.Start = "2028-02";
        if (ordinal == -1) Assert.Equal(new DateOnly(2028, 2, 27), theme.In(2028)!.Value.Start);
        if (ordinal == 5)
        {
            Assert.Null(theme.In(2028));
            Assert.Null(theme.DateProblem());
            theme.Yearly = false;
            Assert.NotNull(theme.DateProblem());
        }
    }

    [Fact]
    public async Task Date_ranges_repeat_by_default_and_include_the_last_day_across_new_year()
    {
        var config = SchedulerConfigLoader.Parse("""
            channels:
              - id: test
                name: Test
                number: 1
                base_rotation:
                  query: "show:'Regular'"
                themes:
                  - name: Winter break
                    period: range
                    start: "2026-12-26"
                    end: "2027-01-02"
                    programming:
                      query: "kind == 'Movie'"
            """);
        Assert.Empty(SchedulerConfigLoader.Validate(config).Errors);
        var channel = config.Channels.Single();
        var theme = channel.Themes.Single();
        Assert.True(theme.Yearly);
        var start = new DateTimeOffset(2029, 1, 2, 23, 0, 0, TimeSpan.Zero);
        var schedule = await Build(channel, start, 2);
        Assert.Equal(["Winter break", "base rotation"], schedule.Entries.Select(e => e.Source));

        theme.Yearly = false;
        theme.End = "2029-01-02";
        var saved = SchedulerConfigLoader.Parse(SchedulerConfigLoader.Serialize(config)).Channels.Single();
        Assert.False(saved.Themes.Single().Yearly);
        Assert.Equal("Winter break", Assert.Single((await Build(saved, start, 1)).Entries).Source);
        Assert.Null(saved.Themes.Single().In(2029));
    }

    [Fact]
    public void Custom_day_counts_and_calendar_ranges_handle_leap_years_and_invalid_dates()
    {
        var theme = new ChannelTheme { Start = "2027-02-27", Period = ThemePeriod.Days, Days = 3 };
        Assert.Equal(new DateOnly(2027, 3, 1), theme.In(2027)!.Value.End);
        Assert.Equal(new DateOnly(2028, 2, 29), theme.In(2028)!.Value.End);
        theme.Days = 0;
        Assert.NotNull(theme.DateProblem());
        theme.Period = ThemePeriod.Range;
        Assert.NotNull(theme.DateProblem());
        theme.End = "2027-02-26";
        Assert.NotNull(theme.DateProblem());
        theme.End = "2028-02-27";
        Assert.NotNull(theme.DateProblem());
        theme.End = "2027-03-01";
        Assert.Equal(new DateOnly(2028, 3, 1), theme.In(2028)!.Value.End);
    }

    [Fact]
    public async Task Calendar_month_tracks_leap_years_and_an_autumn_clock_change()
    {
        var theme = new ChannelTheme
        {
            Name = "Movie Month", Period = ThemePeriod.Month, Start = "2026-02", Yearly = true,
            Programming = new() { Query = "kind == 'Movie'" }
        };
        Assert.Equal(new DateOnly(2028, 2, 29), theme.In(2028)!.Value.End);
        Assert.Equal(new DateOnly(2027, 2, 28), theme.In(2027)!.Value.End);
        Assert.Null(theme.In(2025));
        theme.Start = "2026-11";
        var channel = Channel(theme);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var start = new DateTimeOffset(2027, 11, 1, 4, 0, 0, TimeSpan.Zero);
        var session = new ScheduleBuildSession(new SchedulerConfig(), new FakeMediaLibrary(Media),
            new InMemoryPlaybackStateStore(), channel, zone, start);
        var timeline = await session.BuildTimelineAsync(start - Hour, start.AddDays(31), default);
        var block = Assert.Single(timeline.Blocks);
        Assert.Equal(start, block.Start);
        Assert.Equal(TimeSpan.FromHours(721), block.End - block.Start);
    }

    [Fact]
    public async Task Empty_and_disabled_themes_fall_through_and_the_winner_controls_anchors()
    {
        var channel = Channel(
            new ChannelTheme { Name = "Missing", Start = "2027-03-24", Programming = new() { Query = "show:'Absent'" } },
            new ChannelTheme { Name = "Off", Start = "2027-03-24", Enabled = false },
            new ChannelTheme { Name = "Action Day", Start = "2027-03-24", Programming = new() { Query = "genre:'Action'" } },
            new ChannelTheme { Name = "Shark Week", Start = "2027-03-21", Period = ThemePeriod.Week, Programming = new() { Query = "show:'Shark Files'" } });
        channel.Anchors = [new AnchorConfig { Time = Hour, Show = new() { Query = "show:'Regular'", Order = PlaybackOrder.SeasonEpisode } }];
        var schedule = await Build(channel, March24, 2);
        Assert.All(schedule.Entries, e => Assert.Equal("movie", e.Item?.Id));
        Assert.Contains(schedule.Diagnostics, d => d.Message.Contains("Missing"));
        channel.Themes[2].KeepAnchors = true;
        Assert.Equal(["movie", "Regular-s01e01"], (await Build(channel, March24, 2)).Entries.Select(e => e.Item?.Id));
        channel.Themes[2].Enabled = false;
        Assert.All((await Build(channel, March24, 2)).Entries, e => Assert.Equal("Shark Week", e.BlockName));
    }

    [Fact]
    public void Dates_and_programming_are_validated()
    {
        var channel = Channel(new ChannelTheme { Name = "Invalid", Start = "2027-02-29", Programming = new() { Collection = "not here" } });
        var errors = SchedulerConfigLoader.Validate(new SchedulerConfig { Channels = [channel] }).Errors;
        Assert.Contains(errors, error => error.Contains("valid start date"));
        Assert.Contains(errors, error => error.Contains("unknown global collection"));
    }
}
