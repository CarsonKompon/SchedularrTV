using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Query;
using SchedularrTV.Providers.FileSystem;
using Xunit;

namespace SchedularrTV.Core.Tests;

/// <summary>Local TV and movie libraries: Sonarr/Radarr/Kodi naming, .nfo files and the pictures beside the videos.</summary>
public sealed class LocalLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "local-library-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    // --- Names -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Clone High - S01E02 - Election Blu-Galoo.mkv", false, 1, 2, null, "Election Blu-Galoo")]
    [InlineData("clone.high.s01e02.720p.web-dl.mkv", false, 1, 2, null, null)]
    [InlineData("Show - S02E03E04 - Two Parter.mkv", false, 2, 3, 4, "Two Parter")]
    [InlineData("Show - S02E03-E04 - Two Parter.mkv", false, 2, 3, 4, "Two Parter")]
    [InlineData("Show - S02E03-04.mkv", false, 2, 3, 4, null)]
    [InlineData("Show - S01E01 - Pilot WEBDL-1080p.mkv", false, 1, 1, null, "Pilot")]
    [InlineData("Show 3x07 Title.avi", false, 3, 7, null, "Title")]
    [InlineData("05 - The Fifth.mkv", true, null, 5, null, "The Fifth")]
    [InlineData("Episode 12.mkv", true, null, 12, null, null)]
    [InlineData("Show 1920x1080 Something.mkv", false, null, null, null, null)]
    public void Episode_names_are_read_the_way_Sonarr_writes_them(string file, bool inSeason, int? season, int? episode, int? last, string? title)
    {
        EpisodeName name = LocalNaming.Episode(file, inSeason);

        Assert.Equal((season, episode, last, title), (name.Season, name.Episode, name.LastEpisode, name.Title));
    }

    [Fact]
    public void A_daily_show_is_dated()
    {
        EpisodeName name = LocalNaming.Episode("The Daily Show - 2024-03-15 - Guest.mkv", inSeasonFolder: false);

        Assert.Equal(new DateOnly(2024, 3, 15), name.Aired);
        Assert.Equal("Guest", name.Title);
    }

    [Theory]
    [InlineData("Season 1", 1)]
    [InlineData("Season 01", 1)]
    [InlineData("S02", 2)]
    [InlineData("Specials", 0)]
    [InlineData("Series 3", 3)]
    [InlineData("Extras", null)]
    [InlineData("Seasoning", null)]
    public void Season_folders_are_recognised(string folder, int? season) => Assert.Equal(season, LocalNaming.SeasonFolder(folder));

    [Theory]
    [InlineData("Season 1", 1)]
    [InlineData("01", 1)]
    [InlineData("Season 2 (2005)", 2)]
    [InlineData("Staffel 3", 3)]
    [InlineData("Disc 1", 1)]
    [InlineData("Show Specials", 0)]
    [InlineData("Extras", null)]
    [InlineData("Seasoning", null)]
    public void Inside_a_show_folders_are_read_as_seasons_the_way_ErsatzTV_reads_them(string folder, int? season) =>
        Assert.Equal(season, LocalNaming.SeasonFolderInShow(folder));

    [Theory]
    [InlineData("Show.1.02.Title.mkv", 1, 2, "Title")]
    [InlineData("Show 1_03.mkv", 1, 3, null)]
    public void Dotted_and_underscored_numbers_are_episodes_too(string file, int season, int episode, string? title)
    {
        EpisodeName name = LocalNaming.Episode(file, inSeasonFolder: false);

        Assert.Equal(((int?)season, (int?)episode, title), (name.Season, name.Episode, name.Title));
    }

    [Fact]
    public void A_dotted_date_is_still_a_date()
    {
        EpisodeName name = LocalNaming.Episode("Show.2024.03.15.Guest.mkv", inSeasonFolder: false);

        Assert.Equal((new DateOnly(2024, 3, 15), (int?)null), (name.Aired!.Value, name.Season));
    }

    [Fact]
    public async Task A_library_laid_out_for_ErsatzTV_reads_the_same()
    {
        string tv = Path.Combine(_folder, "TV");
        string office = Path.Combine(tv, "The Office");

        // Bare-number season folders, and a disc folder inside a season, which stays in that season.
        Video(Path.Combine(office, "1", "The Office - S01E01 - Pilot.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");
        Video(Path.Combine(office, "2", "Disc 2", "The Office - S02E05.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");

        // The season folder decides, as ErsatzTV has it.
        Video(Path.Combine(office, "2", "The Office - S03E09 - Misfiled.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");

        // Left out: a folder marked .etvignore, a hidden folder, and macOS "._" files.
        Video(Path.Combine(office, "3", "The Office - S03E01.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");
        Write(Path.Combine(office, "3", ".etvignore"));
        Video(Path.Combine(office, ".hidden", "The Office - S04E01.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");
        Video(Path.Combine(office, "1", "._The Office - S01E01 - Pilot.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");

        // A grouping folder holding a show whose name ends in a number is still a grouping folder.
        Video(Path.Combine(tv, "Sci-Fi", "Babylon 5", "Season 1", "Babylon 5 - S01E01.mkv"), "<episodedetails><runtime>44</runtime></episodedetails>");

        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = tv, Kind = MediaKind.Episode });
        IReadOnlyList<MediaItem> items = await library.SearchAsync(QueryExpression.All);

        Assert.Equal(4, items.Count);
        MediaItem[] office1 = [.. items.Where(item => item.SeriesName == "The Office")];
        Assert.Equal(new[] { (1, 1), (2, 5), (2, 9) }, office1.Select(item => (item.SeasonNumber!.Value, item.EpisodeNumber!.Value)).Order());

        MediaItem babylon = items.Single(item => item.SeriesName == "Babylon 5");
        Assert.Equal(1, babylon.SeasonNumber);
        Assert.Contains("Sci-Fi", babylon.Tags);
    }

    [Fact]
    public async Task A_local_shows_extras_are_listed_for_its_intros_and_outros()
    {
        string tv = Path.Combine(_folder, "TV");
        string show = Path.Combine(tv, "Daria");
        Video(Path.Combine(show, "Season 1", "Daria - S01E01.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");
        Write(Path.Combine(show, "Extras", "Opening Theme.mkv"));
        Write(Path.Combine(show, "Season 1", "Trailers", "Season Trailer.mkv"));
        Write(Path.Combine(show, "Season 1", "Daria - S01E01-featurette.mkv"));
        Write(Path.Combine(show, "Extras", "._Opening Theme.mkv"));

        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = tv, Kind = MediaKind.Episode });
        MediaItem episode = Assert.Single(await library.SearchAsync(QueryExpression.All));

        Assert.True(library.Owns(episode.SeriesId!));
        IReadOnlyList<MediaExtra> extras = await library.GetExtrasAsync(episode.SeriesId!);
        Assert.Equal(["Daria - S01E01-featurette", "Opening Theme", "Season Trailer"], extras.Select(extra => extra.Name).Order());
        Assert.Empty(await library.ExtrasAsync("local-show:unknown"));
    }

    [Fact]
    public void Clip_folders_skip_hidden_and_ignored_folders_and_untagged_ones_take_their_name()
    {
        string root = Path.Combine(_folder, "Commercials");
        Write(Path.Combine(root, "Nick", "Ignored", ".etvignore"));
        Directory.CreateDirectory(Path.Combine(root, ".cache"));
        Dictionary<string, bool> known = [];

        Assert.True(FileSystemMediaLibrary.InIgnoredFolder(root, Path.Combine(root, "Nick", "Ignored", "Deeper"), known));
        Assert.True(FileSystemMediaLibrary.InIgnoredFolder(root, Path.Combine(root, ".cache"), known));
        Assert.False(FileSystemMediaLibrary.InIgnoredFolder(root, Path.Combine(root, "Nick"), known));
        Assert.True(LocalNaming.IsResourceFork("._ad.mp4"));

        List<string> tags = FileSystemMediaLibrary.BuildTags(root, Path.Combine(root, "Nick", "Ads", "ad.mp4"), new MediaFolderOptions { Path = root });
        Assert.Equal(["Commercials", "Nick", "Ads"], tags);
    }

    [Fact]
    public void Folder_names_give_the_title_the_year_and_any_ids()
    {
        FolderName name = LocalNaming.Folder("Clone High (2002) [tvdbid-71035] {tmdb-1234}");

        Assert.Equal(("Clone High", (int?)2002), (name.Title, name.Year));
        Assert.Equal("71035", name.Ids["tvdb_id"]);
        Assert.Equal("1234", name.Ids["tmdb_id"]);
        Assert.Null(LocalNaming.Folder("Doctor Who").Year);
    }

    [Theory]
    [InlineData("The Matrix (1999)", "The Matrix", 1999, null)]
    [InlineData("The Matrix (1999) - 1080p Bluray", "The Matrix", 1999, null)]
    [InlineData("The.Matrix.1999.1080p.BluRay.x264", "The Matrix", 1999, null)]
    [InlineData("Kill Bill (2003) - cd2", "Kill Bill", 2003, 2)]
    [InlineData("2001 A Space Odyssey (1968)", "2001 A Space Odyssey", 1968, null)]
    [InlineData("Some Home Movie", "Some Home Movie", null, null)]
    public void Movie_names_are_read_the_way_Radarr_writes_them(string name, string title, int? year, int? part)
    {
        MovieName movie = LocalNaming.Movie(name);

        Assert.Equal((title, year, part), (movie.Title, movie.Year, movie.Part));
    }

    [Theory]
    [InlineData("Movie-trailer.mkv", true)]
    [InlineData("sample.mkv", true)]
    [InlineData("Movie (2010)-featurette.mkv", true)]
    [InlineData("Movie (2010).mkv", false)]
    public void Extras_are_left_out(string file, bool extra) => Assert.Equal(extra, LocalNaming.IsExtraFile(file));

    [Theory]
    [InlineData("Rated PG-13", "PG-13")]
    [InlineData("US:TV-PG", "TV-PG")]
    [InlineData("US:PG-13 / GB:12A", "PG-13")]
    [InlineData("TV-14", "TV-14")]
    public void Ratings_are_tidied(string raw, string rating) => Assert.Equal(rating, LocalNaming.Rating(raw));

    // --- .nfo --------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_tvshow_nfo_is_read()
    {
        NfoInfo show = Assert.Single(NfoReader.Parse("""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <tvshow>
              <title>Clone High</title>
              <year>2002</year>
              <plot>Clones of history's figures go to high school.</plot>
              <mpaa>US:TV-14</mpaa>
              <genre>Animation</genre>
              <genre>Comedy / Teen</genre>
              <studio>MTV</studio>
              <tag>Cartoons</tag>
              <uniqueid type="tvdb" default="true">71035</uniqueid>
              <imdb_id>tt0305011</imdb_id>
            </tvshow>
            """));

        Assert.Equal(("tvshow", "Clone High", (int?)2002, "TV-14"), (show.Kind, show.Title, show.Year, show.Rating));
        Assert.Equal(["Animation", "Comedy", "Teen"], show.Genres);
        Assert.Equal(["MTV"], show.Studios);
        Assert.Equal(["Cartoons"], show.Tags);
        Assert.Equal("71035", show.Ids["tvdb_id"]);
        Assert.Equal("tt0305011", show.Ids["imdb_id"]);
    }

    [Fact]
    public void A_multi_episode_nfo_with_a_link_after_it_gives_every_episode()
    {
        IReadOnlyList<NfoInfo> episodes = NfoReader.Parse("""
            <episodedetails><title>Part One</title><season>1</season><episode>2</episode><aired>2002-11-02</aired>
              <fileinfo><streamdetails><video><durationinseconds>2640</durationinseconds></video></streamdetails></fileinfo></episodedetails>
            <episodedetails><title>Part Two</title><season>1</season><episode>3</episode></episodedetails>
            https://thetvdb.com/?tab=episode&id=1
            """);

        Assert.Equal(2, episodes.Count);
        Assert.Equal((1, 2, new DateOnly(2002, 11, 2)), (episodes[0].Season!.Value, episodes[0].Episode!.Value, episodes[0].Premiered!.Value));
        Assert.Equal(TimeSpan.FromSeconds(2640), episodes[0].Duration);
        Assert.Equal("Part Two", episodes[1].Title);
    }

    [Fact]
    public void A_movie_nfo_gives_its_set_and_runtime_and_nothing_breaks_on_junk()
    {
        NfoInfo movie = Assert.Single(NfoReader.Parse("""
            <movie><title>The Matrix</title><premiered>1999-03-31</premiered><mpaa>Rated R</mpaa>
              <set><name>The Matrix Collection</name></set><runtime>136</runtime><uniqueid type="tmdb">603</uniqueid></movie>
            """));

        Assert.Equal(("The Matrix", (int?)1999, "R"), (movie.Title, movie.Year, movie.Rating));
        Assert.Equal(["The Matrix Collection"], movie.Sets);
        Assert.Equal(TimeSpan.FromMinutes(136), movie.Duration);
        Assert.Equal("603", movie.Ids["tmdb_id"]);

        Assert.Empty(NfoReader.Parse("https://www.themoviedb.org/movie/603"));
        Assert.Empty(NfoReader.Parse("<movie><title>Broken & bad</title>"));
    }

    // --- Libraries ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_tv_folder_becomes_shows_with_seasons_episodes_metadata_and_pictures()
    {
        string tv = Path.Combine(_folder, "TV");
        string show = Path.Combine(tv, "Clone High (2002) [tvdbid-71035]");
        Write(Path.Combine(show, "tvshow.nfo"),
            "<tvshow><title>Clone High</title><mpaa>TV-14</mpaa><genre>Animation</genre><studio>MTV</studio><tag>Teen</tag></tvshow>");
        Write(Path.Combine(show, "poster.jpg"));
        Write(Path.Combine(show, "fanart.jpg"));
        Video(Path.Combine(show, "Season 01", "Clone High - S01E01 - Escape to Beer Mountain.mkv"),
            "<episodedetails><title>Escape to Beer Mountain: A Rope of Sand</title><season>1</season><episode>1</episode>"
            + "<aired>2002-11-02</aired><plot>Abe runs for class president.</plot><runtime>22</runtime></episodedetails>");
        Video(Path.Combine(show, "Season 01", "Clone High - S01E02E03 - Two Parter.mkv"),
            "<episodedetails><title>Part One</title><episode>2</episode><runtime>44</runtime></episodedetails>"
            + "<episodedetails><title>Part Two</title><episode>3</episode></episodedetails>");
        Write(Path.Combine(show, "Season 01", "Clone High - S01E02E03 - Two Parter-thumb.jpg"));
        Video(Path.Combine(show, "Specials", "Clone High - Making Of.mkv"), "<episodedetails><title>Making Of</title><runtime>10</runtime></episodedetails>");
        Video(Path.Combine(show, "Extras", "Clone High - Trailer.mkv"), "<episodedetails><runtime>2</runtime></episodedetails>");
        Video(Path.Combine(tv, "Cartoons", "Daria", "Season 1", "Daria - 1x01 - Esteemsters.mkv"), "<episodedetails><runtime>22</runtime></episodedetails>");

        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = tv, Kind = MediaKind.Episode });
        IReadOnlyList<MediaItem> items = await library.SearchAsync(QueryExpression.All);

        Assert.Equal(4, items.Count);
        Assert.All(items, item => Assert.Equal(MediaKind.Episode, item.Kind));

        MediaItem pilot = items.Single(item => item.EpisodeNumber == 1 && item.SeriesName == "Clone High");
        Assert.Equal("Escape to Beer Mountain: A Rope of Sand", pilot.Title);
        Assert.Equal((1, TimeSpan.FromMinutes(22), "TV-14", 2002), (pilot.SeasonNumber!.Value, pilot.Duration, pilot.Rating, pilot.PremiereDate!.Value.Year));
        Assert.Equal(["Animation"], pilot.Genres);
        Assert.Equal(["MTV"], pilot.Networks);
        Assert.Contains("Teen", pilot.Tags);
        Assert.Equal("71035", pilot.Attributes["series_tvdb_id"]);
        Assert.StartsWith(LocalLibraryIds.ItemPrefix, pilot.Id, StringComparison.Ordinal);
        Assert.StartsWith(LocalLibraryIds.SeriesPrefix, pilot.SeriesId, StringComparison.Ordinal);

        MediaItem twoParter = items.Single(item => item.EpisodeNumber == 2);
        Assert.Equal("Part One / Part Two", twoParter.Title);
        Assert.Equal("3", twoParter.Attributes["episode_end"]);

        Assert.Equal(0, items.Single(item => item.Title == "Making Of").SeasonNumber);

        MediaItem daria = items.Single(item => item.SeriesName == "Daria");
        Assert.Equal((1, 1, "Esteemsters"), (daria.SeasonNumber!.Value, daria.EpisodeNumber!.Value, daria.Title));
        Assert.Contains("Cartoons", daria.Tags);

        // The show's poster and fanart, and the two-parter's own still.
        LocalImages? showImages = await library.ImagesAsync(pilot.SeriesId!);
        Assert.EndsWith("poster.jpg", showImages!.Primary, StringComparison.Ordinal);
        Assert.EndsWith("fanart.jpg", showImages.Backdrop, StringComparison.Ordinal);
        LocalImages? still = await library.ImagesAsync(twoParter.Id);
        Assert.EndsWith("Two Parter-thumb.jpg", still!.Primary, StringComparison.Ordinal);
        Assert.Equal(showImages.Backdrop, still.Backdrop);
        Assert.Null((await library.ImagesAsync(pilot.Id))?.Primary);

        // Queries reach them like Jellyfin's.
        Assert.Equal(3, QueryEvaluator.Filter(items, QueryParser.Parse("show:\"Clone High\" AND genre:Animation")).Count);
    }

    [Fact]
    public async Task A_movie_folder_becomes_movies_with_versions_sets_and_pictures()
    {
        string movies = Path.Combine(_folder, "Movies");
        string matrix = Path.Combine(movies, "The Matrix (1999)");
        Write(Path.Combine(matrix, "movie.nfo"),
            "<movie><title>The Matrix</title><mpaa>Rated R</mpaa><genre>Action</genre><set>The Matrix Collection</set><runtime>136</runtime></movie>");
        Write(Path.Combine(matrix, "poster.jpg"));
        Write(Path.Combine(matrix, "fanart.jpg"));
        Write(Path.Combine(matrix, "The Matrix (1999) - 1080p.mkv"));
        Write(Path.Combine(matrix, "The Matrix (1999) - 4K.mkv"));
        Write(Path.Combine(matrix, "The Matrix (1999)-trailer.mkv"));
        Video(Path.Combine(movies, "Loose.Movie.2010.720p.BluRay.mkv"), "<movie><runtime>90</runtime></movie>");

        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = movies, Kind = MediaKind.Movie });
        IReadOnlyList<MediaItem> items = await library.SearchAsync(QueryExpression.All);

        Assert.Equal(3, items.Count);
        MediaItem[] versions = [.. items.Where(item => item.Title == "The Matrix")];
        Assert.Equal(2, versions.Length);
        Assert.Single(versions.Select(item => item.VersionGroupId).Distinct());
        Assert.NotNull(versions[0].VersionGroupId);
        Assert.All(versions, item =>
        {
            Assert.Equal(MediaKind.Movie, item.Kind);
            Assert.Equal(("R", 1999, TimeSpan.FromMinutes(136)), (item.Rating, item.PremiereDate!.Value.Year, item.Duration));
            Assert.Equal(["The Matrix Collection"], item.Collections);
            Assert.Equal(["Action"], item.Genres);
        });

        MediaItem loose = items.Single(item => item.Title == "Loose Movie");
        Assert.Equal(2010, loose.PremiereDate!.Value.Year);
        Assert.Null(loose.VersionGroupId);

        LocalImages? poster = await library.ImagesAsync(versions[0].Id);
        Assert.EndsWith("poster.jpg", poster!.Primary, StringComparison.Ordinal);
        Assert.Null(await library.ImagesAsync(loose.Id));
    }

    [Fact]
    public async Task Break_sources_register_on_save_without_importing_siblings_or_duplicating_clips()
    {
        string ads = Path.Combine(_folder, "Ads");
        string spot = Path.Combine(ads, "spot.mp4");
        string nested = Path.Combine(ads, "Sub", "nested.mp4");
        string ident = Path.Combine(_folder, "Station", "id.mp4");
        var cache = new Dictionary<string, ProbeEntry>();
        foreach (string path in new[] { spot, nested, ident, Path.Combine(_folder, "Station", "unselected.mp4") })
        {
            Write(path);
            FileInfo file = new(path);
            cache[path] = new(file.Length, file.LastWriteTimeUtc.Ticks, TimeSpan.FromSeconds(15).Ticks);
        }
        var options = new FileSystemLibraryOptions { CachePath = Path.Combine(_folder, "probe.json") };
        File.WriteAllText(options.CachePath, System.Text.Json.JsonSerializer.Serialize(cache));
        var draft = new AdBreakConfig
        {
            Folders = [new() { Path = ads, Scope = AdSourceScope.Direct }, new() { Path = ident, Scope = AdSourceScope.File }]
        };
        var saved = new AdBreakConfig();
        var library = new FileSystemMediaLibrary(Options.Create(options), NullLogger<FileSystemMediaLibrary>.Instance,
            breakSources: () => saved.LocalSources());
        Assert.Equal(2, (await library.PreviewBreakAsync(draft.LocalSources(), default)).Count);
        Assert.Empty(await library.SearchAsync(QueryExpression.All));
        saved = draft;
        var clips = await library.SearchAsync(QueryExpression.All);
        Assert.Equal(2, clips.Count);
        Assert.Contains(clips, c => c.Path == spot);
        Assert.Contains(clips, c => c.Path == ident);
        saved.Folders[0].Scope = AdSourceScope.Tree;
        saved.Folders.Add(new() { Path = nested, Scope = AdSourceScope.File });
        Assert.Equal(3, (await library.SearchAsync(QueryExpression.All)).Count);
        saved.Folders.Clear();
        Assert.Empty(await library.SearchAsync(QueryExpression.All));
    }

    [Fact]
    public async Task Commercials_folders_are_unchanged_and_have_no_pictures()
    {
        string ads = Path.Combine(_folder, "Ads");
        Write(Path.Combine(ads, "Nick", "ad.mkv"));

        // No ffprobe and no .nfo: a commercial can't be measured, so it's left out, as before.
        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = ads, Tags = ["Commercials"] });
        Assert.Empty(await library.SearchAsync(QueryExpression.All));
        Assert.False(LocalLibraryIds.IsLocalId("fs:0123456789abcdef"));
    }

    [Theory]
    [InlineData(MediaKind.Episode)]
    [InlineData(MediaKind.Movie)]
    public async Task Progress_advances_inside_a_single_root_even_when_probes_fail(MediaKind kind)
    {
        string root = Path.Combine(_folder, "Library");
        for (int i = 1; i <= 3; i++)
        {
            Video(Path.Combine(root, "Show", "Season 1", $"Show - S01E0{i}.mkv"),
                kind == MediaKind.Episode
                    ? "<episodedetails><runtime>22</runtime></episodedetails>"
                    : "<movie><runtime>90</runtime></movie>");
        }

        FileSystemMediaLibrary library = Library(new MediaFolderOptions { Path = root, Kind = kind });
        List<MediaSourceProgress> seen = [];
        library.LoadingChanged += () =>
        {
            if (library.Loading is { } progress)
            {
                seen.Add(progress);
            }
        };

        await library.SearchAsync(QueryExpression.All);

        Assert.Contains(seen, p => p.Stage.Contains("Finding video files", StringComparison.Ordinal) && p.Items == 3 && p.Total is null);
        MediaSourceProgress[] probing = [.. seen.Where(p => p.Stage.Contains("Reading video durations", StringComparison.Ordinal))];
        Assert.Equal(new[] { 0, 1, 2, 3 }, probing.Select(p => p.Items));
        Assert.All(probing, p => Assert.Equal(3, p.Total));
        Assert.Contains(seen, p => p.Stage.Contains("Reading metadata and artwork", StringComparison.Ordinal) && p.Items == 3);
        Assert.All(seen, p => Assert.Contains("folder 1 of 1", p.Stage));
        Assert.Single(seen.Select(p => p.StartedAt).Distinct());
        Assert.Null(library.Loading);
    }

    private FileSystemMediaLibrary Library(MediaFolderOptions folder) => new(
        Options.Create(new FileSystemLibraryOptions
        {
            Folders = [folder],
            // No ffprobe here: lengths come from the .nfo files.
            FfprobePath = Path.Combine(_folder, "no-ffprobe-here"),
            CachePath = Path.Combine(_folder, "state", "probe-cache.json")
        }),
        NullLogger<FileSystemMediaLibrary>.Instance);

    /// <summary>A video (empty: it's never played) with its .nfo beside it.</summary>
    private static void Video(string path, string nfo)
    {
        Write(path);
        Write(Path.ChangeExtension(path, ".nfo"), nfo);
    }

    private static void Write(string path, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
