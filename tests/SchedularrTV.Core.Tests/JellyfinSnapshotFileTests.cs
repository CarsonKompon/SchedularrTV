using System.Collections.Frozen;
using SchedularrTV.Core.Media;
using SchedularrTV.Providers.Jellyfin;
using Xunit;

namespace SchedularrTV.Core.Tests;

/// <summary>The Jellyfin library kept on disk, so a restart has it straight away while it's read again.</summary>
public sealed class JellyfinSnapshotFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellyfin-snapshot-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => TestFolders.Delete(_folder);

    private static readonly DateTimeOffset Noon = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static MediaItem Episode() => new()
    {
        Id = "e1", Title = "Pilot", Kind = MediaKind.Episode, Duration = TimeSpan.FromMinutes(22), SeriesName = "Rugrats",
        SeasonNumber = 1, EpisodeNumber = 1, Rating = "TV-Y", Tags = ["Kids"], Collections = ["Nick"], Genres = ["Animation"],
        Chapters = [TimeSpan.FromMinutes(7), TimeSpan.FromMinutes(14)], Path = @"D:\Shows\Rugrats\S01E01.mkv",
        Attributes = new Dictionary<string, string> { ["show_id"] = "Rugrats", [MediaItem.CreditsStartAttribute] = "1200" }
            .ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
    };

    [Fact]
    public async Task A_kept_library_reads_back_as_it_was_with_attributes_ignoring_case()
    {
        var file = new JellyfinSnapshotFile(Path.Combine(_folder, "library-snapshot.json.gz"));
        await file.SaveAsync("server|user", Noon, [Episode()]);

        var kept = file.Load("server|user", Noon.AddHours(2));

        Assert.NotNull(kept);
        Assert.Equal(Noon, kept.Value.TakenAt);
        MediaItem item = Assert.Single(kept.Value.Items);
        Assert.Equal(("e1", "Pilot", MediaKind.Episode, "Rugrats", "TV-Y"), (item.Id, item.Title, item.Kind, item.SeriesName, item.Rating));
        Assert.Equal(new[] { TimeSpan.FromMinutes(7), TimeSpan.FromMinutes(14) }, item.Chapters);
        Assert.Equal("Rugrats", item.Attributes["SHOW_ID"]);
        Assert.Equal(TimeSpan.FromSeconds(1200), item.CreditsStart);
    }

    [Fact]
    public async Task One_from_another_server_or_too_old_or_missing_isn_t_used()
    {
        var file = new JellyfinSnapshotFile(Path.Combine(_folder, "library-snapshot.json.gz"));
        Assert.Null(file.Load("server|user", Noon));

        await file.SaveAsync("server|user", Noon, [Episode()]);
        Assert.Null(file.Load("other-server|user", Noon));
        Assert.Null(file.Load("server|user", Noon + JellyfinSnapshotFile.LongestKept + TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task A_seeded_snapshot_is_served_at_once_and_read_again_in_the_background_once_old()
    {
        int reads = 0;
        var refreshed = new TaskCompletionSource();
        var snapshot = new RefreshingSnapshot<string>((_, _) => { reads++; return Task.FromResult("fresh"); }, "test");
        snapshot.RefreshedInBackground += () => refreshed.TrySetResult();

        Assert.True(snapshot.Seed("kept", "key", DateTimeOffset.UtcNow - TimeSpan.FromHours(2)));
        Assert.False(snapshot.Seed("again", "key", DateTimeOffset.UtcNow));

        Assert.Equal("kept", await snapshot.GetAsync("key", TimeSpan.FromMinutes(30)));
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("fresh", await snapshot.GetAsync("key", TimeSpan.FromMinutes(30)));
        Assert.Equal(1, reads);
    }
}
