using SchedularrTV.Service.Editor;
using SkiaSharp;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class VideoFrameBufferTests
{
    [Theory]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Premul)]
    [InlineData(SKColorType.Bgra8888, SKAlphaType.Unpremul)]
    [InlineData(SKColorType.Rgba8888, SKAlphaType.Unpremul)]
    public async Task Writes_channels_and_alpha_in_pipe_order_and_repeats_held_frames(SKColorType color, SKAlphaType alpha)
    {
        using var frame = new VideoFrameBuffer(new SKImageInfo(1, 1, color, alpha));
        using var pipe = new MemoryStream();
        frame.Canvas.Clear(new SKColor(255, 0, 0, 128));
        await frame.WriteAsync(pipe, default);
        await frame.WriteAsync(pipe, default, changed: false);
        frame.Canvas.Clear(SKColors.Transparent);
        await frame.WriteAsync(pipe, default);

        byte red = alpha == SKAlphaType.Premul ? (byte)128 : (byte)255;
        byte[] pixel = color == SKColorType.Bgra8888 ? [0, 0, red, 128] : [red, 0, 0, 128];
        Assert.Equal<byte>([.. pixel, .. pixel, 0, 0, 0, 0], pipe.ToArray());
    }
}
