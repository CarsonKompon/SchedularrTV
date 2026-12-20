using Avalonia.Controls;
using SkiaSharp;
using System.Xml.Linq;

namespace SchedularrTV.Tray;

/// <summary>
/// Recolour the guide in the shared two-path mark to show server status.
/// </summary>
internal static class TrayIconArt
{
    public static WindowIcon Create(ServerState state)
    {
        SKColor screen = state switch
        {
            ServerState.Running => new SKColor(56, 178, 106),
            ServerState.Starting or ServerState.Stopping => new SKColor(243, 183, 79),
            ServerState.Failed => new SKColor(242, 103, 109),
            _ => new SKColor(129, 140, 154)
        };

        using var bitmap = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            using var svg = typeof(TrayIconArt).Assembly.GetManifestResourceStream("mark.svg")!;
            using var paint = new SKPaint { IsAntialias = true };
            foreach (var part in XElement.Load(svg).Elements())
            {
                using var path = SKPath.ParseSvgPathData(part.Attribute("d")!.Value);
                path.FillType = SKPathFillType.EvenOdd;
                paint.Color = state == ServerState.Stopped || (string?)part.Attribute("id") == "guide"
                    ? screen : SKColor.Parse(part.Attribute("fill")!.Value);
                canvas.DrawPath(path, paint);
            }
        }

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new WindowIcon(new MemoryStream(png.ToArray()));
    }
}
