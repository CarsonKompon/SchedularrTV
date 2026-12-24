using Microsoft.Extensions.Hosting;
using SchedularrTV.Core.Publishing;
using SchedularrTV.Core.Query;
using SchedularrTV.Plugins.Performance;

namespace SchedularrTV.AutoChapters;

/// <summary>One programme waiting to be analysed.</summary>
public sealed record ScanRequest(string Path, string Title, TimeSpan Duration, DateTimeOffset? AirsAt = null)
{
    /// <summary>The channels (by number) it's about to air on, so ones someone is watching go first.</summary>
    public HashSet<int> Channels { get => field ??= []; init; }
}

/// <summary>
/// Analyses programmes in the background, one (or a few) at a time: those in the schedule first, soonest first,
/// then, when switched on, the rest of the library.
/// </summary>
public sealed class ChapterScanner(
    ChapterStore store,
    AutoChaptersSettings settings,
    IServiceProvider services,
    ILogger<ChapterScanner> logger) : BackgroundService
{
    private readonly Lock _gate = new();
    private readonly List<ScanRequest> _soon = [];
    private readonly Dictionary<string, ScanRequest> _soonByPath = new(StringComparer.Ordinal);
    private readonly Queue<ScanRequest> _later = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    private readonly List<ScanRequest> _working = [];
    private readonly SemaphoreSlim _work = new(0);
    private DateTimeOffset _libraryScannedAt = DateTimeOffset.MinValue;
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private const string Unreachable = "The file isn't reachable from this computer (check ErsatzTV's path mappings in settings.json).";

    // A restart can bring new path mappings or a newly mounted share. Retry old access
    // failures once in the worker, without touching the NAS on the scheduling thread.
    private bool NeedsAnalysis(MediaItem item) => ChapterEnricher.Wants(item) && store.Find(item.Path) switch
    {
        null => true,
        { Error: Unreachable } record => record.AnalysedAt < _started,
        _ => false
    };

    /// <summary>Raised when the queue or what's being analysed changes, for the status page.</summary>
    public event Action? Changed;

    public string? LastError { get; private set; }

    public bool ScanningLibrary { get; private set; }

    /// <summary>
    /// Waiting because someone is watching a channel this work isn't for; it resumes once they stop (or for their
    /// channel's programmes straight away).
    /// </summary>
    public bool PausedForViewers { get; private set; }

    private static readonly TimeSpan PauseRecheck = TimeSpan.FromSeconds(30);

    public (int Soon, int Later) Queued
    {
        get
        {
            lock (_gate)
            {
                return (_soon.Count, _later.Count);
            }
        }
    }

    public IReadOnlyList<string> Working
    {
        get
        {
            lock (_gate)
            {
                return [.. _working.Select(request => request.Title)];
            }
        }
    }

    /// <summary>
    /// Programmes about to air go first, in airing order (those on a channel someone is watching ahead of the rest);
    /// anything already analysed is skipped.
    /// </summary>
    public void QueueSoon(IEnumerable<(MediaItem Item, DateTimeOffset AirsAt)> upcoming, int? channelNumber = null)
    {
        int added = 0;
        bool reschedule = false;
        lock (_gate)
        {
            foreach ((MediaItem item, DateTimeOffset airsAt) in upcoming)
            {
                if (!NeedsAnalysis(item))
                {
                    continue;
                }

                if (_queued.Add(item.Path!))
                {
                    var request = new ScanRequest(item.Path!, Name(item), item.Duration, airsAt);
                    if (channelNumber is { } number)
                    {
                        request.Channels.Add(number);
                    }

                    _soon.Add(request);
                    _soonByPath.Add(request.Path, request);
                    added++;
                }
                else if (channelNumber is { } number && _soonByPath.TryGetValue(item.Path!, out var waiting))
                {
                    // Already waiting for another channel: note this channel too, and the sooner airing.
                    waiting.Channels.Add(number);
                    if (waiting.AirsAt is null || airsAt < waiting.AirsAt)
                    {
                        _soonByPath[waiting.Path] = waiting with { AirsAt = airsAt };
                        reschedule = true;
                    }
                }
            }

            // Every channel publishes separately, so keep the whole list in airing order.
            if (reschedule)
            {
                for (int i = 0; i < _soon.Count; i++) _soon[i] = _soonByPath[_soon[i].Path];
            }
            if (added > 0 || reschedule)
                _soon.Sort((left, right) => Nullable.Compare(left.AirsAt, right.AirsAt));
        }

        Signal(added);
    }

    /// <summary>Every episode and movie in the library without chapters, after anything airing soon.</summary>
    public async Task<int> QueueLibraryAsync(CancellationToken cancellationToken)
    {
        ScanningLibrary = true;
        Changed?.Invoke();
        try
        {
            IMediaLibrary library = services.GetRequiredService<IMediaLibrary>();
            IReadOnlyList<MediaItem> items = await library.SearchAsync(QueryParser.Parse("kind == 'Episode' OR kind == 'Movie'"), cancellationToken)
                .ConfigureAwait(false);
            int added = 0;
            lock (_gate)
            {
                foreach (MediaItem item in items.OrderBy(item => item.SortKey, StringComparer.Ordinal))
                {
                    if (NeedsAnalysis(item) && _queued.Add(item.Path!))
                    {
                        _later.Enqueue(new ScanRequest(item.Path!, Name(item), item.Duration));
                        added++;
                    }
                }
            }

            _libraryScannedAt = DateTimeOffset.UtcNow;
            logger.LogInformation("Auto Chapters: {Count} programme(s) in the library to analyse.", added);
            Signal(added);
            return added;
        }
        finally
        {
            ScanningLibrary = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Forgets what's waiting (what's being analysed now finishes).</summary>
    public void ClearQueue()
    {
        lock (_gate)
        {
            _soon.Clear();
            _soonByPath.Clear();
            _later.Clear();
            _queued.Clear();
            foreach (var request in _working) _queued.Add(request.Path);
        }

        Changed?.Invoke();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task[] workers = [.. Enumerable.Range(0, settings.Concurrency).Select(_ => WorkAsync(stoppingToken))];

        // The whole library, when that's switched on: now (after a moment to start up) and every few hours for anything new.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (settings.ScanLibrary && DateTimeOffset.UtcNow - _libraryScannedAt > TimeSpan.FromHours(6))
                {
                    try
                    {
                        await QueueLibraryAsync(stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Auto Chapters couldn't read the library.");
                    }
                }

                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _work.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Asked as each one's picked, so tuning in moves a channel's programmes up straight away.
            IChannelViewers? viewers = services.GetService<IChannelViewers>();

            // While someone is tuned in, only work for the channels they're watching goes ahead; the rest (programmes
            // for other channels, the library backlog) waits, so ErsatzTV's live encodes have the processor to themselves.
            bool yieldToViewers = viewers?.TunedIn() is { Count: > 0 };
            ScanRequest? next = null;
            bool waiting;
            lock (_gate)
            {
                if (_soon.Count > 0)
                {
                    Dictionary<int, bool> watched = [];
                    bool IsWatched(int number) => watched.TryGetValue(number, out bool known) ? known : watched[number] = viewers!.IsWatched(number) == true;
                    int pick = viewers is null ? -1 : _soon.FindIndex(request => request.Channels.Any(IsWatched));
                    if (pick < 0 && yieldToViewers)
                    {
                        // Programmes queued without a channel can't be told apart, so they aren't held back.
                        pick = _soon.FindIndex(request => request.Channels.Count == 0);
                    }
                    else if (pick < 0)
                    {
                        pick = 0;
                    }

                    if (pick >= 0)
                    {
                        next = _soon[pick];
                        _soonByPath.Remove(next.Path);
                        _soon.RemoveAt(pick);
                    }
                }

                if (next is null && !yieldToViewers)
                {
                    _later.TryDequeue(out next);
                }

                if (next is not null)
                {
                    _working.Add(next);
                }

                waiting = next is null && yieldToViewers && (_soon.Count > 0 || _later.Count > 0);
            }

            if (PausedForViewers != waiting)
            {
                PausedForViewers = waiting;
                Changed?.Invoke();
            }

            if (next is null)
            {
                if (waiting)
                {
                    // Put the turn back and look again shortly; the viewer may have gone by then.
                    _work.Release();
                    try
                    {
                        await Task.Delay(PauseRecheck, stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }

                continue;
            }

            Changed?.Invoke();
            try
            {
                await AnalyseAsync(next, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                lock (_gate)
                {
                    _working.Remove(next);
                    _queued.Remove(next.Path);
                }

                Changed?.Invoke();
            }
        }
    }

    private async Task AnalyseAsync(ScanRequest request, CancellationToken cancellationToken)
    {
        var record = new ChapterRecord { Path = request.Path, Title = request.Title, AnalysedAt = DateTimeOffset.UtcNow };
        string? file = settings.LocalPath(request.Path);
        if (file is null)
        {
            record.Error = Unreachable;
            store.Save(record);
            return;
        }

        var info = new FileInfo(file);
        record.Size = info.Length;
        record.Modified = info.LastWriteTimeUtc;
        if (store.Find(request.Path) is { Error: null } done && done.Size == record.Size && done.Modified == record.Modified)
        {
            return;
        }

        DateTimeOffset started = DateTimeOffset.UtcNow;
        using WorkScope work = Work.Begin("Auto Chapters", "Chapter detection", request.Title);
        try
        {
            DetectionOptions options = settings.Detection;
            Detection found;
            try
            {
                found = await BlackDetector.AnalyseAsync(settings.Ffmpeg, file, request.Duration, options, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException) when (options.RequireSilence)
            {
                // Some files (or ffmpeg builds) can't take the sound filter, a file with no sound especially:
                // go by the picture alone.
                found = await BlackDetector.AnalyseAsync(settings.Ffmpeg, file, request.Duration, options with { RequireSilence = false }, cancellationToken)
                    .ConfigureAwait(false);
            }
            record.Markers = [.. found.Markers.Select(marker => Math.Round(marker.TotalSeconds, 3))];
            record.Seconds = Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 1);
            logger.LogInformation("Auto Chapters: {Title} has {Count} break point(s) ({Seconds:0}s to analyse).",
                request.Title, record.Markers.Count, record.Seconds);
            LastError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            record.Error = ex.Message;
            record.ErrorDetail = (ex as AnalysisException)?.Detail;
            LastError = $"{request.Title}: {ex.Message}";
            logger.LogWarning("Auto Chapters couldn't analyse {Title}: {Message} {Detail}", request.Title, ex.Message, record.ErrorDetail);
        }

        store.Save(record);
    }

    private void Signal(int added)
    {
        if (added > 0)
        {
            _work.Release(added);
            Changed?.Invoke();
        }
    }

    private static string Name(MediaItem item) =>
        item.SeriesName is { Length: > 0 } series
            ? $"{series} S{item.SeasonNumber ?? 0:00}E{item.EpisodeNumber ?? 0:00} {item.Title}".Trim()
            : item.Title;

    public override void Dispose()
    {
        _work.Dispose();
        base.Dispose();
    }
}
