using Microsoft.Data.Sqlite;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Overlays;
using SchedularrTV.Service.Import;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class ErsatzTvGraphicsImportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "etv-graphics-tests-" + Guid.NewGuid().ToString("N"));

    public ErsatzTvGraphicsImportTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        TestFolders.Delete(_folder);
    }

    private void Database(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_folder, ErsatzTvImporter.DatabaseName)};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string Template(string kind, string name, string yaml)
    {
        string folder = Path.Combine(_folder, "templates", "graphics-elements", kind);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, yaml);
        return path;
    }

    /// <summary>A database with two watermarks and three graphics elements, used by two channels in different ways.</summary>
    private void Sample()
    {
        // The custom watermark's picture, cached under a hash without an extension, as ErsatzTV keeps it.
        string cache = Path.Combine(_folder, "cache", "artwork", "watermarks", "ab");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "abcdef"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Template("text", "now-playing.yml", """
            name: Now playing
            location: BottomLeft
            horizontal_margin_percent: 5
            vertical_margin_percent: 10
            width_percent: 40
            text_align: left
            base_style: big
            styles:
              - name: small
                font_size: 20
              - name: big
                font_family: Roboto
                font_size: 56
                font_weight: 700
                text_color: "#FFFFCC00"
                halo_color: "#000000"
                halo_width: 4
            text: |
              {{ if MediaItem_ShowTitle }}<span>{{ MediaItem_ShowTitle }}</span>{{ end }} - {{ MediaItem_Title }}
            """);
        Template("subtitle", "captions.yml", "name: Captions\n");
        // Stored as ErsatzTV saw it in Docker; found here beside the database.
        Database($"""
            CREATE TABLE Channel (Id INTEGER PRIMARY KEY, Name TEXT, Number TEXT, "Group" TEXT, FallbackFillerId INTEGER, WatermarkId INTEGER);
            CREATE TABLE ChannelWatermark (Id INTEGER PRIMARY KEY, Name TEXT, Mode INTEGER, ImageSource INTEGER, Image TEXT, Location INTEGER, Size INTEGER,
                WidthPercent REAL, HorizontalMarginPercent REAL, VerticalMarginPercent REAL, FrequencyMinutes INTEGER, DurationSeconds INTEGER, Opacity INTEGER,
                PlaceWithinSourceContent INTEGER, OpacityExpression TEXT, ZIndex INTEGER);
            CREATE TABLE GraphicsElement (Id INTEGER PRIMARY KEY, Path TEXT, Name TEXT, Kind INTEGER);
            CREATE TABLE Playout (Id INTEGER PRIMARY KEY, ChannelId INTEGER, ProgramScheduleId INTEGER, ScheduleKind INTEGER, ScheduleFile TEXT, DecoId INTEGER);
            CREATE TABLE ProgramScheduleItem (Id INTEGER PRIMARY KEY, ProgramScheduleId INTEGER, "Index" INTEGER, StartTime TEXT, CollectionType INTEGER);
            CREATE TABLE ProgramScheduleItemGraphicsElement (ProgramScheduleItemId INTEGER, GraphicsElementId INTEGER);
            CREATE TABLE Deco (Id INTEGER PRIMARY KEY, Name TEXT, WatermarkMode INTEGER, GraphicsElementsMode INTEGER);
            CREATE TABLE DecoWatermark (DecoId INTEGER, WatermarkId INTEGER);

            INSERT INTO Channel VALUES (1, 'Cartoons', '5', NULL, NULL, 1), (2, 'Movies', '6', NULL, NULL, 1);
            INSERT INTO ChannelWatermark VALUES
                (1, 'Bug', 2, 0, 'abcdef', 2, 0, 12, 4, 6, 10, 20, 80, 1, NULL, 1),
                (2, 'Logo', 1, 1, NULL, 0, 0, 10, 3, 3, 15, 15, 100, 0, NULL, 0);
            INSERT INTO GraphicsElement VALUES
                (1, '/root/.local/share/ersatztv/templates/graphics-elements/text/now-playing.yml', NULL, 1),
                (2, '/root/.local/share/ersatztv/templates/graphics-elements/subtitle/captions.yml', 'Captions', 2);
            INSERT INTO Playout VALUES (1, 1, 1, 1, NULL, NULL), (2, 2, NULL, 1, NULL, 1);
            INSERT INTO ProgramScheduleItem VALUES (1, 1, 0, NULL, 1);
            INSERT INTO ProgramScheduleItemGraphicsElement VALUES (1, 1), (1, 2);
            INSERT INTO Deco VALUES (1, 'Movie night', 2, 0);
            INSERT INTO DecoWatermark VALUES (1, 2);
            """);
    }

    [Fact]
    public void A_channel_takes_its_watermark_its_items_graphics_and_its_decos_in_place_of_its_own()
    {
        Sample();
        ImportedSchedule schedule = ErsatzTvImporter.Read(_folder);
        Assert.Equal(4, schedule.Graphics.Count);

        ImportedChannel cartoons = schedule.Channels[0], movies = schedule.Channels[1];
        Assert.Equal(new[] { "watermark:1", "element:1", "element:2" }, cartoons.Graphics.Select(graphic => graphic.Key));
        Assert.Contains(cartoons.GraphicsNotes, note => note.Contains("schedule or block items", StringComparison.Ordinal));

        // The deco overrides the channel's watermark with its own.
        Assert.Equal(new[] { "watermark:2" }, movies.Graphics.Select(graphic => graphic.Key));

        ImportedGraphic bug = cartoons.Graphics[0];
        Assert.Equal(("top_right", 12.0, 80.0, true, true), (bug.Anchor, bug.WidthPercent!.Value, bug.Opacity, bug.Intermittent, bug.InsidePicture));
        Assert.Equal(Path.Combine(_folder, "cache", "artwork", "watermarks", "ab", "abcdef"), bug.File);

        ImportedGraphic text = cartoons.Graphics[1];
        Assert.Equal(ImportedGraphicKind.Text, text.Kind);
        Assert.Equal("Now playing", text.Name);
        Assert.Equal("{title} - {episode}", text.Text);
        Assert.Equal(("bottom_left", "Roboto", 56f, 700, "#ffcc00", "#000000"),
            (text.Anchor, text.FontFamily, text.FontSize!.Value, text.FontWeight!.Value, text.Color, text.OutlineColor));

        Assert.Equal(ImportedGraphicKind.Unsupported, cartoons.Graphics[2].Kind);
        Assert.True(movies.Graphics[0].UsesChannelLogo);
    }

    [Fact]
    public async Task Watermarks_become_screen_bugs_and_text_elements_designs_kept_by_the_imported_channel()
    {
        Sample();
        ImportedSchedule schedule = ErsatzTvImporter.Read(_folder);
        ImportedChannel cartoons = schedule.Channels[0];

        ErsatzTvOverlayImport.Result result = await ErsatzTvOverlayImport.ConvertAsync(cartoons.Graphics, null, assets: null);
        Assert.Equal(2, result.Overlays.Count);
        Assert.Contains(result.Notes, note => note.Contains("Captions", StringComparison.Ordinal));

        // Drawn in ErsatzTV's z-order: the text (0) under the bug (1).
        Overlay text = result.Overlays[0], bug = result.Overlays[1];
        Assert.Equal((OverlayKinds.File, "top_right", 12.0, 80.0, true), (bug.Kind, bug.Anchor, bug.SizePercent, bug.Opacity, bug.ScreenBug));
        Assert.Equal((OverlayWhen.Clock, 10.0, 20.0), (bug.When, bug.EveryMinutes, bug.DurationSeconds));
        Assert.Equal(OverlayAppliesTo.Everything, bug.AppliesTo);

        Assert.Equal(OverlayKinds.Design, text.Kind);
        Assert.Equal(OverlayWhen.Always, text.When);
        OverlayLayer layer = Assert.Single(text.Layers);
        Assert.Equal(("{title} - {episode}", 768f, 96f), (layer.Text, layer.Width, layer.X));
        Assert.True(layer.Bold);
        Assert.Equal(1080 - 108 - layer.Height, layer.Y);

        // Kept by the imported channel as its own overlays, through YAML and back.
        var channel = new ChannelConfig { Id = "cartoons", Name = "Cartoons", Number = 5 };
        (int added, _) = await new OverlaysGraphicsImportHandler(new SchedularrTV.Service.Editor.TemplateAssets(_folder))
            .ApplyAsync(channel, cartoons, logoFile: null);
        Assert.Equal(2, added);
        var config = new SchedulerConfig { Channels = [channel] };
        SchedulerConfig saved = SchedulerConfigLoader.Parse(SchedulerConfigLoader.Serialize(config));
        OverlaysSection section = OverlayResolver.Read(saved.Channels[0].Plugins)!;
        Assert.Equal(new[] { "Now playing", "Bug" }, section.Overlays.Select(overlay => overlay.Name));

        // The cached picture was copied in with an extension.
        string kept = section.Overlays[1].File!;
        Assert.StartsWith(Path.Combine(_folder, "assets", OverlayPackages.AssetCategory), kept, StringComparison.Ordinal);
        Assert.EndsWith(".png", kept, StringComparison.Ordinal);
    }

    [Fact]
    public void Motion_and_image_elements_read_their_files_end_behaviour_and_exact_position()
    {
        ImportedGraphic motion = ErsatzTvGraphics.ParseElement("element:1", null, 3, """
            name: Sweep
            video_path: /videos/sweep.mov
            location: top_middle
            end_behavior: hold
            start_seconds: 30
            scale: true
            scale_width_percent: 25
            """);
        Assert.Equal((ImportedGraphicKind.Video, "top_center", false, 30.0, 25.0),
            (motion.Kind, motion.Anchor, motion.Loop, motion.StartSeconds!.Value, motion.WidthPercent!.Value));

        ImportedGraphic image = ErsatzTvGraphics.ParseElement("element:2", "Poster", 0, """
            image: "{{ MediaItem_Path }}"
            location_x: 10
            location_y: 20
            """);
        Assert.Equal(("top_left", 10.0, 20.0), (image.Anchor, image.MarginXPercent, image.MarginYPercent));
        Assert.NotNull(image.Problem);
        Assert.Null(image.WidthPercent);
    }
}
