using System.Diagnostics;
using System.Globalization;
using SkiaSharp;
using SchedularrTV.Plugins.Performance;

namespace SchedularrTV.GeneratedPromos;

/// <summary>A video playing in a box. Its frames come from an <see cref="IPromoVideoFrames"/> while drawing.</summary>
public sealed record PromoVideoLayer : PromoLayer
{
    public required string Path { get; init; }

    /// <summary>Where in the file playback begins.</summary>
    public TimeSpan SourceStart { get; init; }

    /// <summary>Starts playing when the layer starts to appear, rather than with the promo.</summary>
    public bool StartsWithLayer { get; init; }

    /// <summary>Starts over when it runs out; otherwise it holds its last frame.</summary>
    public bool Loop { get; init; }

    /// <summary>Fills the box, cropping the video; otherwise the whole video fits inside it.</summary>
    public bool Fill { get; init; }

    /// <summary>Stretch the picture to the layer bounds, including animated bounds.</summary>
    public bool Stretch { get; init; }

    /// <summary>Fit the source to this display shape before resizing the layer (credit squeezes).</summary>
    public double? SourceAspect { get; init; }

    public bool SourceCrop { get; init; }

    /// <summary>Stretch to the channel shape before applying the layer's own sizing.</summary>
    public bool SourceStretch { get; init; }

    public bool ChromaKey { get; init; }
    public string KeyColor { get; init; } = "#00FF00";
    public double KeyTolerance { get; init; } = 0.2;
    public double KeySoftness { get; init; } = 0.1;

    /// <summary>How big its frames are decoded: the largest the box gets (through its keyframes), in whole even pixels.</summary>
    public (int Width, int Height) FrameSize
    {
        get
        {
            float width = Bounds.Width;
            float height = Bounds.Height;
            foreach (PromoKeyframe key in Keyframes ?? [])
            {
                width = Math.Max(width, key.Bounds.Width);
                height = Math.Max(height, key.Bounds.Height);
            }

            // Big enough to look sharp, small enough to decode quickly: at most 1920 wide or 1080 high.
            float shrink = Math.Min(1, Math.Min(1920 / Math.Max(1, width), 1080 / Math.Max(1, height)));
            static int Even(float value) => Math.Max(2, (int)Math.Round(value / 2) * 2);
            return (Even(width * shrink), Even(height * shrink));
        }
    }

    /// <summary>How far into its own playback the video is at <paramref name="time"/> in the promo.</summary>
    public TimeSpan PlaybackAt(TimeSpan time) =>
        StartsWithLayer ? (time > Start ? time - Start : TimeSpan.Zero) : time;

    /// <summary>Source seek time for a still, including loop/hold behavior used by sequential decoding.</summary>
    public double SourceSecond(TimeSpan playback, double sourceDuration, int fps)
    {
        double second = Math.Max(0, SourceStart.TotalSeconds) + Math.Max(0, Math.Round(playback.TotalSeconds * fps) / fps);
        if (!double.IsFinite(sourceDuration) || sourceDuration <= 0) return second;
        return Loop ? second % sourceDuration : Math.Min(second, Math.Max(0, sourceDuration - 1d / fps));
    }

    /// <summary>
    /// Whether, not looping, it has run out (or is within a frame and a half of it) by <paramref name="playback"/>, so it
    /// shows its last frame. Seeking that close to the end often finds no frame at all, so the last one is read instead.
    /// </summary>
    public bool HoldsAt(TimeSpan playback, double sourceDuration, int fps) =>
        !Loop && double.IsFinite(sourceDuration) && sourceDuration > 0
        && Math.Max(0, SourceStart.TotalSeconds) + Math.Max(0, playback.TotalSeconds) >= sourceDuration - 1.5 / Math.Max(1, fps);

    /// <summary>The ffmpeg filters that size its frames to <see cref="FrameSize"/>, fitted or filled.</summary>
    public string SizeFilter(int fps)
    {
        (int width, int height) = FrameSize;
        string size = $"{width}:{height}";
        // Key at source resolution, before scaling mixes the background into foreground edges.
        // An alpha-capable format must also be selected BEFORE padding, even for opaque sources.
        string filter = $"fps={fps},format=rgba";
        if (ChromaKey)
        {
            SKColor color = SKColor.TryParse(KeyColor, out SKColor parsed) ? parsed : SKColors.Lime;
            double tolerance = double.IsFinite(KeyTolerance) ? Math.Clamp(KeyTolerance, 0.01, 1) : 0.2;
            double softness = double.IsFinite(KeySoftness) ? Math.Clamp(KeySoftness, 0, 1) : 0.1;
            filter += FormattableString.Invariant($",colorkey=0x{color.Red:X2}{color.Green:X2}{color.Blue:X2}:{tolerance:0.######}:{softness:0.######}");
        }
        if (SourceAspect is { } aspect && double.IsFinite(aspect) && aspect > 0)
        {
            int sourceWidth = Math.Max(2, (int)Math.Round(height * aspect / 2) * 2);
            string sourceSize = $"{sourceWidth}:{height}";
            if (SourceStretch)
            {
                // A stretching layer already does this in the final scale below.
                if (!Stretch) filter += $",scale={sourceSize},setsar=1";
            }
            else
            {
                // Normalise anamorphic sources before padding/cropping to the canvas's display shape.
                filter += ",scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1";
                filter += SourceCrop
                    ? $",scale={sourceSize}:force_original_aspect_ratio=increase,crop={sourceSize},setsar=1"
                    : $",scale={sourceSize}:force_original_aspect_ratio=decrease,pad={sourceSize}:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1";
            }
        }
        return filter + (Stretch ? $",scale={size},setsar=1,format=bgra" : Fill
            ? $",scale={size}:force_original_aspect_ratio=increase,crop={size},format=bgra"
            : $",scale={size}:force_original_aspect_ratio=decrease,pad={size}:(ow-iw)/2:(oh-ih)/2:color=black@0,format=bgra");
    }
}

/// <summary>
/// A video's very last frame, as a picture file: what a video that doesn't loop holds once it runs out. Read from the
/// last second of the file through to its end, keeping only the final frame, which works however the file's length is
/// reported (a seek to "just before the end" often lands after the last frame, and then there's nothing at all).
/// </summary>
public static class PromoVideoLastFrame
{
    /// <param name="filter">Sizes the frame as the caller needs it (null keeps it as it is).</param>
    /// <param name="output">A picture file (.png or .jpg); written over.</param>
    public static async Task<bool> ExtractAsync(string ffmpeg, string video, string? filter, string output, CancellationToken cancellationToken,
        string? decoder = null)
    {
        var info = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        List<string> arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-sseof", "-1"];
        if (decoder is not null) arguments.AddRange(["-c:v", decoder]);
        arguments.AddRange(["-i", video, "-an", "-sn"]);
        if (filter is { Length: > 0 }) arguments.AddRange(["-vf", filter]);
        // Each frame overwrites the one before, so the file left is the last.
        arguments.AddRange(["-update", "1", "-q:v", "3", output]);
        foreach (string argument in arguments) info.ArgumentList.Add(argument);

        try
        {
            File.Delete(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Written over below.
        }

        using Process process = Process.Start(info) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        Work.Track(process, "Generated Promos", "Reading a video's last frame");
        try
        {
            await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }

        return process.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
    }
}

/// <summary>Frames of video layers, to draw.</summary>
public interface IPromoVideoFrames
{
    /// <summary>The frame <paramref name="layer"/> shows <paramref name="playback"/> into its playback; null when there's none.</summary>
    /// <remarks>The image belongs to the provider and stays good until the next call for the same layer.</remarks>
    SKImage? Frame(PromoVideoLayer layer, TimeSpan playback);
}

/// <summary>Frames already decoded, one per layer: what a still preview draws.</summary>
public sealed class FixedVideoFrames(IReadOnlyDictionary<PromoVideoLayer, SKImage> frames) : IPromoVideoFrames
{
    public SKImage? Frame(PromoVideoLayer layer, TimeSpan playback) => frames.GetValueOrDefault(layer);
}

/// <summary>
/// Video layers' frames for a render, read in order from one ffmpeg per layer: the renderer asks for frames forwards
/// only, so each video is decoded once, straight through. A video that runs out holds its last frame.
/// </summary>
public sealed class PromoVideoStreams(string ffmpegPath, int fps, IReadOnlyDictionary<string, string?>? decoders = null) : IPromoVideoFrames, IDisposable
{
    private sealed class Reader(Process process, SKImageInfo info) : IDisposable
    {
        private readonly SKBitmap _bitmap = new(info);
        public int Index { get; private set; } = -1;
        public bool Ended { get; private set; }
        public SKImage? Image { get; private set; }

        /// <summary>Reads on to frame <paramref name="target"/> (or the last there is).</summary>
        public void ReadTo(int target)
        {
            bool advanced = false;
            while (!Ended && Index < target)
            {
                try
                {
                    // FromBitmap snapshots this mutable bitmap, so the held image survives the next read.
                    process.StandardOutput.BaseStream.ReadExactly(_bitmap.GetPixelSpan());
                    Index++;
                    advanced = true;
                }
                catch (EndOfStreamException)
                {
                    Ended = true;
                }
                catch (IOException)
                {
                    Ended = true;
                }
            }

            if (advanced)
            {
                _bitmap.NotifyPixelsChanged();
                Image?.Dispose();
                Image = SKImage.FromBitmap(_bitmap);
            }
        }

        public void Dispose()
        {
            Image?.Dispose();
            _bitmap.Dispose();
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                // Kill is asynchronous. Release the source file before the render returns.
                process.WaitForExit();
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private readonly Dictionary<PromoVideoLayer, Reader?> _streams = new(ReferenceEqualityComparer.Instance);

    public SKImage? Frame(PromoVideoLayer layer, TimeSpan playback)
    {
        if (!_streams.TryGetValue(layer, out Reader? stream))
        {
            stream = Open(layer);
            _streams[layer] = stream;
        }

        if (stream is null)
        {
            return null;
        }

        stream.ReadTo((int)Math.Round(playback.TotalSeconds * fps));
        return stream.Image;
    }

    private Reader? Open(PromoVideoLayer layer)
    {
        if (!File.Exists(layer.Path))
        {
            return null;
        }

        (int width, int height) = layer.FrameSize;
        var info = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        List<string> arguments = ["-hide_banner", "-loglevel", "error"];
        if (layer.Loop) arguments.AddRange(["-stream_loop", "-1"]);
        if (decoders?.GetValueOrDefault(layer.Path) is { } decoder) arguments.AddRange(["-c:v", decoder]);
        arguments.AddRange(["-ss", Seconds(layer.SourceStart), "-i", layer.Path, "-an", "-vf", layer.SizeFilter(fps),
            "-f", "rawvideo", "-pix_fmt", "bgra", "-"]);
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        Process? process = BackgroundProcess.Lower(Work.Track(Process.Start(info), "Generated Promos", "Decoding promo video"));
        if (process is null)
        {
            return null;
        }

        // Its complaints are read off as they come, so a chatty ffmpeg never stalls waiting for them to be read.
        _ = process.StandardError.ReadToEndAsync();
        // ffmpeg's bgra is straight (not premultiplied) alpha.
        return new Reader(process, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
    }

    public void Dispose()
    {
        foreach (Reader? stream in _streams.Values)
        {
            stream?.Dispose();
        }

        _streams.Clear();
    }

    internal static string Seconds(TimeSpan value) => Math.Max(0, value.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);
}
