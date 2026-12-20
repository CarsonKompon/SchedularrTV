using System.Collections.Frozen;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.CreditSqueeze;
using SchedularrTV.Providers.Jellyfin;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class CreditSqueezeTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Detected_interval_replaces_only_credits_and_preserves_post_credit_scenes()
    {
        var day = Day();
        var settings = new CreditSqueezeSection { AutoDetectCredits = true, AssumedCreditsSeconds = 120, OutroChance = 0 };
        var detected = new CreditsInterval(TimeSpan.FromMinutes(20) + TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(21) + TimeSpan.FromSeconds(20));
        var plans = SqueezePlanner.Plan(day, "toons", "Toons", TimeZoneInfo.Utc, _ => settings, _ => null,
            detectedCredits: (entry, _) => ReferenceEquals(entry, day[0]) ? detected : null);
        var plan = Assert.Single(plans);
        Assert.Equal(TimeSpan.FromSeconds(35), plan.Job.Length);
        Assert.True(plan.Job.DetectedCredits);
        Assert.Equal(TimeSpan.Zero, plan.Job.MaxExtra);
        var result = SqueezePlanner.Apply(day, plans, _ => "squeeze.mp4", _ => TimeSpan.FromSeconds(50));
        int index = result.FindIndex(entry => entry.Source == "credit squeeze");
        Assert.Equal(day[0].Start + detected.Start, result[index].Start);
        Assert.Equal(TimeSpan.FromSeconds(35), result[index].Duration);
        Assert.Equal(detected.End, result[index + 1].InPoint);
        Assert.Equal(day[0].Duration - detected.End, result[index + 1].Duration);
        Assert.Equal(day.Sum(entry => entry.Duration.Ticks), result.Sum(entry => entry.Duration.Ticks));
        Assert.Empty(SqueezePlanner.Plan(day, "toons", "Toons", TimeZoneInfo.Utc, _ => settings, _ => TimeSpan.FromMinutes(21),
            detectedCredits: (_, _) => null));
    }

    [Fact]
    public void Custom_outros_remain_available_without_an_ocr_interval()
    {
        var settings = new CreditSqueezeSection { AutoDetectCredits = true };
        var plans = SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => settings, _ => null,
            detectedCredits: (_, _) => null);
        Assert.True(Assert.Single(plans).WholeEntry);
        Assert.False(plans[0].Job.DetectedCredits);
    }

    [Fact]
    public void Preview_source_identity_names_the_actual_show_episode_and_custom_outro()
    {
        var episode = new MediaItem { Id = "test", Title = "Help Wanted", SeriesName = "SpongeBob SquarePants", SeasonNumber = 1, EpisodeNumber = 1 };
        Assert.Equal("SpongeBob SquarePants — S01E01 · Help Wanted", SqueezePlanner.DescribeSource(episode));
        Assert.EndsWith("(custom outro)", SqueezePlanner.DescribeSource(episode, outro: true));
        Assert.All(Plan(Day(), new CreditSqueezeSection()), plan => Assert.False(string.IsNullOrWhiteSpace(plan.Job.SourceLabel)));
    }

    private static MediaItem Episode(string series, int number, TimeSpan? credits = null) => new()
    {
        Id = $"{series}-{number}",
        Title = $"{series} episode {number}",
        Kind = MediaKind.Episode,
        Duration = TimeSpan.FromMinutes(22),
        SeriesId = series,
        SeriesName = series,
        Path = $"/media/{series}/{number}.mkv",
        Attributes = credits is { } at
            ? new Dictionary<string, string> { [MediaItem.CreditsStartAttribute] = at.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) }.ToFrozenDictionary()
            : FrozenDictionary<string, string>.Empty
    };

    private static ScheduleEntry Programme(MediaItem item, DateTimeOffset start, TimeSpan? duration = null, bool outro = false) => new()
    {
        Start = start, Duration = duration ?? item.Duration, Kind = ScheduleEntryKind.Program, Item = item, IsSlotOutro = outro, BlockName = "Day"
    };

    private static ScheduleEntry Ads(DateTimeOffset start, TimeSpan length) => new()
    {
        Start = start, Duration = length, Kind = ScheduleEntryKind.Commercial, Item = TestMedia.Filler("ads", length)
    };

    /// <summary>
    /// 12:00 SpongeBob (credits marked at 21:00), ads, 12:30 Rugrats (no marker) and its 30-second outro, ads, 1:00 Hey
    /// Arnold, 1:30 Rocket Power.
    /// </summary>
    private static List<ScheduleEntry> Day()
    {
        MediaItem outro = new() { Id = "rugrats-outro", Title = "Rugrats outro", Duration = TimeSpan.FromSeconds(30), Path = "/media/Rugrats/extras/outro.mp4" };
        return
        [
            Programme(Episode("SpongeBob", 1, TimeSpan.FromMinutes(21)), Noon),
            Ads(Noon.AddMinutes(22), TimeSpan.FromMinutes(8)),
            Programme(Episode("Rugrats", 1), Noon.AddMinutes(30)),
            Programme(outro, Noon.AddMinutes(52), outro: true),
            Ads(Noon.AddMinutes(52.5), TimeSpan.FromMinutes(7.5)),
            Programme(Episode("Hey Arnold", 1), Noon.AddMinutes(60)),
            Programme(Episode("Rocket Power", 1), Noon.AddMinutes(90))
        ];
    }

    private static List<SqueezePlan> Plan(List<ScheduleEntry> entries, CreditSqueezeSection section) =>
        SqueezePlanner.Plan(entries, "toons", "Toons", TimeZoneInfo.Utc, _ => section, item => item.CreditsStart);

    [Fact]
    public void Canvas_images_follow_current_and_upcoming_programmes_for_credits_and_outros()
    {
        var shared = new GeneratedSharedImage
        {
            DefaultPath = "default.png",
            Shows = [new() { Show = "Rugrats", Path = "rugrats.png" }, new() { Show = "Day", Block = true, Path = "day.png" },
                     new() { Show = "Hey Arnold", Path = "arnold.png" }]
        };
        var canvas = SqueezeCanvas.Create("16:9");
        foreach (var selector in new string?[] { "watching", null, "next2", "next10" })
            canvas.Layers.Add(new() { Kind = GeneratedLayerKind.Image, VariableImage = "logo", VariableImageShow = selector, Path = "static.png" });
        var section = new CreditSqueezeSection
        {
            UseCanvas = true, Canvases = [canvas], ShowLater = false,
            VariableImages = [new() { Name = "logo", Context = GeneratedImageContext.UpNext, Shared = shared.Id }]
        };
        List<SqueezePlan> Plans() => SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => section,
            item => item.CreditsStart, images: new([shared]));
        var plans = Plans();
        static string[] Paths(SqueezePlan plan) => [.. plan.Job.Canvases![0].Layers.Skip(1).Select(layer => layer.Path!)];
        Assert.Equal(["day.png", "rugrats.png", "arnold.png", "default.png"], Paths(plans[0]));
        Assert.Equal(["rugrats.png", "arnold.png", "day.png", "default.png"], Paths(plans[1]));
        Assert.All(canvas.Layers.Skip(1), layer => Assert.Equal("static.png", layer.Path));
        shared.DefaultPath = "new.png";
        Assert.NotEqual(SqueezeRenderer.Key(plans[0].Job), SqueezeRenderer.Key(Plans()[0].Job));
    }

    [Fact]
    public void Marked_credits_and_shows_outros_are_squeezed_with_whats_next()
    {
        List<SqueezePlan> plans = Plan(Day(), new CreditSqueezeSection());

        Assert.Equal(2, plans.Count);
        SqueezePlan credits = plans[0];
        Assert.Equal((0, TimeSpan.FromMinutes(21), false, TimeSpan.FromMinutes(1)), (credits.Index, credits.From, credits.WholeEntry, credits.Job.Length));
        Assert.Equal(("Rugrats", "Rugrats episode 1", "12:30 PM"), (credits.Job.Next.Title, credits.Job.Next.Episode, credits.Job.Next.When));
        Assert.Equal(new[] { "Hey Arnold", "Rocket Power" }, credits.Job.Later.Select(later => later.Title));
        Assert.Equal("1 PM", credits.Job.Later[0].When);

        SqueezePlan outro = plans[1];
        Assert.Equal((3, true, TimeSpan.FromSeconds(30), "Hey Arnold"), (outro.Index, outro.WholeEntry, outro.Job.Length, outro.Job.Next.Title));
    }

    [Fact]
    public void A_squeeze_takes_the_credits_place_and_the_timeline_stays_whole()
    {
        List<ScheduleEntry> day = Day();
        List<SqueezePlan> plans = Plan(day, new CreditSqueezeSection());

        List<ScheduleEntry> squeezed = SqueezePlanner.Apply(day, plans, plan => $"/renders/{plan.Index}.mp4");

        Assert.Equal(day.Count + 1, squeezed.Count);
        Assert.Equal((TimeSpan.FromMinutes(21), true), (squeezed[0].Duration, squeezed[0].IsTrimmed));
        Assert.Equal(("/renders/0.mp4", Noon.AddMinutes(21), TimeSpan.FromMinutes(1), true), (squeezed[1].Item!.Path, squeezed[1].Start, squeezed[1].Duration, squeezed[1].IsSlotOutro));
        Assert.Equal(TimeSpan.Zero, squeezed[1].InPoint);
        Assert.Equal("/renders/3.mp4", squeezed[4].Item!.Path);
        // Day() leaves a gap after Hey Arnold (it has no break before Rocket Power), so the last pair isn't compared.
        List<ScheduleEntry> joined = [.. squeezed.SkipLast(1)];
        Assert.All(joined.Zip(joined.Skip(1)), pair => Assert.Equal(pair.First.End, pair.Second.Start));

        // Not made yet: the credits play as they are.
        Assert.Equal(day, SqueezePlanner.Apply(day, plans, _ => null));
    }

    [Fact]
    public void Each_show_can_have_its_own_odds_for_its_outro()
    {
        var section = new CreditSqueezeSection { CreditsChance = 0, Outros = { ["rugrats"] = 0 } };

        Assert.Empty(Plan(Day(), section));
        Assert.Equal(0, section.OutroChanceFor("Rugrats"));
        Assert.Equal(1, section.OutroChanceFor("Hey Arnold"));
    }

    [Fact]
    public void An_episode_followed_by_a_squeezed_outro_keeps_its_own_credits()
    {
        List<ScheduleEntry> day = Day();
        day[2] = Programme(Episode("Rugrats", 1, TimeSpan.FromMinutes(21)), Noon.AddMinutes(30));

        Assert.DoesNotContain(Plan(day, new CreditSqueezeSection()), plan => plan.Index == 2);
        Assert.Contains(Plan(day, new CreditSqueezeSection { Outros = { ["Rugrats"] = 0 } }), plan => plan.Index == 2);
    }

    [Theory]
    [InlineData(0.5)]   // starts before the part that plays has been on a minute
    [InlineData(21.95)] // too short to bother
    [InlineData(10)]    // twelve minutes of "credits": not credits
    public void Unlikely_credits_are_left_alone(double minutes)
    {
        List<ScheduleEntry> day = Day();
        day[0] = Programme(Episode("SpongeBob", 1, TimeSpan.FromMinutes(minutes)), Noon);

        Assert.DoesNotContain(Plan(day, new CreditSqueezeSection()), plan => plan.Index == 0);
    }

    [Fact]
    public void Nothing_is_squeezed_without_a_programme_after_it()
    {
        List<ScheduleEntry> day = [.. Day().Take(2)];

        Assert.Empty(Plan(day, new CreditSqueezeSection()));
    }

    [Fact]
    public void The_odds_are_kept_and_the_same_every_time()
    {
        List<ScheduleEntry> entries = [.. Enumerable.Range(0, 400).Select(index => Programme(Episode("Show", index), Noon.AddMinutes(30 * index)))];

        int squeezed = entries.Count(entry => SqueezePlanner.Rolls("toons", entry, "credits", 0.25));

        Assert.InRange(squeezed, 60, 140);
        Assert.Equal(squeezed, entries.Count(entry => SqueezePlanner.Rolls("toons", entry, "credits", 0.25)));
    }

    [Fact]
    public void The_credits_play_in_their_box_with_their_sound()
    {
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection { Animate = false, CreditsVolume = 0.8 })[0].Job;

        List<string> arguments = [.. SqueezeRenderer.Arguments(job, "frame.png", "out.mp4", 1280, 720, animate: false)];
        string graph = arguments[arguments.IndexOf("-filter_complex") + 1];

        // Side by side (the default): the credits against the left edge, 60% of the width.
        Rect box = job.Layout().Credits;
        Assert.Equal(new Rect(0, 144, 768, 432), box);
        Assert.Equal("1260", arguments[arguments.IndexOf("-ss") + 1]);
        Assert.Equal("/media/SpongeBob/1.mkv", arguments[arguments.IndexOf("-ss") + 5]);
        Assert.Contains("scale=768:432:force_original_aspect_ratio=decrease", graph, StringComparison.Ordinal);
        Assert.Contains("overlay=x='0+(768-w)/2':y='144+(432-h)/2'", graph, StringComparison.Ordinal);
        Assert.Contains("[1:a]asetpts=PTS-STARTPTS,volume=0.8,aresample=48000[a]", graph, StringComparison.Ordinal);
        Assert.Contains("[bg]null[panelled]", graph, StringComparison.Ordinal);

        // Shrinking into place is worked out per frame, at the size asked for; side by side, they grow back out at the end.
        Rect big = job.Layout(1920, 1080).Credits;
        string animated = string.Join(' ', SqueezeRenderer.Arguments(job, "frame.png", "out.mp4", 1920, 1080, animate: true));
        Assert.Contains("eval=frame", animated, StringComparison.Ordinal);
        Assert.Contains($"({big.Width}-1920)", animated, StringComparison.Ordinal);
        Assert.Contains("min(if(gte(t,", animated, StringComparison.Ordinal);

        // The panel slides in from its edge with them, so it never shows around credits that don't fill the picture.
        Assert.Contains("[stagebase][panelled]overlay=x='(1-min(", animated, StringComparison.Ordinal);
        Assert.Contains("[stage][box]overlay", animated, StringComparison.Ordinal);

        // Framed: two boxes on a background, shrinking in only.
        SqueezeJob framed = job with { Style = SqueezeStyle.Framed };
        Assert.Equal(new Rect(48, 176, 686, 386), framed.Layout().Credits);
        string framedGraph = string.Join(' ', SqueezeRenderer.Arguments(framed, "frame.png", "out.mp4", 1280, 720, animate: true));
        Assert.DoesNotContain("min(if(", framedGraph, StringComparison.Ordinal);
        Assert.Contains("[panelled]fade=t=in:st=0:d=0.9[stage]", framedGraph, StringComparison.Ordinal);

        // Silent credits: no sound track at all.
        Assert.DoesNotContain("[a]", string.Join(' ', SqueezeRenderer.Arguments(job, "frame.png", "out.mp4", 1280, 720, animate: false, creditsAudio: false)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_promo_plays_in_the_panel_once_the_credits_are_in_place_over_their_sound()
    {
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection())[0].Job with { PromoPath = "/promos/up-next.mp4", PromoLength = TimeSpan.FromSeconds(15), Side = CreditsSide.Right };
        SqueezeLayout layout = job.Layout();

        List<string> arguments = [.. SqueezeRenderer.Arguments(job, "frame.png", "out.mp4", 1280, 720, animate: false)];
        string graph = arguments[arguments.IndexOf("-filter_complex") + 1];

        Assert.True(layout.Credits.X >= layout.Panel.Right);
        Assert.Equal("/promos/up-next.mp4", arguments[arguments.IndexOf("/media/SpongeBob/1.mkv") + 2]);
        Assert.Contains("[2:v]setpts=PTS-STARTPTS+1.2/TB", graph, StringComparison.Ordinal);

        // It fades up from black as it starts and back down as it ends (at 16.2s).
        Assert.Contains("fade=t=in:st=1.2:d=0.4,fade=t=out:st=15.8:d=0.4[promo]", graph, StringComparison.Ordinal);
        Assert.Contains($"overlay=x='{layout.Picture.X}+({layout.Picture.Width}-w)/2'", graph, StringComparison.Ordinal);
        Assert.Contains("volume='if(between(t,1.2,16.2),0.15,1)':eval=frame", graph, StringComparison.Ordinal);
        Assert.Contains("adelay=1200:all=1", graph, StringComparison.Ordinal);
        Assert.Contains("amix=inputs=2:duration=first", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void The_panels_promo_is_picked_from_what_the_schedule_airs_nearby()
    {
        List<ScheduleEntry> day = Day();
        MediaItem upNext = new() { Id = "rugrats-next", Title = "Rugrats up next", Duration = TimeSpan.FromSeconds(15), Path = "/promos/rugrats-next.mp4" };
        MediaItem placeholder = new() { Id = "generated:Coming Up", Title = "Coming Up (generated)", Duration = TimeSpan.FromSeconds(10) };
        day[1] = Ads(Noon.AddMinutes(22), TimeSpan.FromMinutes(7) + TimeSpan.FromSeconds(35));
        day.Insert(2, new ScheduleEntry { Start = Noon.AddMinutes(29).AddSeconds(35), Duration = TimeSpan.FromSeconds(15), Kind = ScheduleEntryKind.UpNextPromo, Item = upNext });
        day.Insert(3, new ScheduleEntry
        {
            Start = Noon.AddMinutes(29).AddSeconds(50), Duration = TimeSpan.FromSeconds(10), Kind = ScheduleEntryKind.Promo, Item = placeholder, GeneratedTemplate = "Coming Up"
        });

        Assert.Equal((upNext, false), SqueezePlanner.PickPromo(day, 0, 4, [SqueezePromo.UpNext], "toons"));
        Assert.Equal(((MediaItem?)null, false), SqueezePlanner.PickPromo(day, 0, 4, [SqueezePromo.Eventually], "toons"));
        Assert.Equal(((MediaItem?)null, false), SqueezePlanner.PickPromo(day, 0, 4, [], "toons"));

        // A generated promo not made yet: the squeeze waits for it.
        Assert.Equal(((MediaItem?)null, true), SqueezePlanner.PickPromo(day, 0, 4, [SqueezePromo.ComingUp], "toons"));
        Assert.Equal("/promos/rugrats-next.mp4", Plan(day, new CreditSqueezeSection { Promos = [SqueezePromo.UpNext] })[0].Job.PromoPath);
        Assert.False(Plan(day, new CreditSqueezeSection { Promos = [SqueezePromo.UpNext] })[0].Job.WantsMadePromo);

        // The heading says what kind of promo is in the panel, and a Coming Up names the airing it's for.
        Assert.Equal("Up next", Plan(day, new CreditSqueezeSection { Promos = [SqueezePromo.UpNext] })[0].Job.Heading);
        List<ScheduleEntry> withComingUp = Day();
        withComingUp.Insert(2, new ScheduleEntry
        {
            Start = Noon.AddMinutes(29), Duration = TimeSpan.FromSeconds(15), Kind = ScheduleEntryKind.Promo, PromoTargetId = "Hey Arnold",
            Item = new MediaItem { Id = "arnold-promo", Title = "Hey Arnold promo", Duration = TimeSpan.FromSeconds(15), Path = "/promos/arnold.mp4" }
        });
        SqueezeJob comingUp = Plan(withComingUp, new CreditSqueezeSection { Promos = [SqueezePromo.ComingUp] })[0].Job;
        Assert.Equal(("Coming up", "Hey Arnold", "1 PM", "/promos/arnold.mp4"), (comingUp.Heading, comingUp.Next.Title, comingUp.Next.When, comingUp.PromoPath));
        Assert.Equal("Eventually", new CreditSqueezeSection().HeadingFor(SqueezePromo.Eventually));
        Assert.Equal("Sat 4 PM", SqueezePlanner.When(new DateTimeOffset(2026, 10, 10, 16, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, Noon));

        // None to be had: the channel's generated promos are asked to make one, for the next programme's start.
        SqueezeJob wanting = Plan(Day(), new CreditSqueezeSection { Promos = [SqueezePromo.Eventually, SqueezePromo.UpNext] })[0].Job;
        Assert.True(wanting.WantsMadePromo);
        Assert.Equal(("toons", "Day", Noon.AddMinutes(30)), (wanting.ChannelId, wanting.BlockName, wanting.NextStart));
        Assert.Equal(2, wanting.MakeKinds!.Count);
        Assert.False(Plan(Day(), new CreditSqueezeSection())[0].Job.WantsMadePromo);
    }

    [Fact]
    public void The_frame_is_a_picture_of_the_whole_screen()
    {
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection())[0].Job;

        byte[] png = SqueezeRenderer.DrawFrame(job, 1280, 720, art: null);

        Assert.True(png.Length > 1000);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);

        // Every style and side draws.
        foreach (SqueezeStyle style in Enum.GetValues<SqueezeStyle>())
        {
            foreach (CreditsSide side in Enum.GetValues<CreditsSide>())
            {
                Assert.True(SqueezeRenderer.DrawFrame(job with { Style = style, Side = side }, 640, 360, art: null).Length > 500);
                Assert.True(SqueezeRenderer.DrawFrame(job with
                {
                    Style = style, Side = side, CreditsFit = SqueezeFit.Crop, CreditsText = true, EndingShow = "SpongeBob", CreditsLine = "Thanks for watching",
                    PanelFit = SqueezeFit.Squeeze, PanelText = false, HeadingFont = "No Such Font"
                }, 640, 360, art: null).Length > 500);
            }
        }
    }

    [Theory]
    [InlineData(CreditsSide.Top, 0)]
    [InlineData(CreditsSide.Bottom, 360)]
    public void Side_by_side_on_the_top_or_bottom_puts_the_words_beside_the_picture(CreditsSide side, int bandTop)
    {
        SqueezeLayout layout = SqueezeLayout.Of(SqueezeStyle.SideBySide, side, 50);

        Assert.Equal(new Rect(320, bandTop, 640, 360), layout.Credits);
        Assert.True(layout.TextBeside);
        Assert.True(layout.Text.X > layout.Picture.Right);
        Assert.True(layout.Picture.Y >= layout.Panel.Y && layout.Picture.Bottom <= layout.Panel.Bottom);
        Assert.All(new[] { layout.Credits, layout.Picture, layout.Text }, rect => Assert.True(rect.Width % 2 == 0 && rect.Height % 2 == 0));
    }

    [Fact]
    public void Each_side_is_letterboxed_squeezed_or_cropped_and_can_go_without_text()
    {
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection { Animate = false })[0].Job;

        // Squeezed or cropped, the credits fill their whole column.
        SqueezeJob squeezed = job with { CreditsFit = SqueezeFit.Squeeze };
        Assert.Equal(new Rect(0, 0, 768, 720), squeezed.Layout().Credits);
        string graph = string.Join(' ', SqueezeRenderer.Arguments(squeezed, "frame.png", "out.mp4", 1280, 720, animate: false));
        Assert.Contains("scale=768:720,setsar=1", graph, StringComparison.Ordinal);

        SqueezeJob cropped = job with { CreditsFit = SqueezeFit.Crop };
        graph = string.Join(' ', SqueezeRenderer.Arguments(cropped, "frame.png", "out.mp4", 1280, 720, animate: false));
        Assert.Contains("scale=768:720:force_original_aspect_ratio=increase:force_divisible_by=2,crop=768:720", graph, StringComparison.Ordinal);

        // Shrinking while cropped: trimmed by a black picture the size of the box at each moment.
        graph = string.Join(' ', SqueezeRenderer.Arguments(cropped, "frame.png", "out.mp4", 1280, 720, animate: true));
        Assert.Contains("color=c=black:s=1280x720", graph, StringComparison.Ordinal);
        Assert.Contains("[cmask][fitted]overlay", graph, StringComparison.Ordinal);

        // ...starting from the whole picture with bars (as the episode played), easing to cropped as it shrinks.
        Assert.Contains("min((1280+(768-1280)*", graph, StringComparison.Ordinal);
        Assert.Contains("h='trunc(ow/dar/2)*2'", graph, StringComparison.Ordinal);
        string squeezing = string.Join(' ', SqueezeRenderer.Arguments(squeezed, "frame.png", "out.mp4", 1280, 720, animate: true));
        Assert.Contains("[cmask][fitted]overlay", squeezing, StringComparison.Ordinal);

        // With text, the credits leave room for it under them.
        SqueezeLayout captioned = (cropped with { CreditsText = true }).Layout();
        Assert.Equal(new Rect(0, 0, 768, 600), captioned.Credits);
        Assert.True(captioned.Caption.Y >= captioned.Credits.Bottom && !captioned.Caption.IsEmpty);
        Assert.True((job with { CreditsText = true }).Layout().Caption.Y >= job.Layout().Credits.Y);

        // The up-next side as just its video: the whole panel, no words.
        SqueezeLayout bare = (job with { PanelText = false }).Layout();
        Assert.Equal(bare.Panel, bare.Picture);
        Assert.True(bare.Text.IsEmpty);
        Assert.True((job with { Style = SqueezeStyle.Framed, PanelText = false }).Layout() is { } framed && framed.Picture.Height == framed.Credits.Height);

        // The promo is fitted the same way.
        SqueezeJob promo = job with { PromoPath = "/promos/up-next.mp4", PromoLength = TimeSpan.FromSeconds(15), PanelFit = SqueezeFit.Crop, PanelText = false };
        graph = string.Join(' ', SqueezeRenderer.Arguments(promo, "frame.png", "out.mp4", 1280, 720, animate: false));
        Assert.Contains("scale=512:720:force_original_aspect_ratio=increase:force_divisible_by=2,crop=512:720", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void The_boxes_take_the_shape_of_the_credits_and_the_promo()
    {
        const double FourThree = 4 / 3.0;

        // Side by side: 4:3 credits fill their column's width, taller than widescreen ones would.
        SqueezeLayout column = SqueezeLayout.Of(SqueezeStyle.SideBySide, CreditsSide.Left, 60, creditsAspect: FourThree);
        Assert.Equal(new Rect(0, 72, 768, 576), column.Credits);

        // ...and a 4:3 promo gets a 4:3 slot, centred across the panel, the words under it.
        SqueezeLayout promo = SqueezeLayout.Of(SqueezeStyle.SideBySide, CreditsSide.Left, 60, creditsAspect: FourThree, panelAspect: FourThree);
        Assert.Equal(432, promo.Picture.Width);
        Assert.Equal(324, promo.Picture.Height);
        Assert.True(promo.Text.Y > promo.Picture.Bottom && promo.Text.Height >= 150);

        // On the top or bottom: a 4:3 box in the band, and a narrower 4:3 slot with more room for the words beside it.
        SqueezeLayout band = SqueezeLayout.Of(SqueezeStyle.SideBySide, CreditsSide.Top, 50, creditsAspect: FourThree, panelAspect: FourThree);
        Assert.Equal(new Rect(400, 0, 480, 360), band.Credits);
        Assert.Equal((394, 296), (band.Picture.Width, band.Picture.Height));
        Assert.True(band.Text.X > band.Picture.Right && band.Text.Width > SqueezeLayout.Of(SqueezeStyle.SideBySide, CreditsSide.Top, 50).Text.Width);

        // Framed: the 4:3 box is as tall as there's room for, leaving the panel the width it doesn't need.
        SqueezeLayout framed = SqueezeLayout.Of(SqueezeStyle.Framed, CreditsSide.Left, 60, creditsAspect: FourThree, panelAspect: FourThree);
        SqueezeLayout wide = SqueezeLayout.Of(SqueezeStyle.Framed, CreditsSide.Left, 60);
        Assert.True(framed.Credits.Height > wide.Credits.Height);
        Assert.Equal(framed.Credits.Width * 3, framed.Credits.Height * 4, tolerance: 8);
        Assert.Equal(framed.Picture.Width * 3, framed.Picture.Height * 4, tolerance: 8);
        Assert.True(framed.Credits.Bottom <= 720 - 90 && framed.Picture.Bottom < framed.Text.Y);

        // Widescreen (or unknown) is laid out exactly as before.
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection { Animate = false })[0].Job;
        Assert.Equal(job.Layout(), (job with { CreditsAspect = 16 / 9.0, PromoAspect = 16 / 9.0 }).Layout());
        Assert.All(new[] { column.Credits, promo.Picture, band.Credits, band.Picture, framed.Credits, framed.Picture },
            rect => Assert.True(rect.Width % 2 == 0 && rect.Height % 2 == 0));
    }

    [Fact]
    public void A_preview_without_breaks_of_its_own_takes_the_channels_commercials()
    {
        DateTimeOffset start = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
        ScheduleEntry Ad(string path, int minutes) => new()
        {
            Start = start.AddMinutes(minutes), Duration = TimeSpan.FromSeconds(30), Kind = ScheduleEntryKind.Commercial,
            Item = new SchedularrTV.Core.Media.MediaItem { Id = path, Title = path, Duration = TimeSpan.FromSeconds(30), Path = path }
        };
        ScheduleEntry[] entries = [Ad("/ads/old.mp4", -60), Ad("/ads/a.mp4", 10), Ad("/ads/b.mp4", 40), Ad("/ads/a.mp4", 70), Ad("/ads/late.mp4", 60 * 8)];

        IReadOnlyList<SqueezeClip> pool = SqueezePlanner.CommercialsFrom(entries, start, "ch1");

        Assert.Equal(new[] { "/ads/a.mp4", "/ads/b.mp4" }, pool.Select(ad => ad.Path).Order());
        Assert.Empty(SqueezePlanner.CommercialsFrom([], start, "ch1"));
    }

    [Fact]
    public void A_videos_shape_is_read_with_its_pixels_own_shape()
    {
        Assert.Equal(4 / 3.0, SqueezeRenderer.AspectOf("width=640\nheight=480\nsample_aspect_ratio=1:1\n"));
        Assert.Equal(4 / 3.0, SqueezeRenderer.AspectOf("width=720\nheight=480\nsample_aspect_ratio=8:9\n"));
        Assert.Equal(16 / 9.0, SqueezeRenderer.AspectOf("width=720\nheight=480\nsample_aspect_ratio=32:27\n"));
        Assert.Equal(16 / 9.0, SqueezeRenderer.AspectOf("width=1920\nheight=1088\nsample_aspect_ratio=N/A\n"));
        Assert.Equal(2.4, SqueezeRenderer.AspectOf("width=1920\nheight=800\nsample_aspect_ratio=0:1\n")!.Value, 3);
        Assert.Null(SqueezeRenderer.AspectOf(""));

        // Commercials are joined in their shape when they share one, else widescreen.
        Assert.Equal(4 / 3.0, SqueezeRenderer.SharedShape([4 / 3.0, 4 / 3.0]));
        Assert.Equal(16 / 9.0, SqueezeRenderer.SharedShape([4 / 3.0, 16 / 9.0]));
        Assert.Equal(16 / 9.0, SqueezeRenderer.SharedShape([null, null]));
    }

    [Fact]
    public void Each_squeeze_picks_one_of_the_saved_looks_by_weight()
    {
        CreditSqueezeSection section = new() { Heading = "Next up", AccentColor = "#ff0000" };
        section.Templates.Add(new SqueezeTemplate { Name = "Framed", Style = SqueezeStyle.Framed, Heading = "Stay tuned", AccentColor = "#00ff00" });
        section.Templates.Add(new SqueezeTemplate { Name = "Unused", Enabled = false, Heading = "Never" });

        List<ScheduleEntry> entries = [.. Enumerable.Range(0, 200).Select(index => Programme(Episode("Show", index), Noon.AddMinutes(30 * index)))];
        List<SqueezeLook> picks = [.. entries.Select(entry => section.LookFor("toons", entry.Start))];

        // Both enabled looks get picked, about evenly; the one that's off never is; the same airing always gets the same one.
        Assert.InRange(picks.Count(look => look is SqueezeTemplate), 60, 140);
        Assert.DoesNotContain(picks, look => look is SqueezeTemplate { Name: "Unused" });
        Assert.Equal(picks, entries.Select(entry => section.LookFor("toons", entry.Start)));

        // A weight of 0 keeps a look out.
        section.Weight = 0;
        Assert.All(entries.Take(20), entry => Assert.IsType<SqueezeTemplate>(section.LookFor("toons", entry.Start)));

        // The squeeze takes everything about its look from the one picked.
        SqueezeJob job = Plan(Day(), section)[0].Job;
        Assert.Equal(("Stay tuned", "#00ff00", SqueezeStyle.Framed), (job.Heading, job.AccentColor, job.Style));

        // Previewing one template uses only it.
        Assert.Equal("Next up", Plan(Day(), section.WithOnly(new SqueezeLook { Heading = "Next up" }))[0].Job.Heading);
    }

    [Fact]
    public void Main_can_be_renamed_and_deleted_without_reappearing_after_reload()
    {
        var section = new CreditSqueezeSection { MainName = "Evening credits" };
        var saved = new SqueezeTemplate { Name = "Classic credits", Heading = "Classic" };
        section.Templates.Add(saved);
        Assert.True(section.RemoveLook(section));
        Assert.False(section.IncludeMain);
        Assert.Same(saved, Assert.Single(section.Looks()));
        Assert.All(Plan(Day(), section), plan => Assert.Equal("Classic", plan.Job.Heading));
        var loaded = SchedulerConfigLoader.ConvertSection<CreditSqueezeSection>(section)!;
        Assert.Equal("Evening credits", loaded.MainName);
        Assert.False(loaded.IncludeMain);
        Assert.IsType<SqueezeTemplate>(Assert.Single(loaded.Looks()));
        Assert.True(loaded.RemoveLook(loaded.Templates[0]));
        Assert.Empty(loaded.Looks());
        Assert.Empty(Plan(Day(), loaded));
    }

    [Fact]
    public void A_deleted_main_is_not_a_fallback_for_disabled_templates_and_previews_still_work()
    {
        var section = new CreditSqueezeSection { IncludeMain = false, Templates = [new() { Name = "Paused", Enabled = false }] };
        Assert.Empty(section.Looks());
        Assert.Empty(Plan(Day(), section));
        Assert.NotEmpty(Plan(Day(), section.WithOnly(section.Templates[0])));
        section.Templates[0].Enabled = true;
        Assert.NotEmpty(Plan(Day(), section));
        section.Templates[0].Weight = 0;
        Assert.Empty(Plan(Day(), section));
    }

    [Fact]
    public void A_promo_longer_than_the_credits_plays_on_full_screen_taking_time_from_the_break()
    {
        List<ScheduleEntry> day = Day();
        SqueezePlan plan = Plan(day, new CreditSqueezeSection())[0];
        SqueezeJob job = plan.Job with { PromoPath = "/promos/long.mp4", PromoLength = TimeSpan.FromSeconds(90) };

        // The break after SpongeBob's credits (8 minutes of ads) has room, less a second.
        Assert.Equal(TimeSpan.FromMinutes(8) - TimeSpan.FromSeconds(1), job.MaxExtra);
        SqueezeJob fitted = SqueezeRenderer.FittedToPromo(job);
        Assert.Equal((TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(31.2)), (fitted.Length, fitted.Extra));

        // After the credits, the promo grows from its slot to fill the picture and plays to its end, sound and all.
        List<string> arguments = [.. SqueezeRenderer.Arguments(fitted, "frame.png", "out.mp4", 1280, 720, animate: true)];
        string graph = arguments[arguments.IndexOf("-filter_complex") + 1];
        Assert.Contains("[v0][promo]overlay", graph, StringComparison.Ordinal);
        Assert.Contains("amix=inputs=2:duration=longest", graph, StringComparison.Ordinal);
        // Found by name, not counted from the end: the encoder's arguments vary by machine (a 2-core CI runner counts as
        // low-power and adds -threads 2).
        Assert.Equal("91.2", arguments[arguments.LastIndexOf("-t") + 1]);
        Assert.Equal("60", arguments[arguments.IndexOf("/media/SpongeBob/1.mkv") - 2]);

        // In the schedule, it runs on into the break, whose end is cut short; the next programme starts on time.
        List<ScheduleEntry> applied = SqueezePlanner.Apply(day, [plan], _ => "/renders/squeeze.mp4", _ => TimeSpan.FromSeconds(31.2));
        ScheduleEntry squeeze = applied.Single(entry => entry.Source == "credit squeeze");
        ScheduleEntry ads = applied[applied.IndexOf(squeeze) + 1];
        Assert.Equal(TimeSpan.FromSeconds(91.2), squeeze.Duration);
        Assert.Equal((squeeze.End, TimeSpan.FromMinutes(8) - TimeSpan.FromSeconds(31.2), true), (ads.Start, ads.Duration, ads.IsTrimmed));
        Assert.Equal(Noon.AddMinutes(30), applied.First(entry => entry.Item?.SeriesName == "Rugrats").Start);

        // A preview runs as long as its promo: a short one cuts the credits short, and with none it's 20 seconds.
        Assert.Equal(TimeSpan.FromSeconds(11.2), SqueezeRenderer.FittedToPromo(job with { PromoLength = TimeSpan.FromSeconds(10), FitToPromo = true }).Total);
        Assert.Equal(TimeSpan.FromSeconds(20), SqueezeRenderer.FittedToPromo(plan.Job with { FitToPromo = true }).Total);
    }

    [Fact]
    public void The_panel_can_play_commercials_from_later_breaks()
    {
        // Ads in the break straight after the credits, and in the one after Rugrats.
        List<ScheduleEntry> day = Day();
        day[1] = new ScheduleEntry
        {
            Start = Noon.AddMinutes(22), Duration = TimeSpan.FromMinutes(8), Kind = ScheduleEntryKind.Commercial,
            Item = new MediaItem { Id = "next-break", Title = "Soda", Duration = TimeSpan.FromSeconds(30), Path = "/ads/soda.mp4" }
        };
        day[4] = new ScheduleEntry
        {
            Start = Noon.AddMinutes(52.5), Duration = TimeSpan.FromSeconds(30), Kind = ScheduleEntryKind.Commercial,
            Item = new MediaItem { Id = "later-a", Title = "Cereal", Duration = TimeSpan.FromSeconds(30), Path = "/ads/cereal.mp4" }
        };
        day.Insert(5, new ScheduleEntry
        {
            Start = Noon.AddMinutes(53), Duration = TimeSpan.FromSeconds(15), Kind = ScheduleEntryKind.Commercial,
            Item = new MediaItem { Id = "later-b", Title = "Toys", Duration = TimeSpan.FromSeconds(15), Path = "/ads/toys.mp4" }
        });

        SqueezeJob job = Plan(day, new CreditSqueezeSection { Panel = SqueezePanel.Commercials, Promos = [SqueezePromo.UpNext] })[0].Job;

        Assert.Equal(SqueezePanel.Commercials, job.Panel);
        Assert.False(job.WantsMadePromo);
        Assert.Equal(new[] { "/ads/cereal.mp4", "/ads/toys.mp4" }, job.Commercials!.Select(ad => ad.Path).Order());

        // As many as fit, in order, until what's left is too short for any.
        List<SqueezeClip> fill = SqueezePlanner.FillWith(
            [new("/a.mp4", TimeSpan.FromSeconds(30)), new("/b.mp4", TimeSpan.FromSeconds(30)), new("/c.mp4", TimeSpan.FromSeconds(15))], TimeSpan.FromSeconds(50));
        Assert.Equal(new[] { "/a.mp4", "/c.mp4" }, fill.Select(ad => ad.Path));
        Assert.Null(Plan(day, new CreditSqueezeSection())[0].Job.Commercials);
    }

    [Fact]
    public void Episodes_without_known_credits_can_have_their_end_squeezed()
    {
        TimeSpan ninety = TimeSpan.FromSeconds(90);
        List<SqueezePlan> plans = SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => new CreditSqueezeSection(), item => item.CreditsStart,
            assumedCredits: ninety);

        // SpongeBob's marked credits, Rugrats' outro, and now Hey Arnold's last 90 seconds (Rocket Power has nothing after it).
        Assert.Equal(new[] { 0, 3, 5 }, plans.Select(plan => plan.Index));
        Assert.Equal((TimeSpan.FromMinutes(22) - ninety, ninety), (plans[2].From, plans[2].Job.Length));

        // A channel's own setting wins; zero turns it off.
        Assert.Equal(2, SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => new CreditSqueezeSection { AssumedCreditsSeconds = 0 },
            item => item.CreditsStart, assumedCredits: ninety).Count);

        // Only the part of an episode that plays to its end.
        MediaItem episode = Episode("Hey Arnold", 2);
        Assert.Null(SqueezePlanner.Assumed(Programme(episode, Noon, TimeSpan.FromMinutes(10)), episode, ninety));
        Assert.Equal(TimeSpan.FromMinutes(22) - ninety,
            SqueezePlanner.Assumed(Programme(episode, Noon, TimeSpan.FromMinutes(22)), episode, ninety));
    }

    [Fact]
    public void A_background_video_loops_under_the_frame()
    {
        SqueezeJob job = Plan(Day(), new CreditSqueezeSection { BackgroundPath = "/backgrounds/loop.mp4" })[0].Job;

        List<string> arguments = [.. SqueezeRenderer.Arguments(job, "frame.png", "out.mp4", 1280, 720, animate: false)];
        string graph = arguments[arguments.IndexOf("-filter_complex") + 1];

        Assert.Equal("/backgrounds/loop.mp4", job.BackgroundPath);
        Assert.Equal("-1", arguments[arguments.IndexOf("-stream_loop") + 1]);
        Assert.Contains("[2:v]setpts=PTS-STARTPTS,scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720", graph, StringComparison.Ordinal);
        Assert.Contains("[bgv][0:v]overlay=0:0", graph, StringComparison.Ordinal);

        // A picture is drawn into the frame instead.
        Assert.DoesNotContain("-stream_loop", SqueezeRenderer.Arguments(job with { BackgroundPath = "/backgrounds/still.png" }, "frame.png", "out.mp4", 1280, 720, animate: false));
    }

    [Fact]
    public void A_show_can_have_its_own_layout_here_or_on_every_channel()
    {
        CreditSqueezeSection everywhere = new() { Enabled = false };
        everywhere.Shows["spongebob"] = new SqueezeLayoutChoice { Style = SqueezeStyle.Framed, Side = CreditsSide.Right, SplitPercent = 70 };
        CreditSqueezeSection channel = new() { Side = CreditsSide.Bottom };

        SqueezeJob job = SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => channel, item => item.CreditsStart, everywhere)[0].Job;
        Assert.Equal((SqueezeStyle.Framed, CreditsSide.Right, 70), (job.Style, job.Side, job.SplitPercent));

        // The channel's own wins over every channel's.
        channel.Shows["SpongeBob"] = new SqueezeLayoutChoice { Side = CreditsSide.Top, SplitPercent = 40 };
        job = SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => channel, item => item.CreditsStart, everywhere)[0].Job;
        Assert.Equal((SqueezeStyle.SideBySide, CreditsSide.Top, 40), (job.Style, job.Side, job.SplitPercent));

        // Other shows (Rugrats' outro) use the channel's.
        SqueezeJob outro = SqueezePlanner.Plan(Day(), "toons", "Toons", TimeZoneInfo.Utc, _ => channel, item => item.CreditsStart, everywhere)[1].Job;
        Assert.Equal(CreditsSide.Bottom, outro.Side);
    }

    [Fact]
    public void A_shows_preview_uses_its_outro_its_credits_or_the_end_of_an_episode()
    {
        CreditSqueezeSection section = new();
        TimeSpan twenty = TimeSpan.FromSeconds(20);

        var rugrats = SqueezePlanner.PreviewFor(Day(), "Rugrats", section, null, "toons", "Toons", TimeZoneInfo.Utc, item => item.CreditsStart, twenty);
        var spongebob = SqueezePlanner.PreviewFor(Day(), "SpongeBob", section, null, "toons", "Toons", TimeZoneInfo.Utc, item => item.CreditsStart, twenty);
        var arnold = SqueezePlanner.PreviewFor(Day(), "Hey Arnold", section, null, "toons", "Toons", TimeZoneInfo.Utc, item => item.CreditsStart, twenty);

        Assert.Equal(SqueezePlanner.PreviewSource.Outro, rugrats?.Source);
        Assert.Equal((SqueezePlanner.PreviewSource.Credits, TimeSpan.FromMinutes(21), twenty), (spongebob?.Source, spongebob?.Plan.From, spongebob?.Plan.Job.Length));
        Assert.Equal((SqueezePlanner.PreviewSource.LastSeconds, TimeSpan.FromMinutes(22) - twenty), (arnold?.Source, arnold?.Plan.From));

        // Nothing follows the last programme.
        Assert.Null(SqueezePlanner.PreviewFor(Day(), "Rocket Power", section, null, "toons", "Toons", TimeZoneInfo.Utc, item => item.CreditsStart, twenty));
        Assert.Equal(new[] { "Hey Arnold", "Rugrats", "SpongeBob" }, SqueezePlanner.ShowsOn(Day()));
    }

    [Theory]
    [InlineData("Credits", 20.5, 20.5)]
    [InlineData("End Credits", 21.0, 21.0)] // written as doubles: xUnit won't turn an int into a double?
    [InlineData("Outro", 21.5, 21.5)]
    [InlineData("Opening Credits", 21, null)]
    [InlineData("Credits", 2, null)]
    [InlineData("Act 3", 21, null)]
    public void A_chapter_named_for_the_credits_marks_them(string name, double minutes, double? expected)
    {
        TimeSpan? found = JellyfinMediaLibrary.CreditsChapter(TimeSpan.FromMinutes(22),
            [(TimeSpan.Zero, "Intro"), (TimeSpan.FromMinutes(minutes), name)]);

        Assert.Equal(expected is { } at ? TimeSpan.FromMinutes(at) : null, found);
    }
}
