using SchedularrTV.Core.Configuration;
using SchedularrTV.Service.Editor;
using SchedularrTV.Service.Import;
using SkiaSharp;

namespace SchedularrTV.Overlays;

/// <summary>
/// Makes overlays of ErsatzTV's watermarks and graphics elements: watermarks, image and motion elements as file
/// overlays (screen bugs) at the same corner, size, margins and opacity, shown all the way through or every few minutes
/// by the clock; text elements as designs with one text layer where the element sat. Their pictures and videos are
/// copied in with the other overlay files, so they keep working once ErsatzTV is gone.
/// </summary>
public static class ErsatzTvOverlayImport
{
    private const int CanvasWidth = 1920, CanvasHeight = 1080;

    /// <summary>The overlays made, in drawing order (ErsatzTV's z-index), and what didn't come over exactly.</summary>
    public sealed record Result(List<Overlay> Overlays, List<string> Notes);

    /// <param name="channelLogoFile">The logo shown by a watermark that uses the channel's logo, when it's a file here.</param>
    /// <param name="assets">Where pictures and videos are copied to; null leaves them where they are.</param>
    public static async Task<Result> ConvertAsync(IEnumerable<ImportedGraphic> graphics, string? channelLogoFile, TemplateAssets? assets,
        CancellationToken cancellationToken = default)
    {
        List<Overlay> overlays = [];
        List<string> notes = [];
        foreach (ImportedGraphic graphic in graphics.DistinctBy(graphic => graphic.Key).OrderBy(graphic => graphic.ZIndex))
        {
            if (graphic.Kind == ImportedGraphicKind.Unsupported)
            {
                notes.Add($"{graphic.Source} “{graphic.Name}” isn't brought over: {graphic.Problem}.");
                continue;
            }

            notes.AddRange(graphic.Notes.Select(note => $"“{graphic.Name}”: {note}"));
            Overlay overlay = graphic.Kind == ImportedGraphicKind.Text
                ? Text(graphic)
                : await FileOverlayAsync(graphic, channelLogoFile, assets, notes, cancellationToken).ConfigureAwait(false);
            Time(overlay, graphic);
            overlays.Add(overlay);
        }

        return new Result(overlays, notes);
    }

    /// <summary><paramref name="overlays"/> added to <paramref name="section"/>, each renamed when its name is taken there.</summary>
    public static void AddTo(OverlaysSection section, IEnumerable<Overlay> overlays)
    {
        foreach (Overlay overlay in overlays)
        {
            string name = string.IsNullOrWhiteSpace(overlay.Name) ? "Overlay" : overlay.Name;
            overlay.Name = name;
            for (int number = 2; section.Overlays.Any(other => string.Equals(other.Name, overlay.Name, StringComparison.OrdinalIgnoreCase)); number++)
            {
                overlay.Name = $"{name} {number}";
            }

            section.Overlays.Add(overlay);
        }
    }

    private static async Task<Overlay> FileOverlayAsync(ImportedGraphic graphic, string? channelLogoFile, TemplateAssets? assets, List<string> notes,
        CancellationToken cancellationToken)
    {
        string? file = graphic.UsesChannelLogo ? channelLogoFile : graphic.File;
        if (graphic.UsesChannelLogo && file is null)
        {
            notes.Add($"“{graphic.Name}” showed the channel's logo, which isn't a file on this computer; choose a picture for it.");
        }
        else if (graphic.Problem is { } problem)
        {
            notes.Add($"“{graphic.Name}”: {problem}.");
        }

        double? width = graphic.WidthPercent;
        if (width is null && file is not null)
        {
            width = OwnWidthPercent(file);
            if (width is null)
            {
                notes.Add($"“{graphic.Name}” was shown at its own size, which couldn't be measured; it's 12% of the picture's width here.");
            }
        }

        return new Overlay
        {
            Name = graphic.Name,
            Enabled = graphic.Enabled,
            Kind = OverlayKinds.File,
            File = file is null ? null : await KeepAsync(file, graphic.Kind == ImportedGraphicKind.Picture, assets, cancellationToken).ConfigureAwait(false),
            Anchor = OverlayAnchors.All.Contains(graphic.Anchor) ? graphic.Anchor : "bottom_right",
            SizePercent = Math.Round(Math.Clamp(width ?? 12, 1, 100), 2),
            MarginXPercent = graphic.MarginXPercent,
            MarginYPercent = graphic.MarginYPercent,
            Opacity = graphic.Opacity,
            InsidePicture = graphic.InsidePicture,
            Loop = graphic.Kind == ImportedGraphicKind.Video ? graphic.Loop : null,
            AppliesTo = graphic.IsWatermark ? OverlayAppliesTo.Everything : OverlayAppliesTo.Programmes,
            ScreenBug = graphic.IsWatermark,
            Additive = true
        };
    }

    /// <summary>A design the size of the picture, with the element's text in a box where it sat.</summary>
    private static Overlay Text(ImportedGraphic graphic)
    {
        float size = graphic.FontSize is { } given && given > 0 ? given : 48;
        string text = graphic.Text ?? string.Empty;
        int lines = Math.Max(1, text.Split('\n').Length) * (graphic.WordWrap ? 2 : 1);
        float width = (float)(CanvasWidth * Math.Clamp(graphic.WidthPercent ?? 50, 5, 100) / 100);
        float height = Math.Min(CanvasHeight, size * 1.35f * lines + 8);
        float marginX = (float)(CanvasWidth * graphic.MarginXPercent / 100);
        float marginY = (float)(CanvasHeight * graphic.MarginYPercent / 100);
        string[] parts = graphic.Anchor.Split('_');
        string vertical = parts[0];
        string horizontal = parts.Length > 1 ? parts[1] : "center";
        float x = horizontal switch
        {
            "left" => marginX,
            "right" => CanvasWidth - width - marginX,
            _ => (CanvasWidth - width) / 2
        };
        float y = vertical switch
        {
            "top" => marginY,
            "bottom" => CanvasHeight - height - marginY,
            _ => (CanvasHeight - height) / 2
        };

        bool outline = graphic.OutlineWidth is > 0;
        var layer = new OverlayLayer
        {
            Name = "Text",
            Kind = OverlayLayerKinds.Text,
            Text = text,
            X = MathF.Round(Math.Clamp(x, 0, CanvasWidth - width)),
            Y = MathF.Round(Math.Clamp(y, 0, CanvasHeight - height)),
            Width = MathF.Round(width),
            Height = MathF.Round(height),
            Color = graphic.Color ?? "#ffffff",
            FontFamily = string.IsNullOrWhiteSpace(graphic.FontFamily) ? "Arial" : graphic.FontFamily,
            FontSize = size,
            FontWeight = graphic.FontWeight,
            Bold = (graphic.FontWeight ?? 400) >= 600,
            Italic = graphic.Italic,
            Align = graphic.Align,
            WordWrap = graphic.WordWrap ? true : null,
            Shadow = false,
            Outline = outline ? true : null,
            OutlineStyle = outline
                ? new TextOutlineSettings { Color = graphic.OutlineColor ?? "#000000", Width = Math.Round(Math.Clamp(graphic.OutlineWidth!.Value / size * 100, 1, 50), 1) }
                : null
        };

        return new Overlay
        {
            Name = graphic.Name,
            Enabled = graphic.Enabled,
            Kind = OverlayKinds.Design,
            Width = CanvasWidth,
            Height = CanvasHeight,
            Opacity = graphic.Opacity,
            Layers = [layer],
            AppliesTo = OverlayAppliesTo.Programmes,
            Additive = true
        };
    }

    /// <summary>All the way through; every few minutes by the clock; or once, a while after the programme starts.</summary>
    private static void Time(Overlay overlay, ImportedGraphic graphic)
    {
        if (graphic.Intermittent)
        {
            overlay.When = OverlayWhen.Clock;
            overlay.EveryMinutes = graphic.EveryMinutes;
            overlay.DurationSeconds = graphic.DurationSeconds;
            overlay.OffsetSeconds = 0;
            overlay.FadeSeconds = Math.Min(1, graphic.DurationSeconds / 4);
        }
        else if (graphic.StartSeconds is { } start)
        {
            overlay.When = OverlayWhen.Start;
            overlay.OffsetSeconds = start;
            overlay.DurationSeconds = 15;
            overlay.FadeSeconds = 0;
        }
        else
        {
            overlay.When = OverlayWhen.Always;

            // ErsatzTV's always-on graphics don't fade around breaks.
            overlay.FadeSeconds = 0;
        }
    }

    /// <summary>The picture's own width as a percent of a 1920-wide picture, or null when it can't be read.</summary>
    private static double? OwnWidthPercent(string file)
    {
        try
        {
            using SKCodec? codec = SKCodec.Create(file);
            return codec is { Info.Width: > 0 } ? codec.Info.Width * 100.0 / CanvasWidth : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A copy kept with the other overlay files; a picture ErsatzTV cached without an extension gets one.</summary>
    private static async Task<string> KeepAsync(string file, bool picture, TemplateAssets? assets, CancellationToken cancellationToken)
    {
        if (assets is null || !File.Exists(file))
        {
            return file;
        }

        string extension = picture ? ChannelImporter.Extension(file) : string.Empty;
        if (extension.Length == 0)
        {
            return await assets.KeepAsync(OverlayPackages.AssetCategory, file, cancellationToken).ConfigureAwait(false);
        }

        await using var content = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return await assets.KeepAsync(OverlayPackages.AssetCategory, Path.GetFileName(file) + extension, content, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Keeps an imported ErsatzTV channel's watermarks and graphics elements as the new channel's own overlays.</summary>
public sealed class OverlaysGraphicsImportHandler(TemplateAssets assets) : IImportedGraphicsHandler
{
    public async Task<(int Added, IReadOnlyList<string> Notes)> ApplyAsync(ChannelConfig channel, ImportedChannel source, string? logoFile,
        CancellationToken cancellationToken = default)
    {
        ErsatzTvOverlayImport.Result result = await ErsatzTvOverlayImport.ConvertAsync(source.Graphics, logoFile, assets, cancellationToken).ConfigureAwait(false);
        if (result.Overlays.Count == 0)
        {
            return (0, result.Notes);
        }

        OverlaysSection section = OverlayResolver.Read(channel.Plugins) is { From: null or "" } existing ? existing : new OverlaysSection();
        section.Enabled = true;
        ErsatzTvOverlayImport.AddTo(section, result.Overlays);
        channel.Plugins ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        string key = channel.Plugins.Keys.FirstOrDefault(name => string.Equals(name, OverlayResolver.PluginId, StringComparison.OrdinalIgnoreCase))
                     ?? OverlayResolver.PluginId;
        channel.Plugins[key] = section;
        return (result.Overlays.Count, result.Notes);
    }
}
