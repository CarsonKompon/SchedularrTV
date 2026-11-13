using SchedularrTV.Core.Configuration;
using SchedularrTV.CreditSqueeze;
using SchedularrTV.GeneratedPromos;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class SqueezePanelClipsTests
{
    private static SqueezeJob Job(TimeSpan length) => new("source.mp4", TimeSpan.FromMinutes(20), length,
        new("Next Show", null, "8 PM", null), [], "Channel", "Up next", "#ffffff", "#000000", 1, false, Panel: SqueezePanel.Commercials);

    private static SqueezeClip Clip(string name, double seconds) => new(name + ".mp4", TimeSpan.FromSeconds(seconds));

    [Fact]
    public void A_set_number_of_clips_that_fit_are_picked_and_the_squeeze_ends_with_them()
    {
        var job = SqueezePlanner.WithPanelClips(Job(TimeSpan.FromSeconds(40)), [Clip("a", 15), Clip("b", 15), Clip("c", 15), Clip("d", 10)], 2);

        Assert.Equal(new[] { "a.mp4", "b.mp4" }, job.Commercials!.Select(clip => clip.Path));
        Assert.Equal(2, job.PanelClipCount);
        // The panel starts once the credits are in place, then plays 30 seconds of clips.
        Assert.InRange(job.Length.TotalSeconds, SqueezeRenderer.PromoStart.TotalSeconds + 30, SqueezeRenderer.PromoStart.TotalSeconds + 30.5);
        Assert.Equal("a.mp4", job.PromoPath);
        Assert.Null(job.MakeKinds);
    }

    [Fact]
    public void Clips_that_do_not_fit_are_skipped_and_fewer_play()
    {
        var job = SqueezePlanner.WithPanelClips(Job(TimeSpan.FromSeconds(40)), [Clip("a", 15), Clip("b", 15), Clip("c", 15), Clip("d", 10), Clip("e", 5)], 4);
        // 38.8 seconds of room: 15 + 15 + (c and d don't fit) + 5.
        Assert.Equal(new[] { "a.mp4", "b.mp4", "e.mp4" }, job.Commercials!.Select(clip => clip.Path));
    }

    [Fact]
    public void Automatic_leaves_the_squeeze_alone_and_none_fitting_keeps_its_length()
    {
        var job = Job(TimeSpan.FromSeconds(40));
        Assert.Same(job, SqueezePlanner.WithPanelClips(job, [Clip("a", 15)], 0));

        var none = SqueezePlanner.WithPanelClips(job, [Clip("long", 90)], 2);
        Assert.Equal(job.Length, none.Length);
        Assert.Empty(none.Commercials!);
    }

    [Fact]
    public void A_stretched_canvas_is_fitted_so_the_clips_still_end_with_the_squeeze()
    {
        var canvas = new SqueezeCanvas { TimelineSeconds = 60, FitTimingToCredits = true };
        canvas.Layers.Add(new GeneratedLayer { Kind = GeneratedLayerKind.Video, Start = TimeSpan.FromSeconds(6), Width = 100, Height = 100,
            Video = new GeneratedVideoOptions { Episode = SqueezeCanvas.Panel } });
        var job = SqueezePlanner.WithPanelClips(Job(TimeSpan.FromSeconds(60)) with { Canvases = [canvas] }, [Clip("a", 20), Clip("b", 20)], 2);

        double panelStarts = 6 * canvas.TimingScale(job.Length);
        Assert.True(job.Length.TotalSeconds < 60);
        Assert.InRange(job.Length.TotalSeconds - (panelStarts + 40), 0, 0.5);
    }

    [Fact]
    public void A_shows_intro_clip_is_never_what_is_up_next()
    {
        var intro = new SchedularrTV.Core.Scheduling.ScheduleEntry { Start = DateTimeOffset.UnixEpoch, Duration = TimeSpan.FromSeconds(30),
            Kind = SchedularrTV.Core.Scheduling.ScheduleEntryKind.Program, IsSlotIntro = true,
            Item = new SchedularrTV.Core.Media.MediaItem { Id = "intro", Title = "Little Bear Intro", Path = "intro.mkv" } };
        var episode = intro with { IsSlotIntro = false, Item = new SchedularrTV.Core.Media.MediaItem { Id = "ep", Title = "Pilot", SeriesName = "Little Bear", Path = "ep.mkv" } };

        Assert.False(SqueezePlanner.IsUpcomingProgramme(intro));
        Assert.False(SqueezePlanner.IsUpcomingProgramme(intro with { IsSlotIntro = false, IsSlotOutro = true }));
        Assert.True(SqueezePlanner.IsUpcomingProgramme(episode));
        // After the episode before: the intro is skipped, and the show's own episode is what's next.
        Assert.Equal(2, SqueezePlanner.NextProgramme([episode with { Item = new() { Id = "before", Title = "Before", Path = "b.mkv" } }, intro, episode], 0));
    }

    [Fact]
    public void A_ducked_sound_dips_while_another_plays_and_comes_back_after()
    {
        var levels = SqueezeAudio.Duck(null, [(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5))], 0.2, TimeSpan.FromSeconds(10))!;

        double At(double seconds) => levels.Single(point => Math.Abs(point.At.TotalSeconds - seconds) < 0.0001).Level;
        Assert.Equal(1, At(0), 3);
        Assert.Equal(1, At(2 - SqueezeAudio.Ramp.TotalSeconds), 3);
        Assert.Equal(0.2, At(2), 3);
        Assert.Equal(0.2, At(5), 3);
        Assert.Equal(1, At(5 + SqueezeAudio.Ramp.TotalSeconds), 3);
        Assert.Equal(1, At(10), 3);

        Assert.Null(SqueezeAudio.Duck(null, [], 0.2, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Credits_set_to_duck_go_quiet_under_the_panel_while_its_clips_play()
    {
        var canvas = new SqueezeCanvas { TimelineSeconds = 20, FitTimingToCredits = false };
        canvas.Layers.Add(new GeneratedLayer { Kind = GeneratedLayerKind.Video, Width = 100, Height = 100,
            TransitionIn = GeneratedTransition.None, TransitionOut = GeneratedTransition.None,
            Video = new GeneratedVideoOptions { Episode = SqueezeCanvas.Credits, IncludeAudio = true, DuckUnderOtherVideos = 0.1 } });
        canvas.Layers.Add(new GeneratedLayer { Kind = GeneratedLayerKind.Video, Start = TimeSpan.FromSeconds(2), Width = 100, Height = 100,
            TransitionIn = GeneratedTransition.None, TransitionOut = GeneratedTransition.None,
            Video = new GeneratedVideoOptions { Episode = SqueezeCanvas.Panel, IncludeAudio = true } });
        var job = Job(TimeSpan.FromSeconds(20)) with { PromoPath = "panel.mp4", PromoLength = TimeSpan.FromSeconds(10) };

        var sounds = canvas.Compose(job).LayerAudio;

        var credits = sounds.Single(sound => sound.Path == "source.mp4").Levels!;
        Assert.Contains(credits, point => Math.Abs(point.At.TotalSeconds - 2) < 0.01 && Math.Abs(point.Level - 0.1) < 0.01);
        Assert.Contains(credits, point => Math.Abs(point.At.TotalSeconds - 12) < 0.01 && Math.Abs(point.Level - 0.1) < 0.01);
        Assert.Contains(credits, point => point.At.TotalSeconds > 12.3 && Math.Abs(point.Level - 1) < 0.01);
        // The panel itself isn't ducked.
        Assert.DoesNotContain(sounds.Single(sound => sound.Path == "panel.mp4").Levels!, point => point.Level is > 0.05 and < 0.95);
    }
}
