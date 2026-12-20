using System.Runtime.InteropServices;
using SkiaSharp;

namespace SchedularrTV.Service.Editor;

/// <summary>Reusable raster canvas and raw ffmpeg input. Await each write before drawing again.</summary>
public sealed class VideoFrameBuffer : IDisposable
{
    private readonly SKSurface _surface;
    private readonly SKImageInfo _output;
    private readonly byte[] _bytes;
    private readonly IntPtr _address;

    public VideoFrameBuffer(SKImageInfo output)
    {
        _output = output;
        _bytes = GC.AllocateArray<byte>(output.BytesSize, pinned: true);
        _address = Marshal.UnsafeAddrOfPinnedArrayElement(_bytes, 0);
        // Draw directly into the pipe buffer unless Skia must convert to straight alpha.
        // The release context keeps the pinned array alive as long as Skia references it.
        _surface = (output.AlphaType == SKAlphaType.Premul
            ? SKSurface.Create(output, _address, output.RowBytes, static (_, _) => { }, _bytes)
            : SKSurface.Create(output.WithAlphaType(SKAlphaType.Premul)))
            ?? throw new InvalidOperationException("Could not create the video canvas.");
    }

    public SKCanvas Canvas => _surface.Canvas;

    public ValueTask WriteAsync(Stream input, CancellationToken token, bool changed = true)
    {
        if (changed && _output.AlphaType != SKAlphaType.Premul &&
            !_surface.ReadPixels(_output, _address, _output.RowBytes, 0, 0))
            throw new InvalidOperationException("Could not read the rendered frame.");

        return input.WriteAsync(_bytes, token);
    }

    public void Dispose() => _surface.Dispose();
}
