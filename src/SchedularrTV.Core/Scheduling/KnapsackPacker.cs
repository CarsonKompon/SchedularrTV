using System.Numerics;
using SchedularrTV.Core.Media;

namespace SchedularrTV.Core.Scheduling;

/// <summary>One scheduled slot produced by the packer.</summary>
/// <param name="Duration">Slot length. Shorter than the item's runtime when <paramref name="Trimmed"/> is set.</param>
/// <param name="StopBeforeEnd">Play until the boundary and stop, rather than hard-cutting the asset.</param>
public sealed record PackedItem(MediaItem Item, TimeSpan Duration, bool Trimmed, bool StopBeforeEnd, bool IsFiller);

public sealed record PackResult(IReadOnlyList<PackedItem> Items, TimeSpan Filled, TimeSpan Residual);

/// <summary>Tier 3 behaviour for <see cref="KnapsackPacker.Pack"/>.</summary>
public sealed record FillerPackOptions
{
    public bool Trimmable { get; init; } = true;

    public bool StopBeforeEnd { get; init; }

    /// <summary>Residuals shorter than this are left as padding instead of a barely visible filler.</summary>
    public TimeSpan MinTrimmedDuration { get; init; } = TimeSpan.Zero;

    /// <summary>Clips may be used again once each has had a turn, so a long gap is filled by going round them.</summary>
    public bool Loop { get; init; }
}

/// <summary>
/// Two-pass micro-fill (spec 3.1 pass 2).
/// <para>
/// Pass A packs strict-fit commercials with a subset-sum DP. Durations are quantised into buckets so
/// the DP stays bounded, and item weights round <em>up</em> so a commercial is never selected unless
/// its full runtime fits — commercials are guaranteed-playback assets and must never be cut off.
/// </para>
/// <para>
/// Pass B closes whatever remains with filler, which carries no such guarantee and may be trimmed to
/// land exactly on the boundary. This is what eliminates the residual dead air the DP cannot avoid.
/// </para>
/// </summary>
public static class KnapsackPacker
{
    private const int MaxBuckets = 40_000;
    private const int MaxCandidates = 256;
    private const int MaxFillerIterations = 32;
    private const int MaxLoopIterations = 1_000;

    public static PackResult Pack(
        IReadOnlyList<MediaItem> commercials,
        TimeSpan target,
        TimeSpan granularity,
        int maxRepeatsPerItem = 1,
        IReadOnlyList<MediaItem>? filler = null,
        FillerPackOptions? fillerOptions = null)
    {
        if (target <= TimeSpan.Zero)
        {
            return new PackResult([], TimeSpan.Zero, TimeSpan.Zero);
        }

        List<PackedItem> chosen = [];
        TimeSpan filled = PackCommercials(commercials, target, granularity, maxRepeatsPerItem, chosen);
        TimeSpan residual = target - filled;

        if (residual > TimeSpan.Zero && filler is { Count: > 0 })
        {
            filled += PackFiller(filler, residual, fillerOptions ?? new FillerPackOptions(), chosen);
        }

        return new PackResult(chosen, filled, target - filled);
    }

    private static TimeSpan PackCommercials(
        IReadOnlyList<MediaItem> candidates,
        TimeSpan target,
        TimeSpan granularity,
        int maxRepeatsPerItem,
        List<PackedItem> chosen)
    {
        if (candidates.Count == 0)
        {
            return TimeSpan.Zero;
        }

        long bucketTicks = Math.Max(granularity.Ticks, TimeSpan.TicksPerMillisecond);
        long totalBuckets = target.Ticks / bucketTicks;

        if (totalBuckets > MaxBuckets)
        {
            // Coarsen rather than refuse; a 6-hour gap does not need millisecond buckets.
            bucketTicks = (target.Ticks / MaxBuckets) + 1;
            totalBuckets = target.Ticks / bucketTicks;
        }

        if (totalBuckets <= 0)
        {
            return TimeSpan.Zero;
        }

        int capacity = (int)totalBuckets;

        // Expand to instances so "the same bumper twice" is expressible while keeping a 0/1 DP.
        Span<int> instances = stackalloc int[MaxCandidates];
        Span<int> weights = stackalloc int[MaxCandidates];
        int count = 0;
        int divisor = 0;
        int totalWeight = 0;
        for (int i = 0; i < candidates.Count && count < MaxCandidates; i++)
        {
            MediaItem candidate = candidates[i];
            if (candidate.Duration <= TimeSpan.Zero || candidate.Duration > target)
            {
                continue;
            }

            int weight = (int)Math.Max(1, (candidate.Duration.Ticks + bucketTicks - 1) / bucketTicks);
            if (divisor != 1) divisor = GreatestCommonDivisor(divisor, weight);
            for (int r = 0; r < Math.Max(1, maxRepeatsPerItem) && count < MaxCandidates; r++)
            {
                instances[count] = i;
                weights[count++] = weight;
                totalWeight += weight;
            }
        }

        if (count == 0)
        {
            return TimeSpan.Zero;
        }

        // Only multiples of this divisor are reachable. Compress after rounding the weights
        // so fractional runtimes retain exactly the same fit and candidate tie-breaking.
        capacity = Math.Min(capacity, totalWeight) / divisor;
        // One bit per reachable sum. Only the first instance to reach a sum is recorded;
        // its weight also tells us the previous sum. MaxCandidates fits in byte indices.
        int lastWord = capacity / 64;
        Span<ulong> reachable = stackalloc ulong[lastWord + 1];
        reachable.Clear();
        reachable[0] = 1;
        ulong lastMask = ulong.MaxValue >> (63 - capacity % 64);
        Span<byte> choice = capacity < 2048 ? stackalloc byte[capacity + 1] : new byte[capacity + 1];

        int reachableLimit = 0;
        for (int i = 0; i < count; i++)
        {
            int w = weights[i] /= divisor;
            if (w > capacity)
            {
                continue;
            }

            reachableLimit = Math.Min(capacity, reachableLimit + w);
            // Shift the old sums by w, high words first so each instance is used at most once.
            int wordShift = w / 64;
            int bits = w % 64;
            for (int word = reachableLimit / 64; word >= wordShift; word--)
            {
                int source = word - wordShift;
                ulong shifted = reachable[source] << bits;
                if (bits != 0 && source > 0) shifted |= reachable[source - 1] >> (64 - bits);
                if (word == lastWord) shifted &= lastMask;
                ulong added = shifted & ~reachable[word];
                reachable[word] |= shifted;
                while (added != 0)
                {
                    choice[word * 64 + BitOperations.TrailingZeroCount(added)] = (byte)i;
                    added &= added - 1;
                }
            }

            // First-discovered choices never change, so later candidates cannot improve this fit.
            if ((reachable[lastWord] & (1UL << (capacity % 64))) != 0) break;
        }

        while (reachable[lastWord] == 0) lastWord--;
        int best = lastWord * 64 + BitOperations.Log2(reachable[lastWord]);
        TimeSpan filled = TimeSpan.Zero;
        for (int b = best; b > 0; b -= weights[choice[b]])
        {
            MediaItem item = candidates[instances[choice[b]]];
            chosen.Add(new PackedItem(item, item.Duration, Trimmed: false, StopBeforeEnd: false, IsFiller: false));
            filled += item.Duration;
        }

        chosen.Reverse();
        return filled;
    }

    private static int GreatestCommonDivisor(int left, int right)
    {
        while (right != 0)
        {
            (left, right) = (right, left % right);
        }
        return left;
    }

    private static TimeSpan PackFiller(
        IReadOnlyList<MediaItem> candidates,
        TimeSpan residual,
        FillerPackOptions options,
        List<PackedItem> chosen)
    {
        List<MediaItem> pool = candidates.Where(c => c.Duration > TimeSpan.Zero).ToList();
        TimeSpan remaining = residual;
        TimeSpan filled = TimeSpan.Zero;
        Dictionary<string, int> uses = new(StringComparer.Ordinal);
        int iterations = options.Loop ? MaxLoopIterations : MaxFillerIterations;

        for (int iteration = 0; iteration < iterations && remaining > TimeSpan.Zero && pool.Count > 0; iteration++)
        {
            MediaItem? exact = pool.FirstOrDefault(c => c.Duration == remaining);
            if (exact is not null)
            {
                chosen.Add(new PackedItem(exact, remaining, Trimmed: false, StopBeforeEnd: false, IsFiller: true));
                return filled + remaining;
            }

            // Trim the shortest item that overshoots, so the least content is lost.
            MediaItem? trimmable = remaining >= options.MinTrimmedDuration
                ? pool.Where(c => c.Duration > remaining && (c.Trimmable ?? options.Trimmable))
                    .OrderBy(c => c.Duration)
                    .FirstOrDefault()
                : null;

            if (trimmable is not null)
            {
                chosen.Add(new PackedItem(
                    trimmable,
                    remaining,
                    Trimmed: true,
                    StopBeforeEnd: trimmable.StopBeforeEnd ?? options.StopBeforeEnd,
                    IsFiller: true));

                return filled + remaining;
            }

            // Nothing can close the gap outright; take the longest item that fits and try again.
            // Looping goes round the clips in turn (least used first) rather than repeating the longest.
            MediaItem? fit = pool.Where(c => c.Duration <= remaining)
                .OrderBy(c => options.Loop ? uses.GetValueOrDefault(c.Id) : 0)
                .ThenByDescending(c => c.Duration)
                .FirstOrDefault();
            if (fit is null)
            {
                break;
            }

            chosen.Add(new PackedItem(fit, fit.Duration, Trimmed: false, StopBeforeEnd: false, IsFiller: true));
            filled += fit.Duration;
            remaining -= fit.Duration;
            if (options.Loop)
            {
                uses[fit.Id] = uses.GetValueOrDefault(fit.Id) + 1;
            }
            else
            {
                pool.Remove(fit);
            }
        }

        return filled;
    }
}
