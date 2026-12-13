using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.Providers.ErsatzTv;
using SchedularrTV.Service.Editor;
using Xunit;

namespace SchedularrTV.Core.Tests;

public class PackageShowTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static TimeSpan S(int seconds) => TimeSpan.FromSeconds(seconds);
    private static MediaItem File(string id, int seconds) => new()
    {
        Id = id, Title = id, Path = $"/media/{id}.mp4", Duration = S(seconds)
    };

    private static readonly MediaItem[] Files = [File("cartoons", 1260), File("theme", 10), File("link", 5), File("close", 15)];

    private static SchedulerConfig Config() => SchedulerConfigLoader.Parse("""
        settings:
          time_zone: UTC
        packages:
          Cartoon Club:
            intro: theme
            credits: close
            episodes:
              - season: 2
                number: 3
                title: Three adventures
                parts:
                  - source: /media/cartoons.mp4
                    title: Zoo
                    end: 420s
                    intro: condensed
                    intro_end: 30s
                    keep_intro: 5s
                    credits_start: 410s
                  - source: link
                    link: true
                  - source: cartoons
                    title: Beach
                    start: 420s
                    end: 840s
                    intro: replace
                    intro_end: 440s
                    replacement: theme
                    credits_start: 835s
                  - source: cartoons
                    title: Arcade
                    start: 840s
                    intro: skip
                    intro_end: 860s
        channels:
          - id: kids
            name: Kids
            number: 1
            base_rotation:
              package: Cartoon Club
        """);

    private static Task<ChannelSchedule> Build(SchedulerConfig config, int seconds) =>
        new SchedulingEngine(new FakeMediaLibrary(Files), new InMemoryPlaybackStateStore())
            .BuildAsync(config, config.Channels.Single(), Start, Start + S(seconds));

    [Fact]
    public void Easy_mode_rotates_in_pick_order_and_carries_leftovers_into_a_new_season()
    {
        var generator = new PackageGenerator([
            TestMedia.Episode("Alpha", 1, 2, S(30)), TestMedia.Episode("Alpha", 1, 1, S(30)),
            TestMedia.Episode("Beta", 1, 3, S(60)), TestMedia.Episode("Beta", 1, 2, S(60)),
            TestMedia.Episode("Beta", 1, 1, S(60)), TestMedia.Episode("Beta", 0, 1, S(60))
        ]);
        var recipe = new PackageRecipe { SeriesIds = ["Beta", "Alpha"], SegmentsPerEpisode = 2, EpisodesPerSeason = 2 };
        var episodes = generator.Generate(recipe);
        Assert.Equal([(1, 1), (1, 2), (2, 1)], episodes.Select(e => (e.Season, e.Number)));
        Assert.Equal(["Beta-s01e01", "Alpha-s01e01", "Beta-s01e02", "Alpha-s01e02", "Beta-s01e03"],
            episodes.SelectMany(e => e.Parts).Select(p => p.Source));
        recipe.IncludeSpecials = true;
        Assert.Equal("Beta-s00e01", generator.Generate(recipe)[0].Parts[0].Source);
    }

    [Fact]
    public void Runtime_mode_defers_a_long_turn_and_counts_the_wrapper_without_losing_episodes()
    {
        var generator = new PackageGenerator([
            TestMedia.Episode("A", 1, 1, S(600)), TestMedia.Episode("A", 1, 2, S(240)),
            TestMedia.Episode("B", 1, 1, S(960)), TestMedia.Episode("C", 1, 1, S(600))
        ]);
        var recipe = new PackageRecipe
        {
            SeriesIds = ["A", "B", "C"], TargetDuration = S(1320), EpisodesPerSeason = 1, SegmentsPerEpisode = 1
        };
        var episodes = generator.Generate(recipe, S(120));
        Assert.Equal(2, episodes.Count);
        Assert.Equal(["A-s01e01", "C-s01e01"], episodes[0].Parts.Select(p => p.Source));
        Assert.Equal(["B-s01e01", "A-s01e02"], episodes[1].Parts.Select(p => p.Source));
        Assert.Equal((2, 1), (episodes[1].Season, episodes[1].Number));
        Assert.All(episodes.SelectMany(e => e.Parts), p => Assert.Null(p.End));

        // Without a wrapper 16 + 10 minutes is closer to 22 than stopping at 16.
        recipe.SeriesIds = ["B", "A"];
        Assert.Equal(2, generator.Generate(recipe)[0].Parts.Count);
        Assert.Single(generator.Generate(recipe, S(300))[0].Parts);
    }

    [Fact]
    public void Runtime_mode_uses_the_closer_side_of_the_target_and_keeps_oversized_items_whole()
    {
        int[] minutes = [10, 11, 35, 16, 8, 2];
        var generator = new PackageGenerator(minutes.Select((m, i) => TestMedia.Episode("A", 1, i + 1, S(m * 60))).ToList());
        var recipe = new PackageRecipe { SeriesIds = ["A"], TargetDuration = S(20 * 60) };
        var episodes = generator.Generate(recipe);
        Assert.Equal([2, 1, 1, 2], episodes.Select(e => e.Parts.Count));
        Assert.Equal(generator.Lineup(recipe).Select(i => i.Id), episodes.SelectMany(e => e.Parts).Select(p => p.Source));
        Assert.All(generator.Generate(recipe, S(21 * 60)), e => Assert.Single(e.Parts));
        recipe.TargetDuration = TimeSpan.Zero;
        Assert.Throws<ArgumentOutOfRangeException>(() => generator.Generate(recipe));
    }

    [Fact]
    public async Task Generated_packages_mix_with_regular_shows_in_a_saved_collection_and_respect_season_picks()
    {
        var library = new[]
        {
            TestMedia.Episode("Source", 1, 1, S(30)), TestMedia.Episode("Source", 1, 2, S(30)),
            TestMedia.Episode("Regular", 1, 1, S(30))
        };
        var recipe = new PackageRecipe { SeriesIds = ["Source"], TargetDuration = S(30), EpisodesPerSeason = 1 };
        var config = Config();
        config.Packages["Cartoon Club"] = new PackageShow { Recipe = recipe, Episodes = new PackageGenerator(library).Generate(recipe) };
        config.GlobalCollections["Mix"] = new ContentSelector
        {
            TitleOrder = TitleOrder.Ordered,
            Include = [new() { Package = "Cartoon Club", Seasons = [2] }, new() { Show = "Regular" }]
        };
        config.Channels[0].BaseRotation = new ContentSelector { Collection = "Mix" };
        config = SchedulerConfigLoader.Parse(SchedulerConfigLoader.Serialize(config));
        Assert.Empty(SchedulerConfigLoader.Validate(config).Errors);
        Assert.Equal(["Source"], config.Packages["Cartoon Club"].Recipe!.SeriesIds);
        Assert.Equal(S(30), config.Packages["Cartoon Club"].Recipe!.TargetDuration);
        var schedule = await new SchedulingEngine(new FakeMediaLibrary(library), new InMemoryPlaybackStateStore())
            .BuildAsync(config, config.Channels[0], Start, Start + S(60));
        Assert.Equal(["Cartoon Club", "Regular"], schedule.Entries.Select(e => e.Item?.SeriesName));
        Assert.Equal("Source-s01e02", Assert.Single(schedule.Entries[0].Item!.Slices!).Source.Id);
        config.Packages.Clear();
        Assert.Contains(SchedulerConfigLoader.Validate(config).Errors, error => error.Contains("unknown package"));
    }

    [Fact]
    public async Task One_listing_plays_exact_source_ranges_including_links_and_pooled_credits()
    {
        var config = SchedulerConfigLoader.Parse(SchedulerConfigLoader.Serialize(Config()));
        Assert.Empty(SchedulerConfigLoader.Validate(config).Errors);
        var schedule = await Build(config, 1235);
        var entry = Assert.Single(schedule.Entries);
        Assert.Equal(S(1235), entry.Duration);
        var guide = Assert.Single(XmltvPublisher.BuildGuide(schedule, GuideMode.Programs));
        Assert.Equal(("Cartoon Club", "Three adventures"), guide.Describe());
        Assert.Equal(["S02E03"], guide.EpisodeNumbers);
        var cuts = PlayoutPublisher.Playable(entry).ToList();
        Assert.Equal(["theme", "cartoons", "cartoons", "link", "theme", "cartoons", "cartoons", "cartoons", "cartoons", "close"],
            cuts.Select(c => c.Item!.Id));
        Assert.Equal([0, 0, 30, 0, 0, 440, 860, 410, 835, 0], cuts.Select(c => (int)c.InPoint.TotalSeconds));
        Assert.Equal([10, 5, 380, 5, 10, 395, 400, 10, 5, 15], cuts.Select(c => (int)c.Duration.TotalSeconds));
        Assert.Equal(cuts.Skip(1).Select(c => c.Start), cuts.SkipLast(1).Select(c => c.End));
        Assert.Equal(entry.End, cuts.Last().End);
        var document = PlayoutPublisher.Build(schedule, new ErsatzTvOptions());
        var beach = Assert.IsType<LocalSource>(document.Items[5].Source);
        Assert.Equal(440000, beach.InPointMs);
        Assert.Equal(835000, beach.OutPointMs);

        var partial = PlayoutPublisher.Playable(entry with { InPoint = S(390), Duration = S(8) }).ToList();
        Assert.Equal([S(405), S(0)], partial.Select(e => e.InPoint));
        Assert.Equal([S(5), S(3)], partial.Select(e => e.Duration));
    }

    [Fact]
    public async Task Standalone_parts_keep_authored_order_and_can_fill_an_ad_free_gap()
    {
        var config = Config();
        var channel = config.Channels.Single();
        channel.BaseRotation!.Segments = true;
        var schedule = await Build(config, 1205);
        Assert.Equal(["Zoo", "Beach", "Arcade"], schedule.Entries.Select(e => e.Item?.Title));
        Assert.Equal([S(395), S(410), S(400)], schedule.Entries.Select(e => e.Duration));

        channel.InterstitialShows = channel.BaseRotation;
        channel.BaseRotation = new ContentSelector { Package = "Cartoon Club" };
        channel.Interstitials = new InterstitialsConfig { ShowChance = 100 };
        var gap = Assert.Single((await Build(config, 395)).Entries);
        Assert.Equal(ScheduleEntryKind.Interstitial, gap.Kind);
        Assert.Equal("Zoo", gap.Item?.Title);
        Assert.Equal(S(395), gap.Duration);
    }

    [Fact]
    public async Task Missing_or_out_of_bounds_media_never_airs_a_partial_episode()
    {
        var config = Config();
        var episode = config.Packages["Cartoon Club"].Episodes.Single();
        episode.Parts[2].End = S(1600);
        var schedule = await Build(config, 1300);
        Assert.DoesNotContain(schedule.Entries, e => e.Kind == ScheduleEntryKind.Program);
        Assert.Contains(schedule.Diagnostics, d => d.Message.Contains("S2E3") && d.Message.Contains("range"));
        episode.Parts[2].End = S(400);
        Assert.Contains(SchedulerConfigLoader.Validate(config).Errors, e => e.Contains("range"));
        episode.Parts[2].End = S(840);
        episode.Credits = "missing";
        Assert.Contains((await Build(config, 1300)).Diagnostics, d => d.Message.Contains("missing"));
    }
}
