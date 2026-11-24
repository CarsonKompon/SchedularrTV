using System.Runtime;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace SchedularrTV.Service.Hosting;

/// <summary>
/// Hands memory back to the system once the app goes quiet. A schedule build, a library re-read or an hour of browsing
/// the editor can push the heap to hundreds of megabytes; the GC keeps that committed for the next burst, which is
/// right for a busy server and wrong for one that spends most of the day idle in the background.
/// </summary>
/// <remarks>
/// Every <see cref="CheckEvery"/>, if no web page is open and enough has been allocated since the
/// last trim to be worth it, one full compacting collection runs (large-object heap included) and the freed memory is
/// decommitted. It never runs while someone's using the editor, so the pause is never felt.
/// </remarks>
public sealed class IdleMemoryTrimmer(OpenCircuits circuits, TimeProvider clock, ILogger<IdleMemoryTrimmer> logger) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(3);

    /// <summary>Less than this allocated since the last trim isn't worth a full collection.</summary>
    private const long WorthTrimmingBytes = 128L * 1024 * 1024;

    private long _allocatedAtLastTrim;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckEvery, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                TrimIfIdle();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void TrimIfIdle()
    {
        // Background work (a promo render, a live channel's helper) only pauses for a moment; a page open in the editor
        // would feel it, so that's the one thing that waits.
        if (circuits.Count > 0)
        {
            return;
        }

        long allocated = GC.GetTotalAllocatedBytes();
        if (allocated - _allocatedAtLastTrim < WorthTrimmingBytes)
        {
            return;
        }

        long before = Environment.WorkingSet;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Native memory held by finalizable wrappers (decoded pictures, SkiaSharp surfaces) goes on the second pass.
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        _allocatedAtLastTrim = GC.GetTotalAllocatedBytes();

        logger.LogDebug("Idle: trimmed memory from {Before:N0} MB to {After:N0} MB.",
            before / (1024 * 1024), Environment.WorkingSet / (1024 * 1024));
    }
}

/// <summary>Counts the web UI's open circuits (browser tabs), so background housekeeping can tell when nobody's looking.</summary>
public sealed class OpenCircuits : CircuitHandler
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _count);
        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        Interlocked.Decrement(ref _count);
        return Task.CompletedTask;
    }
}
