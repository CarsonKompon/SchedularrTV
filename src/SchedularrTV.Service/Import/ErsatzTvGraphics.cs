using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace SchedularrTV.Service.Import;

/// <summary>
/// Reads ErsatzTV's watermarks (the <c>ChannelWatermark</c> table, with their pictures from its artwork cache) and
/// graphics elements (the <c>GraphicsElement</c> table, each a YAML template under <c>templates/graphics-elements</c>),
/// and works out which a channel showed: its own watermark, its playout's deco, and the ones set on its schedule's
/// items and blocks.
/// </summary>
public static partial class ErsatzTvGraphics
{
    /// <summary>Every graphic in the database, and each channel's (with its logo), without reading the media library.</summary>
    public static ImportedSchedule Read(string path)
    {
        string file = ErsatzTvImporter.ResolvePath(path.Trim().Trim('"'));
        using SqliteSnapshot db = SqliteSnapshot.Open(file);
        if (!db.HasTable("Channel"))
        {
            throw new InvalidOperationException($"{file} doesn't look like ErsatzTV's database (it has no Channel table).");
        }

        string folder = Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".";
        var schedule = new ImportedSchedule { Source = ImportSource.ErsatzTv, From = file };
        var reader = new Reader(db, folder);
        foreach (Dictionary<string, object?> row in db.Rows("SELECT c.Id, c.Name, c.Number FROM Channel c"))
        {
            long id = SqliteSnapshot.Long(row, "Id") ?? 0;
            var channel = new ImportedChannel
            {
                SourceId = id.ToString(CultureInfo.InvariantCulture),
                Name = SqliteSnapshot.Text(row, "Name") ?? $"Channel {id}",
                Number = double.TryParse(SqliteSnapshot.Text(row, "Number"), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? (int)Math.Floor(number) : 0,
                Logo = ErsatzTvImporter.Reader.LogoFile(db, folder, id)
            };
            reader.ForChannel(channel, id);
            schedule.Channels.Add(channel);
        }

        schedule.Graphics.AddRange(reader.All());
        List<ImportedChannel> ordered = [.. schedule.Channels.OrderBy(channel => channel.Number)];
        schedule.Channels.Clear();
        schedule.Channels.AddRange(ordered);
        return schedule;
    }

    // ChannelWatermarkMode
    private const int ModeNone = 0, ModeIntermittent = 2, ModeOpacityExpression = 3;

    // ChannelWatermarkImageSource
    private const int SourceChannelLogo = 1, SourceResource = 100;

    // WatermarkSize
    private const int SizeActual = 1;

    // DecoMode
    private const int DecoInherit = 0, DecoDisable = 1, DecoOverride = 2;

    // GraphicsElementKind
    private const int ElementImage = 0, ElementText = 1, ElementSubtitle = 2, ElementMotion = 3, ElementScript = 4;

    /// <summary>ErsatzTV's <c>WatermarkLocation</c> (as a number, or by name in a YAML template) as an overlay anchor.</summary>
    public static string Anchor(object? location)
    {
        string text = (Convert.ToString(location, CultureInfo.InvariantCulture) ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return text switch
        {
            "0" or "bottomright" => "bottom_right",
            "1" or "bottomleft" => "bottom_left",
            "2" or "topright" => "top_right",
            "3" or "topleft" => "top_left",
            "4" or "topmiddle" or "topcenter" => "top_center",
            "5" or "rightmiddle" or "middleright" or "centerright" => "center_right",
            "6" or "bottommiddle" or "bottomcenter" => "bottom_center",
            "7" or "leftmiddle" or "middleleft" or "centerleft" => "center_left",
            "8" or "middlecenter" or "center" or "middle" => "center",
            _ => "bottom_right"
        };
    }

    /// <summary>
    /// A graphics element's template with its Scriban parts worked out: <c>{{ MediaItem_ShowTitle }}</c> and the like
    /// become overlay tokens, conditions and anything else are dropped (and noted).
    /// </summary>
    public static ImportedGraphic ParseElement(string key, string? name, int kind, string yaml, string? templateFolder = null)
    {
        string source = kind switch
        {
            ElementImage => "Image element",
            ElementText => "Text element",
            ElementSubtitle => "Subtitle element",
            ElementMotion => "Motion element",
            ElementScript => "Script element",
            _ => "Graphics element"
        };

        if (kind is not (ElementImage or ElementText or ElementMotion))
        {
            return new ImportedGraphic
            {
                Key = key, Name = name ?? source, Source = source, Kind = ImportedGraphicKind.Unsupported,
                Problem = kind == ElementSubtitle
                    ? "subtitle elements are drawn from files ErsatzTV makes as it plays; make it again as a design"
                    : kind == ElementScript ? "script elements run a program of ErsatzTV's own; make it again as a design" : "ErsatzTV's kind of element isn't known here"
            };
        }

        List<string> notes = [];
        (string plain, Dictionary<string, string> tokens) = Untemplate(yaml, notes);
        Dictionary<string, object?> map;
        try
        {
            map = Normalise(new DeserializerBuilder().Build().Deserialize<object?>(plain)) as Dictionary<string, object?> ?? [];
        }
        catch (YamlException ex)
        {
            return new ImportedGraphic
            {
                Key = key, Name = name ?? source, Source = source, Kind = ImportedGraphicKind.Unsupported,
                Problem = $"its template couldn't be read ({ex.Message})"
            };
        }

        string? Get(string field) => map.TryGetValue(Plain(field), out object? value) && value is not null and not Dictionary<string, object?> and not List<object?>
            ? Fill(Convert.ToString(value, CultureInfo.InvariantCulture), tokens)
            : null;
        double? Number(string field) => double.TryParse(Get(field), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
        bool Flag(string field) => bool.TryParse(Get(field), out bool on) && on;

        ImportedGraphicKind graphicKind = kind switch
        {
            ElementText => ImportedGraphicKind.Text,
            ElementMotion => ImportedGraphicKind.Video,
            _ => ImportedGraphicKind.Picture
        };

        var graphic = new ImportedGraphic
        {
            Key = key,
            Name = Get("name") ?? name ?? source,
            Source = source,
            Kind = graphicKind,
            Anchor = Anchor(Get("location")),
            MarginXPercent = Number("horizontal_margin_percent") ?? 0,
            MarginYPercent = Number("vertical_margin_percent") ?? 0,
            ZIndex = (int)(Number("z_index") ?? 0),
            Opacity = Math.Clamp(Number("opacity_percent") ?? 100, 0, 100)
        };
        graphic.Notes.AddRange(notes);

        if (Get("opacity_expression") is { Length: > 0 })
        {
            graphic.Notes.Add("Its opacity expression isn't brought over; it shows all the way through at its opacity. Set its timing under When.");
        }

        if (graphicKind == ImportedGraphicKind.Text)
        {
            ReadText(graphic, map, tokens, Get, Number);
            return graphic;
        }

        string fileField = graphicKind == ImportedGraphicKind.Video ? "video_path" : "image";
        string? raw = map.TryGetValue(Plain(fileField), out object? stored) ? Convert.ToString(stored, CultureInfo.InvariantCulture) : null;
        string? file = Get(fileField);
        if (raw?.Contains("ETVTOKEN", StringComparison.Ordinal) == true)
        {
            graphic.Problem = "its file is worked out by ErsatzTV for each programme; choose a picture for it instead";
        }
        else if (string.IsNullOrWhiteSpace(file))
        {
            graphic.Problem = "it names no file";
        }
        else
        {
            graphic.File = LocalFile(file, templateFolder);
            if (!System.IO.File.Exists(graphic.File))
            {
                graphic.Notes.Add($"Its file {file} isn't on this computer; choose it again in the overlay.");
            }
        }

        if (Number("location_x") is { } x && Number("location_y") is { } y)
        {
            // An exact position: from the top left corner.
            graphic.Anchor = "top_left";
            graphic.MarginXPercent = x;
            graphic.MarginYPercent = y;
        }

        graphic.WidthPercent = Flag("scale") ? Number("scale_width_percent") : null;
        graphic.InsidePicture = Flag("place_within_source_content");

        if (graphicKind == ImportedGraphicKind.Video)
        {
            string end = (Get("end_behavior") ?? "disappear").Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            graphic.Loop = end == "loop";
            if (end == "disappear")
            {
                graphic.Notes.Add("It disappeared when its video ended; here it holds its last frame until the overlay ends. Set how long it shows under When.");
            }

            if (Number("start_seconds") is { } start)
            {
                graphic.StartSeconds = start;
            }
        }

        return graphic;
    }

    private static void ReadText(ImportedGraphic graphic, Dictionary<string, object?> map, Dictionary<string, string> tokens,
        Func<string, string?> get, Func<string, double?> number)
    {
        string text = get("text") ?? string.Empty;
        string stripped = MarkupRegex().Replace(text, string.Empty);
        if (stripped != text)
        {
            graphic.Notes.Add("Its text's styling tags were taken out; the whole text has one style.");
        }

        graphic.Text = stripped.Trim();
        graphic.WidthPercent = number("width_percent") ?? 50;
        graphic.WordWrap = string.Equals(get("text_fit"), "wrap", StringComparison.OrdinalIgnoreCase);
        graphic.Align = (get("text_align") ?? "left").ToLowerInvariant() switch
        {
            "center" or "centre" => "center",
            "right" => "right",
            _ => "left"
        };

        // Its base style, else its first.
        List<Dictionary<string, object?>> styles = map.TryGetValue("styles", out object? list) && list is List<object?> items
            ? [.. items.OfType<Dictionary<string, object?>>()]
            : [];
        string? baseStyle = get("base_style");
        Dictionary<string, object?>? style = styles.FirstOrDefault(candidate => string.Equals(Text(candidate, "name"), baseStyle, StringComparison.OrdinalIgnoreCase))
                                            ?? styles.FirstOrDefault();
        if (style is null)
        {
            return;
        }

        graphic.FontFamily = Text(style, "font_family");
        graphic.FontSize = float.TryParse(Text(style, "font_size"), NumberStyles.Float, CultureInfo.InvariantCulture, out float size) ? size : null;
        graphic.FontWeight = int.TryParse(Text(style, "font_weight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int weight) ? weight : null;
        graphic.Italic = bool.TryParse(Text(style, "font_italic"), out bool italic) && italic;
        graphic.Color = Colour(Text(style, "text_color"));
        if (float.TryParse(Text(style, "halo_width"), NumberStyles.Float, CultureInfo.InvariantCulture, out float halo) && halo > 0)
        {
            graphic.OutlineWidth = halo;
            graphic.OutlineColor = Colour(Text(style, "halo_color")) ?? "#000000";
        }

        if (styles.Count > 1)
        {
            graphic.Notes.Add($"It had {styles.Count} text styles; it uses \"{Text(style, "name") ?? "the first"}\" for all of its text.");
        }

        string? Text(Dictionary<string, object?> values, string field) =>
            values.TryGetValue(Plain(field), out object? value) && value is not null ? Fill(Convert.ToString(value, CultureInfo.InvariantCulture), tokens) : null;
    }

    /// <summary>#rrggbb from ErsatzTV's #rrggbb, #aarrggbb or #rgb; null for anything else.</summary>
    public static string? Colour(string? text)
    {
        string value = (text ?? string.Empty).Trim().TrimStart('#');
        if (!value.All(Uri.IsHexDigit))
        {
            return null;
        }

        return value.Length switch
        {
            6 => "#" + value.ToLowerInvariant(),
            8 => "#" + value[2..].ToLowerInvariant(),
            3 => "#" + string.Concat(value.Select(c => new string(c, 2))).ToLowerInvariant(),
            _ => null
        };
    }

    // ErsatzTV's template variables and the overlay tokens that stand for them.
    private static readonly Dictionary<string, string> Variables = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MediaItem_ShowTitle"] = "{title}",
        ["MediaItem_ShowYear"] = "{year}",
        ["MediaItem_ReleaseDate"] = "{year}",
        ["Channel_Name"] = "{channel}",
        ["MediaItem_Artist"] = "{tag.artist}",
        ["MediaItem_Album"] = "{tag.album}"
    };

    /// <summary>
    /// The template with each <c>{{ … }}</c> replaced by a placeholder YAML reads as plain text (the token it fills in
    /// is in the second value), so a token's braces can't be read as YAML.
    /// </summary>
    private static (string Yaml, Dictionary<string, string> Tokens) Untemplate(string yaml, List<string> notes)
    {
        Dictionary<string, string> tokens = new(StringComparer.Ordinal);
        bool usesShowTitle = yaml.Contains("MediaItem_ShowTitle", StringComparison.OrdinalIgnoreCase);
        HashSet<string> dropped = new(StringComparer.OrdinalIgnoreCase);
        bool conditions = false;
        string plain = ScribanRegex().Replace(yaml, match =>
        {
            string inner = match.Groups[1].Value.Trim();
            string first = IdentifierRegex().Match(inner).Value;
            if (first is "if" or "else" or "elseif" or "end" or "for" or "while" or "case" or "when" or "capture" or "func" or "ret" or "break" or "continue"
                || inner.Contains(" = ", StringComparison.Ordinal))
            {
                conditions = true;
                return string.Empty;
            }

            string? token = string.Equals(first, "MediaItem_Title", StringComparison.OrdinalIgnoreCase)
                ? usesShowTitle ? "{episode}" : "{title}"
                : Variables.GetValueOrDefault(first);
            if (token is null)
            {
                if (first.Length > 0)
                {
                    dropped.Add(first);
                }

                token = string.Empty;
            }

            string placeholder = $"ETVTOKEN{tokens.Count}X";
            tokens[placeholder] = token;
            return placeholder;
        });

        if (conditions)
        {
            notes.Add("Its template had conditions ({{ if … }}); every part of it is kept.");
        }

        if (dropped.Count > 0)
        {
            notes.Add($"These template values have nothing to match here and were left out: {string.Join(", ", dropped)}.");
        }

        return (plain, tokens);
    }

    private static string? Fill(string? text, Dictionary<string, string> tokens)
    {
        if (text is null || !text.Contains("ETVTOKEN", StringComparison.Ordinal))
        {
            return text;
        }

        string filled = PlaceholderRegex().Replace(text, match => tokens.GetValueOrDefault(match.Value, string.Empty));
        return filled.Length == 0 ? null : filled;
    }

    /// <summary>A YAML key compared loosely (<c>opacity_percent</c>, <c>opacityPercent</c>).</summary>
    private static string Plain(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static object? Normalise(object? value) => value switch
    {
        IDictionary<object, object?> map => map.ToDictionary(pair => Plain(Convert.ToString(pair.Key, CultureInfo.InvariantCulture) ?? string.Empty),
            pair => Normalise(pair.Value)),
        IList<object?> list => list.Select(Normalise).ToList(),
        _ => value
    };

    /// <summary>
    /// A path ErsatzTV wrote, on this computer: as it is when it's there, else (for ErsatzTV in Docker) the same file
    /// under the folder the database is in, from its <c>templates</c> or <c>cache</c> folder down.
    /// </summary>
    public static string LocalFile(string path, string? folder)
    {
        string trimmed = path.Trim().Trim('"');
        if (System.IO.File.Exists(trimmed) || folder is null)
        {
            return trimmed;
        }

        string[] parts = trimmed.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (string anchor in new[] { "templates", "cache", "resources" })
        {
            int at = Array.FindLastIndex(parts, part => string.Equals(part, anchor, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                string candidate = Path.Combine([folder, .. parts[at..]]);
                if (System.IO.File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return trimmed;
    }

    [GeneratedRegex(@"\{\{[-~]?(.*?)[-~]?\}\}", RegexOptions.Singleline)]
    private static partial Regex ScribanRegex();

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex IdentifierRegex();

    [GeneratedRegex(@"ETVTOKEN\d+X")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"</?[A-Za-z][^<>]*>")]
    private static partial Regex MarkupRegex();

    /// <summary>Looks graphics up as channels need them, each read once.</summary>
    internal sealed class Reader(SqliteSnapshot db, string folder)
    {
        private Dictionary<long, ImportedGraphic>? _watermarks;
        private Dictionary<long, ImportedGraphic>? _elements;

        private Dictionary<long, ImportedGraphic> Watermarks => _watermarks ??= LoadWatermarks();

        private Dictionary<long, ImportedGraphic> Elements => _elements ??= LoadElements();

        /// <summary>Every watermark, then every graphics element.</summary>
        public IEnumerable<ImportedGraphic> All() => Watermarks.OrderBy(pair => pair.Key).Select(pair => pair.Value)
            .Concat(Elements.OrderBy(pair => pair.Key).Select(pair => pair.Value));

        private Dictionary<long, ImportedGraphic> LoadWatermarks()
        {
            Dictionary<long, ImportedGraphic> watermarks = [];
            if (!db.HasTable("ChannelWatermark"))
            {
                return watermarks;
            }

            string Column(string name) => db.Select("ChannelWatermark", "w", name);
            foreach (Dictionary<string, object?> row in db.Rows(
                         $"SELECT w.Id, {Column("Name")} AS Name, {Column("Mode")} AS Mode, {Column("ImageSource")} AS ImageSource, {Column("Image")} AS Image, "
                         + $"{Column("Location")} AS Location, {Column("Size")} AS Size, {Column("WidthPercent")} AS WidthPercent, "
                         + $"{Column("HorizontalMarginPercent")} AS HorizontalMarginPercent, {Column("VerticalMarginPercent")} AS VerticalMarginPercent, "
                         + $"{Column("FrequencyMinutes")} AS FrequencyMinutes, {Column("DurationSeconds")} AS DurationSeconds, {Column("Opacity")} AS Opacity, "
                         + $"{Column("PlaceWithinSourceContent")} AS PlaceWithinSourceContent, {Column("ZIndex")} AS ZIndex FROM ChannelWatermark w"))
            {
                if (SqliteSnapshot.Long(row, "Id") is not { } id)
                {
                    continue;
                }

                long mode = SqliteSnapshot.Long(row, "Mode") ?? 1;
                long source = SqliteSnapshot.Long(row, "ImageSource") ?? 0;
                string name = SqliteSnapshot.Text(row, "Name") ?? $"Watermark {id}";
                var graphic = new ImportedGraphic
                {
                    Key = $"watermark:{id}",
                    Name = name,
                    Source = "Watermark",
                    Kind = source == SourceResource ? ImportedGraphicKind.Unsupported : ImportedGraphicKind.Picture,
                    IsWatermark = true,
                    UsesChannelLogo = source == SourceChannelLogo,
                    Anchor = Anchor(SqliteSnapshot.Long(row, "Location") ?? 0),
                    WidthPercent = SqliteSnapshot.Long(row, "Size") == SizeActual ? null : Real(row, "WidthPercent") ?? 15,
                    MarginXPercent = Real(row, "HorizontalMarginPercent") ?? 5,
                    MarginYPercent = Real(row, "VerticalMarginPercent") ?? 5,
                    Opacity = Math.Clamp(Real(row, "Opacity") ?? 100, 0, 100),
                    InsidePicture = SqliteSnapshot.Int(row, "PlaceWithinSourceContent") == 1,
                    Enabled = mode != ModeNone,
                    Intermittent = mode == ModeIntermittent,
                    EveryMinutes = Math.Max(1, Real(row, "FrequencyMinutes") ?? 15),
                    DurationSeconds = Math.Max(1, Real(row, "DurationSeconds") ?? 15),
                    ZIndex = SqliteSnapshot.Int(row, "ZIndex") ?? 0,
                    Problem = source == SourceResource ? "it shows one of ErsatzTV's own built-in pictures; choose a picture for it instead" : null
                };

                if (mode == ModeOpacityExpression)
                {
                    graphic.Notes.Add("Its opacity expression isn't brought over; it shows all the way through. Set its timing under When.");
                }

                if (mode == ModeNone)
                {
                    graphic.Notes.Add("It was switched off (mode None), so it comes over switched off.");
                }

                if (source == 0)
                {
                    graphic.File = CachedFile(SqliteSnapshot.Text(row, "Image"), "watermarks");
                    if (graphic.File is null)
                    {
                        graphic.Notes.Add("Its picture isn't in ErsatzTV's artwork cache on this computer; choose it again in the overlay.");
                    }
                }

                watermarks[id] = graphic;
            }

            return watermarks;
        }

        private Dictionary<long, ImportedGraphic> LoadElements()
        {
            Dictionary<long, ImportedGraphic> elements = [];
            if (!db.HasTable("GraphicsElement"))
            {
                return elements;
            }

            foreach (Dictionary<string, object?> row in db.Rows(
                         $"SELECT g.Id, {db.Select("GraphicsElement", "g", "Path")} AS Path, {db.Select("GraphicsElement", "g", "Name")} AS Name, "
                         + $"{db.Select("GraphicsElement", "g", "Kind")} AS Kind FROM GraphicsElement g"))
            {
                if (SqliteSnapshot.Long(row, "Id") is not { } id)
                {
                    continue;
                }

                string key = $"element:{id}";
                string? stored = SqliteSnapshot.Text(row, "Path");
                string? name = SqliteSnapshot.Text(row, "Name") ?? (stored is null ? null : Path.GetFileNameWithoutExtension(stored.Replace('\\', '/').Split('/')[^1]));
                int kind = SqliteSnapshot.Int(row, "Kind") ?? ElementImage;
                string? file = stored is null ? null : LocalFile(stored, folder);
                if (file is null || !System.IO.File.Exists(file))
                {
                    elements[id] = new ImportedGraphic
                    {
                        Key = key, Name = name ?? $"Graphics element {id}", Source = "Graphics element", Kind = ImportedGraphicKind.Unsupported,
                        Problem = $"its template {stored} isn't on this computer (copy ErsatzTV's templates folder beside its database)"
                    };
                    continue;
                }

                try
                {
                    elements[id] = ParseElement(key, name, kind, System.IO.File.ReadAllText(file), folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    elements[id] = new ImportedGraphic
                    {
                        Key = key, Name = name ?? $"Graphics element {id}", Source = "Graphics element", Kind = ImportedGraphicKind.Unsupported,
                        Problem = $"its template couldn't be read ({ex.Message})"
                    };
                }
            }

            return elements;
        }

        private static double? Real(IReadOnlyDictionary<string, object?> row, string column) =>
            row.TryGetValue(column, out object? value) && value is not null
                && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                ? number
                : null;

        /// <summary>A picture in ErsatzTV's artwork cache (kept under a hash, in a folder named by its first two characters).</summary>
        private string? CachedFile(string? stored, string kind)
        {
            if (stored is null)
            {
                return null;
            }

            string cache = Path.Combine(folder, "cache", "artwork", kind);
            string[] candidates =
            [
                stored,
                Path.Combine(cache, stored),
                Path.Combine(cache, stored.Length > 2 ? stored[..2] : stored, stored),
                Path.Combine(folder, "cache", "artwork", stored),
                LocalFile(stored, folder)
            ];
            return candidates.FirstOrDefault(candidate => Path.IsPathRooted(candidate) && System.IO.File.Exists(candidate));
        }

        /// <summary>
        /// The graphics the channel showed: its watermark, changed by its playout's deco (and the decos of its block
        /// templates), and those set on its schedule's items or blocks, which here show on the whole channel.
        /// </summary>
        public void ForChannel(ImportedChannel channel, long channelId)
        {
            List<long> watermarks = [];
            List<long> elements = [];
            bool fromItems = false, fromTimes = false;

            if (db.Column("Channel", "WatermarkId") is not null)
            {
                watermarks.AddRange(db.Rows("SELECT WatermarkId FROM Channel WHERE Id = $id AND WatermarkId IS NOT NULL", ("$id", channelId))
                    .Select(row => SqliteSnapshot.Long(row, "WatermarkId")).OfType<long>());
            }

            if (db.HasTable("Playout"))
            {
                foreach (Dictionary<string, object?> playout in db.Rows(
                             $"SELECT p.Id, {db.Select("Playout", "p", "ProgramScheduleId")} AS ProgramScheduleId, {db.Select("Playout", "p", "DecoId")} AS DecoId "
                             + "FROM Playout p WHERE p.ChannelId = $id", ("$id", channelId)))
                {
                    long playoutId = SqliteSnapshot.Long(playout, "Id") ?? 0;
                    if (SqliteSnapshot.Long(playout, "DecoId") is { } deco)
                    {
                        ApplyDeco(deco, watermarks, elements, merge: false);
                    }

                    // Classic schedules, and their alternates.
                    List<long> schedules = [.. new[] { SqliteSnapshot.Long(playout, "ProgramScheduleId") }.OfType<long>()];
                    if (db.HasTable("ProgramScheduleAlternate"))
                    {
                        schedules.AddRange(db.Rows("SELECT ProgramScheduleId FROM ProgramScheduleAlternate WHERE PlayoutId = $id", ("$id", playoutId))
                            .Select(row => SqliteSnapshot.Long(row, "ProgramScheduleId")).OfType<long>());
                    }

                    foreach (long schedule in schedules.Distinct())
                    {
                        fromItems |= ScheduleItems(schedule, watermarks, elements);
                    }

                    // Block schedules: their blocks' items, and the decos laid over their templates.
                    if (db.HasTable("PlayoutTemplate"))
                    {
                        foreach (Dictionary<string, object?> template in db.Rows(
                                     $"SELECT TemplateId, {db.Select("PlayoutTemplate", "pt", "DecoTemplateId")} AS DecoTemplateId FROM PlayoutTemplate pt WHERE pt.PlayoutId = $id",
                                     ("$id", playoutId)))
                        {
                            if (SqliteSnapshot.Long(template, "TemplateId") is { } templateId)
                            {
                                fromItems |= BlockItems(templateId, watermarks, elements);
                            }

                            if (SqliteSnapshot.Long(template, "DecoTemplateId") is { } decoTemplate && db.HasTable("DecoTemplateItem"))
                            {
                                foreach (long timedDeco in db.Rows("SELECT DecoId FROM DecoTemplateItem WHERE DecoTemplateId = $id", ("$id", decoTemplate))
                                             .Select(row => SqliteSnapshot.Long(row, "DecoId")).OfType<long>())
                                {
                                    fromTimes |= ApplyDeco(timedDeco, watermarks, elements, merge: true);
                                }
                            }
                        }
                    }
                }
            }

            foreach (long id in watermarks.Distinct())
            {
                if (Watermarks.TryGetValue(id, out ImportedGraphic? graphic))
                {
                    channel.Graphics.Add(graphic);
                }
            }

            foreach (long id in elements.Distinct())
            {
                if (Elements.TryGetValue(id, out ImportedGraphic? graphic))
                {
                    channel.Graphics.Add(graphic);
                }
            }

            if (fromItems)
            {
                channel.GraphicsNotes.Add("Some of its watermarks or graphics were set on schedule or block items, so ErsatzTV showed them only then; here they show on the whole channel. Move them to a block's overlays if they belong to it.");
            }

            if (fromTimes)
            {
                channel.GraphicsNotes.Add("Some came from decos laid over parts of its day; here they show all the time.");
            }
        }

        /// <summary>A deco's watermarks and graphics elements, by its modes. True when it added any.</summary>
        private bool ApplyDeco(long decoId, List<long> watermarks, List<long> elements, bool merge)
        {
            if (!db.HasTable("Deco"))
            {
                return false;
            }

            Dictionary<string, object?>? deco = db.Rows(
                $"SELECT {db.Select("Deco", "d", "WatermarkMode")} AS WatermarkMode, {db.Select("Deco", "d", "GraphicsElementsMode")} AS GraphicsElementsMode "
                + "FROM Deco d WHERE d.Id = $id", ("$id", decoId)).FirstOrDefault();
            if (deco is null)
            {
                return false;
            }

            bool added = false;
            added |= Apply(SqliteSnapshot.Long(deco, "WatermarkMode") ?? DecoInherit, watermarks, "DecoWatermark", "WatermarkId");
            added |= Apply(SqliteSnapshot.Long(deco, "GraphicsElementsMode") ?? DecoInherit, elements, "DecoGraphicsElement", "GraphicsElementId");
            return added;

            bool Apply(long mode, List<long> into, string table, string column)
            {
                if (mode == DecoInherit)
                {
                    return false;
                }

                // Laid over only part of the day (merge), a deco can't take the channel's own away the rest of the time.
                if (!merge && mode is DecoDisable or DecoOverride)
                {
                    into.Clear();
                }

                if (mode == DecoDisable || !db.HasTable(table))
                {
                    return false;
                }

                List<long> ids = [.. db.Rows($"SELECT {column} FROM {table} WHERE DecoId = $id", ("$id", decoId))
                    .Select(row => SqliteSnapshot.Long(row, column)).OfType<long>()];
                into.AddRange(ids);
                return ids.Count > 0;
            }
        }

        /// <summary>The watermarks and graphics elements set on a classic schedule's items. True when there were any.</summary>
        private bool ScheduleItems(long scheduleId, List<long> watermarks, List<long> elements)
        {
            if (!db.HasTable("ProgramScheduleItem"))
            {
                return false;
            }

            int before = watermarks.Count + elements.Count;
            const string Items = "SELECT i.Id FROM ProgramScheduleItem i WHERE i.ProgramScheduleId = $id";
            if (db.Column("ProgramScheduleItem", "WatermarkId") is not null)
            {
                watermarks.AddRange(db.Rows("SELECT WatermarkId FROM ProgramScheduleItem WHERE ProgramScheduleId = $id AND WatermarkId IS NOT NULL", ("$id", scheduleId))
                    .Select(row => SqliteSnapshot.Long(row, "WatermarkId")).OfType<long>());
            }

            if (db.HasTable("ProgramScheduleItemWatermark"))
            {
                watermarks.AddRange(db.Rows($"SELECT WatermarkId FROM ProgramScheduleItemWatermark WHERE ProgramScheduleItemId IN ({Items})", ("$id", scheduleId))
                    .Select(row => SqliteSnapshot.Long(row, "WatermarkId")).OfType<long>());
            }

            if (db.HasTable("ProgramScheduleItemGraphicsElement"))
            {
                elements.AddRange(db.Rows($"SELECT GraphicsElementId FROM ProgramScheduleItemGraphicsElement WHERE ProgramScheduleItemId IN ({Items})", ("$id", scheduleId))
                    .Select(row => SqliteSnapshot.Long(row, "GraphicsElementId")).OfType<long>());
            }

            return watermarks.Count + elements.Count > before;
        }

        /// <summary>The watermarks and graphics elements set on the items of a template's blocks. True when there were any.</summary>
        private bool BlockItems(long templateId, List<long> watermarks, List<long> elements)
        {
            if (!db.HasTable("TemplateItem") || !db.HasTable("BlockItem"))
            {
                return false;
            }

            int before = watermarks.Count + elements.Count;
            const string Items = "SELECT bi.Id FROM BlockItem bi WHERE bi.BlockId IN (SELECT ti.BlockId FROM TemplateItem ti WHERE ti.TemplateId = $id)";
            if (db.HasTable("BlockItemWatermark"))
            {
                watermarks.AddRange(db.Rows($"SELECT WatermarkId FROM BlockItemWatermark WHERE BlockItemId IN ({Items})", ("$id", templateId))
                    .Select(row => SqliteSnapshot.Long(row, "WatermarkId")).OfType<long>());
            }

            if (db.HasTable("BlockItemGraphicsElement"))
            {
                elements.AddRange(db.Rows($"SELECT GraphicsElementId FROM BlockItemGraphicsElement WHERE BlockItemId IN ({Items})", ("$id", templateId))
                    .Select(row => SqliteSnapshot.Long(row, "GraphicsElementId")).OfType<long>());
            }

            return watermarks.Count + elements.Count > before;
        }
    }
}
