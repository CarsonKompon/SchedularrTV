using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;
using SchedularrTV.Core.Publishing;
using SchedularrTV.Core.Query;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.Plugins.Playout;
using SchedularrTV.Service;
using SchedularrTV.Service.Editor;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class ScheduleProgressTests
{
    [Fact]
    public async Task Automatic_config_save_trigger_uses_selective_rebuilding()
    {
        using var fixture = new Fixture(new ControlledLibrary(false));
        fixture.Save(config => config.Settings.RebuildInterval = TimeSpan.FromDays(1));
        using var service = fixture.CreateRebuildService();
        try
        {
            await service.StartAsync(CancellationToken.None);
            var initial = await fixture.Publisher.Published.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Publisher.Published = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Save(config => config.Channels[0].MaxBreak = TimeSpan.FromMinutes(2));
            var changed = await fixture.Publisher.Published.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotSame(initial[0], changed[0]);
            Assert.Same(initial[1], changed[1]);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Saving_one_channel_only_builds_that_channel_and_publishes_the_complete_lineup()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        IReadOnlyList<ChannelSchedule> initial = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);
        library.Queries.Clear();
        var updates = new List<ScheduleRebuildProgress>();
        fixture.Coordinator.StateChanged += () =>
        {
            lock (updates)
            {
                if (fixture.Coordinator.Progress is { } progress) updates.Add(progress);
            }
        };
        fixture.Save(config => config.Channels[0].MaxBreak = TimeSpan.FromMinutes(2));

        IReadOnlyList<ChannelSchedule> changed = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);

        Assert.NotSame(initial[0], changed[0]);
        Assert.Same(initial[1], changed[1]);
        Assert.NotEmpty(library.Queries);
        Assert.DoesNotContain(library.Queries, query => query.Contains("Second", StringComparison.Ordinal));
        Assert.All(updates, progress => Assert.Equal(1, progress.TotalChannels));
        Assert.Equal(2, fixture.Publisher.Calls);
        Assert.Equal(changed, fixture.Publisher.Latest);

        library.Queries.Clear();
        fixture.Save(_ => { });
        Assert.Same(changed, await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true));
        Assert.Empty(library.Queries);
        Assert.Equal(2, fixture.Publisher.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Collection_changes_only_rebuild_dependent_channels_including_nested_references(bool inBlock)
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        fixture.Save(config =>
        {
            config.GlobalCollections["shared"] = new ContentSelector { Include = [new ContentInclude { Show = "First" }] };
            config.GlobalCollections["alias"] = new ContentSelector { Collection = "shared" };
            if (inBlock)
            {
                config.Channels[0].Blocks.Add(new BlockConfig
                {
                    Name = "Archive only", FollowOnly = true,
                    InterstitialShows = new ContentSelector { Collection = "alias" }
                });
            }
            else config.Channels[0].BaseRotation = new ContentSelector { Collection = "alias" };
        });
        var initial = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        fixture.Save(config => config.GlobalCollections["shared"].Order = PlaybackOrder.Random);
        var changed = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.NotSame(initial[0], changed[0]);
        Assert.Same(initial[1], changed[1]);

        library.Queries.Clear();
        fixture.Save(config => config.GlobalCollections["unused"] = new ContentSelector { Query = "*" });
        Assert.Same(changed, await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true));
        Assert.Empty(library.Queries);
        Assert.Equal(2, fixture.Publisher.Calls);
    }

    [Fact]
    public async Task Timer_that_observes_a_saved_edit_replans_it_before_recording_the_inputs()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        fixture.Save(config => config.Channels[0].BaseRotation = new ContentSelector { Include = [new ContentInclude { Show = "Second" }] });
        var updated = await fixture.Coordinator.RebuildAsync(false, false, CancellationToken.None);
        Assert.Contains(updated[0].Entries, entry => entry.Item?.SeriesName == "Second");
        Assert.Same(updated, await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true));
    }

    [Fact]
    public async Task Shared_settings_rebuild_all_channels_and_removing_a_channel_only_republishes()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        var initial = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);
        fixture.Save(config => config.Settings.Seed = "new seed");
        var rebuilt = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.NotSame(initial[0], rebuilt[0]);
        Assert.NotSame(initial[1], rebuilt[1]);

        library.Queries.Clear();
        fixture.Save(config => config.Channels.RemoveAt(1));
        var remaining = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Same(rebuilt[0], Assert.Single(remaining));
        Assert.Empty(library.Queries);
        Assert.Equal(3, fixture.Publisher.Calls);
        Assert.Equal(remaining, fixture.Publisher.Latest);
    }

    [Fact]
    public async Task Failed_build_keeps_its_old_plan_and_retries_without_rebuilding_successful_neighbors()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        var initial = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        fixture.Save(config => config.Channels[1].MaxBreak = TimeSpan.FromMinutes(2));
        library.FailSecond = true;
        var failed = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        Assert.Same(initial[0], failed[0]);
        Assert.Same(initial[1], failed[1]);
        Assert.Single(fixture.Coordinator.Failures);

        library.FailSecond = false;
        library.Queries.Clear();
        var retried = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        Assert.Same(initial[0], retried[0]);
        Assert.NotSame(initial[1], retried[1]);
        Assert.Empty(fixture.Coordinator.Failures);
        Assert.DoesNotContain(library.Queries, query => query.Contains("First", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Saves_during_a_build_are_compared_with_the_inputs_that_actually_built_each_channel()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        var initial = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        fixture.Save(config => config.Channels[0].MaxBreak = TimeSpan.FromMinutes(2));
        library.Pause();
        var active = fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        await library.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Save(config => config.Channels[1].MaxBreak = TimeSpan.FromMinutes(3));
        var queued = fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        library.Release.TrySetResult();
        var firstSave = await active;
        var secondSave = await queued;
        Assert.NotSame(initial[0], firstSave[0]);
        Assert.Same(initial[1], firstSave[1]);
        Assert.Same(firstSave[0], secondSave[0]);
        Assert.NotSame(firstSave[1], secondSave[1]);
        Assert.Same(secondSave, await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true));
    }

    [Fact]
    public async Task Negative_mirror_extends_the_existing_source_beyond_the_guide_horizon()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 24, 1, 15, 0, TimeSpan.Zero));
        using var fixture = new Fixture(new ControlledLibrary(false), clock: clock);
        var initial = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);
        var shift = TimeSpan.FromHours(-3);
        fixture.Save(config => config.Channels.Add(new ChannelConfig
        {
            Id = "east", Name = "East", Number = 3, MirrorOf = "FIRST", MirrorDelay = shift
        }));
        var schedules = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Equal(initial[0].Entries, schedules[0].Entries.Take(initial[0].Entries.Count));
        Assert.True(schedules[2].End >= clock.Now.AddHours(1));
        Assert.Contains(schedules[2].Entries, e => e.Start <= clock.Now && e.End > clock.Now);
        Assert.Equal(schedules[0].Entries.Select(e => e with { Start = e.Start + shift }), schedules[2].Entries);

        clock.Now += TimeSpan.FromMinutes(45);
        await fixture.Coordinator.RefreshAsync();
        Assert.Contains(fixture.Publisher.Latest[0].Entries, e => e.Start <= clock.Now && e.End > clock.Now);
        Assert.True(fixture.Publisher.Latest[2].End >= clock.Now.AddHours(1));
    }

    [Fact]
    public async Task Adding_a_delayed_mirror_keeps_the_live_plan_and_replays_history_across_rebuilds()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 24, 1, 15, 0, TimeSpan.Zero));
        using var fixture = new Fixture(new ControlledLibrary(false), clock: clock);
        var initial = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);
        var delay = TimeSpan.FromHours(3);
        fixture.Save(config => config.Channels.Insert(0, new ChannelConfig
        {
            Id = "west", Name = "West", Number = 3, MirrorOf = "FIRST", MirrorDelay = delay
        }));
        var schedules = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Equal(initial[0].Entries, schedules[1].Entries.Where(e => e.Start >= initial[0].Start));
        Assert.Equal("schedularrtv.3", fixture.Publisher.Latest[0].TvgId);
        Assert.Contains(schedules[0].Entries, e => e.Start <= clock.Now && e.End > clock.Now);
        Assert.Equal(schedules[1].Entries.Select(e => e with { Start = e.Start + delay }), schedules[0].Entries);
        var first = schedules[0].Entries.First(e => e.Start == clock.Now + delay);
        clock.Now += TimeSpan.FromMinutes(30);
        await fixture.Coordinator.RefreshAsync();
        Assert.Contains(first, fixture.Publisher.Latest[0].Entries);
        Assert.Null(await fixture.Coordinator.RebuildChannelAsync("first", CancellationToken.None));
        Assert.Equal(fixture.Publisher.Latest[1].Entries.Select(e => e with { Start = e.Start + delay }),
            fixture.Publisher.Latest[0].Entries);
    }

    [Fact]
    public async Task Disabling_a_source_withdraws_its_mirrors_and_reenabling_restores_them()
    {
        using var fixture = new Fixture(new ControlledLibrary(false));
        fixture.Save(config =>
        {
            config.Channels[1].MirrorOf = "first";
            config.Channels[1].MirrorDelay = TimeSpan.FromHours(3);
        });
        await fixture.Coordinator.RefreshAsync();
        Assert.Equal(2, fixture.Publisher.Latest.Count);
        fixture.Save(config => config.Channels[0].Disabled = true);
        Assert.Empty(await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true));
        Assert.Empty(fixture.Publisher.Latest);
        Assert.NotNull(await fixture.Coordinator.RebuildChannelAsync("first", CancellationToken.None));
        fixture.Save(config => config.Channels[0].Disabled = null);
        await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Equal(2, fixture.Publisher.Latest.Count);
        Assert.Equal(fixture.Publisher.Latest[0].Start.AddHours(3), fixture.Publisher.Latest[1].Start);
        fixture.Save(config => config.Channels[1].Disabled = true);
        await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Equal("first", Assert.Single(fixture.Publisher.Latest).ChannelId);
    }

    [Fact]
    public async Task Plugin_feed_toggles_survive_republication_and_leave_other_schedules_alone()
    {
        using var fixture = new Fixture(new ControlledLibrary(false), externalSources: [new TestFeedSource()]);
        var coordinator = fixture.Coordinator;
        var original = await coordinator.RebuildAsync(true, true, CancellationToken.None);
        Assert.Equal(2, coordinator.External.Count);

        var editor = fixture.CreateEditor();
        editor.SetExternalDisabled("iptv-acme-1001", true);
        await coordinator.RepublishAsync(CancellationToken.None);
        Assert.Equal(2, coordinator.External.Count);
        Assert.True(await editor.SaveAsync());
        var unchanged = await coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Same(original, unchanged);
        Assert.Equal(2, coordinator.OfferedExternal.Count);
        Assert.Equal(1002, Assert.Single(coordinator.External).Schedule.ChannelNumber);
        Assert.DoesNotContain(fixture.Publisher.Latest, s => s.ChannelNumber == 1001);
        await coordinator.RepublishAsync(CancellationToken.None);
        Assert.DoesNotContain(fixture.Publisher.Latest, s => s.ChannelNumber == 1001);

        var reopened = fixture.CreateEditor();
        Assert.True(reopened.IsExternalDisabled("IPTV-ACME-1001"));
        reopened.SetExternalDisabled("IPTV-ACME-1001", false);
        Assert.True(await reopened.SaveAsync());
        await coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Contains(fixture.Publisher.Latest, s => s.ChannelNumber == 1001);
        Assert.Equal(2, coordinator.External.Count);
    }

    private sealed class TestFeedSource : IExternalChannelSource
    {
        public string Name => "Test feeds";
        public ValueTask<IReadOnlyList<ChannelSchedule>> GetSchedulesAsync(ExternalChannelRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<ChannelSchedule>>(Enumerable.Range(1001, 2).Select(number => new ChannelSchedule
            {
                ChannelId = $"iptv-acme-{number}", ChannelNumber = number, ChannelName = $"Feed {number}",
                Start = request.Now, End = request.Until, Entries = []
            }).ToArray());
    }

    [Fact]
    public async Task All_disabled_at_startup_publishes_an_empty_lineup_without_planning()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        fixture.Save(config => config.Channels.ForEach(c => c.Disabled = true));
        await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None, onlyChanged: true);
        Assert.Empty(library.Queries);
        Assert.Equal(1, fixture.Publisher.Calls);
        Assert.Empty(fixture.Publisher.Latest);
    }

    [Theory]
    [InlineData("missing", 0)]
    [InlineData("west", 0)]
    [InlineData("east", -10081)]
    [InlineData("east", 10081)]
    public void Invalid_mirror_sources_and_delays_are_rejected(string source, int minutes)
    {
        var config = new SchedulerConfig
        {
            Channels = [
                new() { Id = "east", Number = 1, Name = "East", BaseRotation = new() { Query = "*" } },
                new() { Id = "west", Number = 2, Name = "West", MirrorOf = source, MirrorDelay = TimeSpan.FromMinutes(minutes) }
            ]
        };
        Assert.Contains(SchedulerConfigLoader.Validate(config).Errors, error => error.StartsWith("channels.west.mirror_"));
    }

    [Fact]
    public async Task Dashboard_refresh_ignores_repeat_clicks_until_publication_finishes()
    {
        var library = new ControlledLibrary(false, paused: true);
        using var fixture = new Fixture(library);
        var refresh = fixture.Coordinator.RefreshAsync();
        try
        {
            await library.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.Coordinator.IsBuilding);
            await fixture.Coordinator.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            library.Release.TrySetResult();
            await refresh;
        }
        Assert.Equal(1, fixture.Publisher.Calls);
        Assert.False(fixture.Coordinator.IsBuilding);
    }

    [Fact]
    public async Task New_channels_build_and_manual_rebuilds_still_force_all_channels()
    {
        var library = new ControlledLibrary(false);
        using var fixture = new Fixture(library);
        var initial = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        fixture.Save(config => config.Channels.Add(new ChannelConfig
        {
            Id = "third", Name = "Third", Number = 3, BaseRotation = new ContentSelector { Query = "*" }
        }));
        var added = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        Assert.Equal(3, added.Count);
        Assert.Same(initial[0], added[0]);
        Assert.Same(initial[1], added[1]);
        var forced = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        Assert.All(Enumerable.Range(0, 3), index => Assert.NotSame(added[index], forced[index]));
    }

    [Fact]
    public async Task Routine_runs_extend_unchanged_channels_and_selective_runs_recover_expired_plans()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 24, 6, 0, 0, TimeSpan.Zero));
        using var fixture = new Fixture(new ControlledLibrary(false), clock: clock);
        var initial = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        clock.Now += TimeSpan.FromMinutes(30);
        var extended = await fixture.Coordinator.RebuildAsync(false, false, CancellationToken.None);
        Assert.All(Enumerable.Range(0, 2), index =>
        {
            Assert.True(extended[index].End > initial[index].End);
            Assert.Equal(initial[index].Entries.Where(entry => entry.End > clock.Now),
                extended[index].Entries.Where(entry => entry.Start < initial[index].End));
        });
        clock.Now += TimeSpan.FromHours(2);
        var recovered = await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None, onlyChanged: true);
        Assert.All(recovered, schedule => Assert.True(schedule.End > clock.Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Progress_tracks_channels_schedule_percentage_and_publication(bool failSecond)
    {
        using var fixture = new Fixture(new ControlledLibrary(failSecond));
        List<ScheduleRebuildProgress> updates = [];
        // Channels are planned side by side, so updates arrive from more than one thread.
        fixture.Coordinator.StateChanged += () =>
        {
            lock (updates)
            {
                if (fixture.Coordinator.Progress is { } progress) updates.Add(progress);
            }
        };

        await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);

        Assert.Contains(updates, progress => progress.ChannelName?.StartsWith("First", StringComparison.Ordinal) == true && progress.CompletedChannels == 0);
        Assert.Contains(updates, progress => progress.ChannelName?.StartsWith("Second", StringComparison.Ordinal) == true);
        Assert.Contains(updates, progress => progress.Stage == "Scheduling programmes" && progress.ChannelPercent is > 0 and < 100);
        Assert.Contains(updates, progress => progress.Stage == "Publishing: Test publisher" && progress.CompletedChannels == 2);
        Assert.Equal(updates.Select(progress => progress.Percent).Order(), updates.Select(progress => progress.Percent));
        Assert.All(updates, progress => Assert.Equal(2, progress.TotalChannels));
        Assert.Equal(failSecond ? 1 : 0, fixture.Coordinator.Failures.Count);
        Assert.False(fixture.Coordinator.IsBuilding);
        Assert.Null(fixture.Coordinator.Progress);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_a_queued_build_preserves_active_progress_and_cleans_up(bool singleChannel)
    {
        var library = new ControlledLibrary(false, paused: true);
        using var fixture = new Fixture(library);
        // Pause the only active channel. A second parallel worker could legitimately change
        // the reported stage after the first worker enters the library.
        fixture.Save(config => config.Channels.RemoveAt(1));
        Task active = fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None);
        await library.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ScheduleRebuildProgress? progress = fixture.Coordinator.Progress;
        Assert.NotNull(progress);
        using var cancellation = new CancellationTokenSource();
        Task queued = singleChannel
            ? fixture.Coordinator.RebuildChannelAsync("first", cancellation.Token)
            : fixture.Coordinator.RebuildAsync(false, true, cancellation.Token);
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            Assert.True(fixture.Coordinator.IsBuilding);
            Assert.Equal(progress, fixture.Coordinator.Progress);
        }
        finally
        {
            library.Release.TrySetResult();
            await active;
        }
        Assert.False(fixture.Coordinator.IsBuilding);
        Assert.Null(fixture.Coordinator.Progress);
    }

    [Fact]
    public async Task Single_channel_rebuild_reports_one_channel_and_clears_progress()
    {
        using var fixture = new Fixture(new ControlledLibrary(false));
        List<ScheduleRebuildProgress> updates = [];
        fixture.Coordinator.StateChanged += () =>
        {
            if (fixture.Coordinator.Progress is { } progress) updates.Add(progress);
        };
        Assert.Null(await fixture.Coordinator.RebuildChannelAsync("second", CancellationToken.None));
        Assert.All(updates, progress => Assert.Equal(1, progress.TotalChannels));
        Assert.Contains(updates, progress => progress.ChannelName == "Second" && progress.ChannelPercent > 0);
        Assert.Contains(updates, progress => progress.CompletedChannels == 1);
        Assert.False(fixture.Coordinator.IsBuilding);
        Assert.Null(fixture.Coordinator.Progress);
    }

    [Fact]
    public async Task Rolling_horizon_finishes_grid_slots_instead_of_scheduling_tiny_episodes_at_the_tail()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 23, 6, 16, 17, TimeSpan.Zero));
        var config = new SchedulerConfig();
        config.Settings.Horizon = TimeSpan.FromHours(12);
        config.Settings.TimeZone = "UTC";
        config.Settings.Promos.Enabled = false;
        config.Channels = [new()
        {
            Id = "first", Name = "First", Number = 1, PadToNearest = TimeSpan.FromMinutes(30),
            StackToFill = true, MidRoll = new() { Mode = MidRollMode.Auto },
            BaseRotation = new() { Query = "kind == 'Episode'", Order = PlaybackOrder.Chronological }
        }];
        var library = new FakeMediaLibrary([
            TestMedia.Episode("First", 1, 1, TimeSpan.FromMinutes(22)),
            TestMedia.Episode("Tiny", 1, 1, TimeSpan.FromSeconds(46))]);
        ChannelSchedule truncated = await new ScheduleBuilder(library, new InMemoryPlaybackStateStore())
            .BuildChannelAsync(config, config.Channels[0], new DateTimeOffset(2026, 9, 23, 6, 0, 0, TimeSpan.Zero), clock.Now + config.Settings.Horizon);
        Assert.True(truncated.Entries.Count(entry => entry.Start >= new DateTimeOffset(2026, 9, 23, 18, 0, 0, TimeSpan.Zero)
            && entry.Kind == ScheduleEntryKind.Program && entry.Item?.SeriesName == "Tiny") > 2);
        using var fixture = new Fixture(library, config, clock);

        ChannelSchedule initial = Assert.Single(await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None));
        Assert.Equal(new DateTimeOffset(2026, 9, 23, 18, 30, 0, TimeSpan.Zero), initial.End);
        Assert.Equal(initial.End, initial.Entries[^1].End);
        Assert.All(initial.Entries.Where(entry => entry.Kind == ScheduleEntryKind.Program && entry.SegmentNumber <= 1),
            entry => Assert.Equal(0, entry.Start.TimeOfDay.Ticks % TimeSpan.FromMinutes(30).Ticks));

        clock.Now = clock.Now.AddMinutes(30);
        ChannelSchedule extended = Assert.Single(await fixture.Coordinator.RebuildAsync(false, false, CancellationToken.None));
        Assert.Equal(initial.Entries.Where(entry => entry.End > clock.Now),
            extended.Entries.Where(entry => entry.Start < initial.End));
        Assert.Equal(new DateTimeOffset(2026, 9, 23, 19, 0, 0, TimeSpan.Zero), extended.End);
        Assert.Equal(initial.End, extended.Entries.First(entry => entry.Start >= initial.End).Start);

        clock.Now = clock.Now.AddMinutes(1);
        ChannelSchedule replanned = Assert.Single(await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None));
        var boundary = new DateTimeOffset(2026, 9, 23, 7, 0, 0, TimeSpan.Zero);
        Assert.Equal(extended.Entries.Where(entry => entry.End > clock.Now && entry.Start < boundary),
            replanned.Entries.Where(entry => entry.Start < boundary));
        Assert.Equal(boundary, replanned.Entries.First(entry => entry.Start >= boundary).Start);
    }

    [Theory]
    [InlineData(0, true, 0, 0)]
    [InlineData(16, true, 0, 30)]
    [InlineData(16, true, 10, 40)]
    [InlineData(16, false, 0, 16)]
    public async Task Horizon_rounding_respects_exact_boundaries_custom_origin_and_ungridded_channels(
        int minute, bool grid, int originMinute, int expectedMinute)
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 23, 6, minute, 0, TimeSpan.Zero));
        var config = new SchedulerConfig();
        config.Settings.Horizon = TimeSpan.FromHours(1);
        config.Settings.TimeZone = "UTC";
        config.Channels = [new()
        {
            Id = "first", Name = "First", Number = 1,
            PadToNearest = grid ? TimeSpan.FromMinutes(30) : null,
            ScheduleStart = new DateTimeOffset(2026, 9, 23, 0, originMinute, 0, TimeSpan.Zero),
            BaseRotation = new() { Query = "kind == 'Episode'" }
        }];
        using var fixture = new Fixture(new FakeMediaLibrary([
            TestMedia.Episode("First", 1, 1, TimeSpan.FromMinutes(22))]), config, clock);
        ChannelSchedule schedule = Assert.Single(await fixture.Coordinator.RebuildAsync(false, true, CancellationToken.None));
        Assert.Equal(new DateTimeOffset(2026, 9, 23, 7, expectedMinute, 0, TimeSpan.Zero), schedule.End);
        Assert.Equal(schedule.End, schedule.Entries[^1].End);
    }

    [Fact]
    public async Task Build_log_shows_the_reported_runtime_and_settings_without_dumping_each_airing_or_paths()
    {
        var library = new FakeMediaLibrary([
            TestMedia.Episode("First", 1, 1, TimeSpan.FromMinutes(23)),
            TestMedia.Episode("First", 1, 2, TimeSpan.FromSeconds(22), title: "Clip https://provider.test/?api_key=private"),
            TestMedia.Episode("Second", 1, 3, TimeSpan.FromSeconds(23), title: @"C:\Private folder\video.mp4")]);
        using var fixture = new Fixture(library);
        fixture.Save(config =>
        {
            var channel = config.Channels[0];
            channel.PadToNearest = TimeSpan.FromMinutes(30);
            channel.StackToFill = true;
            channel.BaseRotation!.Order = PlaybackOrder.SeasonEpisode;
        });
        await fixture.Coordinator.RefreshAsync();
        string log = fixture.Coordinator.BuildLogSnapshot();
        Assert.Contains("Full build", log);
        Assert.Contains("#1 First", log);
        Assert.Contains("stack=True", log);
        Assert.Contains("Skipped unusually short", log);
        Assert.Contains("S01E03", log);
        Assert.Contains("shortest 0:00:23", log);
        Assert.Contains("Build complete", log);
        Assert.DoesNotContain("private", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("provider.test", log);
        Assert.True(log.Split('\n').Length < 15);
    }

    [Fact]
    public async Task Build_log_rolls_over_at_64_KiB_and_keeps_the_latest_build()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 9, 24, 6, 0, 0, TimeSpan.Zero));
        using var fixture = new Fixture(new ControlledLibrary(false), clock: clock);
        fixture.Save(config =>
        {
            config.Settings.Horizon = TimeSpan.FromMinutes(30);
            foreach (var channel in config.Channels) channel.Name = new string('電', 58);
        });
        for (int i = 0; i < 110; i++)
        {
            clock.Now = clock.Now.AddSeconds(1);
            await fixture.Coordinator.RebuildAsync(false, false, CancellationToken.None);
        }
        var log = fixture.Coordinator.BuildLogSnapshot();
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(log), 64000, 65536);
        Assert.DoesNotContain("06:00:01", log);
        Assert.Contains("06:01:50  Build complete", log);
    }

    [Fact]
    public async Task A_failing_schedule_finisher_is_skipped_and_reported_so_channels_still_publish()
    {
        var broken = new BrokenFinisher { Failure = new MissingMethodException("Void Old.Method()") };
        using var fixture = new Fixture(new FakeMediaLibrary([
            TestMedia.Episode("First", 1, 1, TimeSpan.FromMinutes(22)),
            TestMedia.Episode("Second", 1, 1, TimeSpan.FromMinutes(22))]), finishers: [broken]);

        IReadOnlyList<ChannelSchedule> schedules = await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);

        // Every channel still has its schedule, and it was published.
        Assert.Equal(2, schedules.Count);
        Assert.True(fixture.Publisher.Calls > 0);
        PluginFault fault = Assert.Single(fixture.Coordinator.PluginFaults);
        Assert.Equal(nameof(BrokenFinisher), fault.Plugin);
        Assert.Contains("MissingMethodException", fixture.Coordinator.BuildLogSnapshot());
        Assert.DoesNotContain("Void Old.Method()", fixture.Coordinator.BuildLogSnapshot());
        Assert.Null(fault.ChannelId);
        Assert.True(fault.Outdated);
        Assert.Single(fixture.Coordinator.PluginFaultsFor("first"));

        // Once it works again, the fault goes.
        broken.Failure = null;
        await fixture.Coordinator.RebuildAsync(true, true, CancellationToken.None);
        Assert.Empty(fixture.Coordinator.PluginFaults);
    }

    private sealed class BrokenFinisher : IScheduleFinisher
    {
        public Exception? Failure { get; set; }

        public IReadOnlyList<ChannelSchedule> Prepare(SchedulerConfig config, IReadOnlyList<ChannelSchedule> schedules, DateTimeOffset now) =>
            Failure is { } failure ? throw failure : schedules;
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"schedule-progress-{Guid.NewGuid():N}");
        private readonly SchedulerConfigProvider _provider;
        public ScheduleCoordinator Coordinator { get; }
        public TestPublisher Publisher { get; } = new();

        public ScheduleRebuildService CreateRebuildService() => new(Coordinator, _provider,
            Options.Create(new SchedulerServiceOptions { AutoRebuild = true }), NullLogger<ScheduleRebuildService>.Instance);

        public void Save(Action<SchedulerConfig> edit)
        {
            SchedulerConfig config = SchedulerConfigLoader.Parse(_provider.ReadRaw());
            edit(config);
            Assert.True(_provider.Save(SchedulerConfigLoader.Serialize(config)).IsValid);
        }

        public ConfigEditor CreateEditor() => new(_provider);

        public Fixture(IMediaLibrary library, SchedulerConfig? configuration = null, TimeProvider? clock = null,
            IEnumerable<IScheduleFinisher>? finishers = null, IEnumerable<IExternalChannelSource>? externalSources = null)
        {
            _provider = new SchedulerConfigProvider(Options.Create(new SchedulerServiceOptions
            {
                ConfigPath = Path.Combine(_directory, "schedule.yaml"), WatchConfig = false, AutoRebuild = false
            }), NullLogger<SchedulerConfigProvider>.Instance);
            var config = new SchedulerConfig();
            config.Settings.Horizon = TimeSpan.FromHours(1);
            config.Settings.TimeZone = "UTC";
            config.Channels = [Channel("first", "First", 1), Channel("second", "Second", 2)];
            config = configuration ?? config;
            Assert.True(_provider.Save(SchedulerConfigLoader.Serialize(config)).IsValid);
            foreach (ChannelConfig channel in config.Channels)
            {
                _provider.Current.Channels.Single(saved => saved.Id == channel.Id).ScheduleStart = channel.ScheduleStart;
            }
            Coordinator = new ScheduleCoordinator(_provider, new ScheduleBuilder(library, new InMemoryPlaybackStateStore()),
                library, [Publisher], NullLogger<ScheduleCoordinator>.Instance,
                NullLoggerFactory.Instance, clock ?? TimeProvider.System, finishers, externalSources: externalSources);
        }

        private static ChannelConfig Channel(string id, string name, int number) => new()
        {
            Id = id, Name = name, Number = number,
            BaseRotation = new() { Include = [new ContentInclude { Show = name }] }
        };

        public void Dispose()
        {
            _provider.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }

    private sealed class ControlledLibrary(bool failSecond, bool paused = false) : IMediaLibrary
    {
        // Added to from channels planned side by side.
        public System.Collections.Concurrent.ConcurrentQueue<string> Queries { get; } = new();
        public bool FailSecond { get; set; } = failSecond;
        private bool _paused = paused;
        public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Pause()
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _paused = true;
        }

        public async ValueTask<IReadOnlyList<MediaItem>> SearchAsync(QueryExpression expression, CancellationToken cancellationToken = default)
        {
            Queries.Enqueue(expression.ToQueryString());
            Entered.TrySetResult();
            if (_paused) await Release.Task.WaitAsync(cancellationToken);
            if (FailSecond && expression.ToQueryString().Contains("Second")) throw new IOException("Test library failure");
            return QueryEvaluator.Filter([
                TestMedia.Episode("First", 1, 1, TimeSpan.FromMinutes(1)),
                TestMedia.Episode("Second", 1, 1, TimeSpan.FromMinutes(1))], expression);
        }

        public ValueTask RefreshAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class TestPublisher : IPlayoutPublisher
    {
        public string Name => "Test publisher";
        public int Calls { get; private set; }
        public IReadOnlyList<ChannelSchedule> Latest { get; private set; } = [];
        public TaskCompletionSource<IReadOnlyList<ChannelSchedule>> Published { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task PublishAsync(IReadOnlyList<ChannelSchedule> schedules, CancellationToken cancellationToken = default)
        {
            Calls++;
            Latest = schedules;
            Published.TrySetResult(schedules);
            return Task.CompletedTask;
        }
    }
}
