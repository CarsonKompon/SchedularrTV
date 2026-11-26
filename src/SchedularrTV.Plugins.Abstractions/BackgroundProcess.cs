using System.ComponentModel;
using System.Diagnostics;

namespace SchedularrTV.Plugins.Performance;

/// <summary>
/// Lets the channels on air go first. Programs started for work made ahead of time (rendering a promo, scanning for
/// chapters, probing a library) run below normal priority, so the operating system hands the processor to ErsatzTV's
/// live encodes whenever both want it, and the background work simply takes longer.
/// </summary>
/// <remarks>
/// Not for anything a viewer is waiting on as it plays (a live channel's browser or encoder, a radio station's sound):
/// those stay at normal priority. Whatever the lowered program starts in turn inherits its priority.
/// </remarks>
public static class BackgroundProcess
{
    /// <summary>
    /// Runs <paramref name="process"/> below normal priority (Windows <c>BelowNormal</c>, <c>nice 10</c> elsewhere);
    /// <paramref name="idle"/> runs it only when the processor would otherwise sit idle (<c>nice 19</c>).
    /// </summary>
    /// <returns><paramref name="process"/>, so a call can wrap <c>Process.Start</c>.</returns>
    public static Process? Lower(Process? process, bool idle = false)
    {
        if (process is null)
        {
            return null;
        }

        try
        {
            process.PriorityClass = idle ? ProcessPriorityClass.Idle : ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or PlatformNotSupportedException)
        {
            // Already finished, or the platform won't say; it just runs at normal priority.
        }

        return process;
    }
}
