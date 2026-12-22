using System.Collections.Concurrent;
using System.Text.Json;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;
using SchedularrTV.Core.Publishing;
using SchedularrTV.Core.Scheduling;
using SchedularrTV.Plugins.Playout;

namespace SchedularrTV.Service;

/// <summary>Why a channel's last build failed, so the UI can say so and offer a retry.</summary>
public sealed record ChannelBuildFailure(string ChannelId, string ChannelName, string Message, DateTimeOffset At);

/// <summary>
/// A plugin's part of building or publishing that failed and was skipped, so the schedules still went out without it.
/// <see cref="ChannelId"/> is the channel it failed on, or null when it failed for every channel at once.
/// </summary>
/// <param name="Plugin">The plugin's name, as the Plugins page shows it.</param>
/// <param name="Stage">What it was doing, e.g. "finishing the schedules".</param>
/// <param name="Outdated">
/// It looks built for another version of the app (a method or type it uses isn't there any more): installing this
/// release's plugins fixes it.
/// </param>
public sealed record PluginFault(string Plugin, string Stage, string? ChannelId, string? ChannelName, string Message, bool Outdated, DateTimeOffset At);

public sealed record ScheduleRebuildProgress(int CompletedChannels, int TotalChannels, string? ChannelName, string Stage, int ChannelPercent)
{
    public double Percent => TotalChannels == 0 ? 0 : Math.Clamp((CompletedChannels + ChannelPercent / 100.0) / TotalChannels * 100, 0, 100);
}

/// <summary>
/// Coordinates schedule builds and publication, and caches the most recent result so the API can
/// serve the exact playout that was handed to ErsatzTV rather than rebuilding on every request.
/// </summary>
public sealed class ScheduleCoordinator(
    SchedulerConfigProvider configProvider,
    ScheduleBuilder builder,
    IMediaLibrary library,
    IEnumerable<IPlayoutPublisher> publishers,
    ILogger<ScheduleCoordinator> logger,
    ILoggerFactory loggerFactory,
    TimeProvider timeProvider,
    IEnumerable<IScheduleFinisher>? finishers = null,
    IEnumerable<IPlayoutProcessor>? processors = null,
    IEnumerable<IExternalChannelSource>? externalSources = null,
    Plugins.PluginRegistry? plugins = null)
{
    // Read on each use, not kept from the constructor: the lists leave out plugins switched off while running.
    private IReadOnlyList<IScheduleFinisher> _finishers => [.. finishers ?? []];

    private const string FinishingStage = "finishing the schedules";
    private const string PublishingStage = "preparing the playout";

    // Plugin parts that failed, by what failed where (plugin part, and the channel for per-channel ones).
    private readonly ConcurrentDictionary<string, PluginFault> _pluginFaults = new(StringComparer.Ordinal);

    /// <summary>
    /// Plugin parts whose last run failed and was skipped (the schedules went out without them), newest first. A part
    /// that works again drops off.
    /// </summary>
    public IReadOnlyList<PluginFault> PluginFaults => [.. _pluginFaults.Values.OrderByDescending(fault => fault.At)];

    /// <summary>The plugin faults that hit this channel: its own, and those that hit every channel.</summary>
    public IReadOnlyList<PluginFault> PluginFaultsFor(string channelId) =>
        [.. PluginFaults.Where(fault => fault.ChannelId is null || string.Equals(fault.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))];

    // Each finisher sees the previous one's result; unchanged schedules keep their identity throughout. One that fails
    // (a plugin built for another version of the app, say) is skipped, so every channel still gets its schedule.
    private IReadOnlyList<ChannelSchedule> Finish(SchedulerConfig config, IReadOnlyList<ChannelSchedule> schedules,
        DateTimeOffset now, bool refreshOnly = false)
    {
        var sourceIds = config.Channels.Where(c => c.Disabled != true && c.MirrorOf is null)
            .Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = schedules.Where(s => sourceIds.Contains(s.ChannelId)).ToArray();
        IReadOnlyList<ChannelSchedule> current = sources;
        foreach (IScheduleFinisher finisher in _finishers)
        {
            try
            {
                current = finisher.Prepare(config, current, now) ?? current;
                ClearFault(finisher, FinishingStage, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "{Plugin} failed while {Stage}; the schedules went out without it.", PluginName(finisher), FinishingStage);
                ReportFault(finisher, FinishingStage, null, null, ex, now);
            }
        }

        // A render notification with no new files must not recreate mirrors and trigger a republish.
        if (refreshOnly && current.SequenceEqual(sources, ReferenceEqualityComparer.Instance))
            return schedules;
        return MirrorChannels.Expand(config, current);
    }

    /// <summary>The plugin a part comes from, by name; the part's own type for one built into the app.</summary>
    private string PluginName(object part) =>
        plugins?.OwnerOf(part.GetType())?.Manifest.Name is { Length: > 0 } name ? name : part.GetType().Name;

    private static string FaultKey(object part, string stage, string? channelId) => $"{part.GetType().FullName}|{stage}|{channelId}";

    private void ReportFault(object part, string stage, string? channelId, string? channelName, Exception ex, DateTimeOffset at)
    {
        Exception root = ex is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : ex;
        // What a plugin built against an older (or newer) app hits: something it calls isn't there any more.
        bool outdated = root is MissingMethodException or MissingFieldException or MissingMemberException or TypeLoadException
            or BadImageFormatException or FileLoadException
            || (root is FileNotFoundException && root.Message.Contains("assembly", StringComparison.OrdinalIgnoreCase));
        string key = FaultKey(part, stage, channelId);
        bool added = !_pluginFaults.ContainsKey(key);
        _pluginFaults[key] = new PluginFault(PluginName(part), stage, channelId, channelName, root.Message, outdated, at);
        if (added)
        {
            _buildLog.Failure($"Plugin {part.GetType().Name} while {stage}", ex);
            StateChanged?.Invoke();
        }
    }

    private void ClearFault(object part, string stage, string? channelId)
    {
        if (_pluginFaults.TryRemove(FaultKey(part, stage, channelId), out _))
        {
            StateChanged?.Invoke();
        }
    }

    private IReadOnlyList<IPlayoutProcessor> _processors =>
        [.. (processors ?? []).OrderBy(processor => processor.Order).ThenBy(processor => processor.Name, StringComparer.Ordinal)];

    private readonly SemaphoreSlim _buildLock = new(1, 1);

    // Builds run for minutes; renders landing meanwhile must still reach the playout before they air,
    // so only replacing and publishing the latest schedules is serialised against them.
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ChannelBuildFailure> _failures = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ChannelSchedule> _latest = [];
    private Dictionary<string, string> _builtInputs = new(StringComparer.OrdinalIgnoreCase);
    private int _building;
    private readonly ScheduleBuildLog _buildLog = new(timeProvider);
    public string BuildLogSnapshot() => _buildLog.Snapshot();
    private ScheduleRebuildProgress? _progress;

    public ScheduleRebuildProgress? Progress => Volatile.Read(ref _progress);

    private void ReportProgress(ScheduleRebuildProgress? progress)
    {
        Volatile.Write(ref _progress, progress);
        StateChanged?.Invoke();
    }

    /// <summary>
    /// How many channels are planned at once: one core is left for the web UI and ErsatzTV, and a few at a time is
    /// plenty (more mostly waits on memory).
    /// </summary>
    private static int BuildParallelism => Math.Clamp(Environment.ProcessorCount - 1, 1, 6);

    /// <summary>Progress over the channels being planned side by side: those done, plus how far each running one has got.</summary>
    private sealed class ParallelProgress(int total, Action<ScheduleRebuildProgress?> report)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, (string Stage, int Percent)> _running = new(StringComparer.Ordinal);
        private int _completed;
        private string? _latest;

        public void Start(string channel) => Set(() => { _running[channel] = ("Preparing channel", 0); _latest = channel; });

        public void Update(string channel, string stage, int percent) => Set(() => { _running[channel] = (stage, Math.Clamp(percent, 0, 100)); _latest = channel; });

        public void Finish(string channel) => Set(() => { _running.Remove(channel); _completed++; });

        // Reported under the lock, so a slower thread can't put back an older (lower) figure after a newer one.
        private void Set(Action change)
        {
            lock (_gate)
            {
                change();
                string? name = _latest is not null && _running.ContainsKey(_latest) ? _latest : _running.Keys.FirstOrDefault();
                string? label = name is null ? null : _running.Count > 1 ? $"{name} +{_running.Count - 1} more" : name;
                string stage = name is null ? "Channel complete" : _running[name].Stage;
                report(new ScheduleRebuildProgress(_completed, total, label, stage, _running.Values.Sum(value => value.Percent)));
            }
        }
    }

    /// <summary>Raised when a build starts or finishes, so a UI can follow along.</summary>
    public event Action? StateChanged;

    /// <summary>True while any build is in flight, including one waiting its turn behind another.</summary>
    public bool IsBuilding => Volatile.Read(ref _building) > 0;

    public DateTimeOffset? LastBuiltAt { get; private set; }

    public IReadOnlyList<ChannelSchedule> Latest => _latest;

    private IReadOnlyList<ExternalChannel> _external = [];

    /// <summary>The plugins' whole channels (IPTV and the like) as last published, for the Channels page and dashboard.</summary>
    public IReadOnlyList<ExternalChannel> External => _external;

    /// <summary>Includes disabled feeds so the Channels page can turn them back on.</summary>
    public IReadOnlyList<ExternalChannel> OfferedExternal { get; private set; } = [];

    /// <summary>Channels whose last build failed, keyed by channel id.</summary>
    public IReadOnlyDictionary<string, ChannelBuildFailure> Failures => _failures;

    /// <summary>
    /// Rebuilds a single channel, leaving every other channel's plan alone. Used to retry a channel
    /// that failed once whatever broke it has been fixed.
    /// </summary>
    /// <param name="prepare">
    /// Runs once no other build is running, before this one starts: for changing the channel's saved playback state
    /// (a drop show's reset, say) without a build in progress writing over it.
    /// </param>
    public async Task<ChannelBuildFailure?> RebuildChannelAsync(string channelId, CancellationToken cancellationToken,
        Func<CancellationToken, Task>? prepare = null)
    {
        Interlocked.Increment(ref _building);
        StateChanged?.Invoke();

        bool lockTaken = false;
        try
        {
            await _buildLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockTaken = true;
            SchedulerConfig config = configProvider.Current;

            ChannelConfig? channel = config.Channels
                .FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));

            if (channel is null)
            {
                return new ChannelBuildFailure(channelId, channelId, "No such channel.", timeProvider.GetUtcNow());
            }

            if (!config.IsActive(channel) || channel.MirrorOf is not null)
                return new ChannelBuildFailure(channelId, channel.Name, "Rebuild an enabled source channel.", timeProvider.GetUtcNow());
            if (prepare is not null)
                await prepare(cancellationToken).ConfigureAwait(false);

            DateTimeOffset now = timeProvider.GetUtcNow();
            string inputs = BuildInputs(config, channel);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            _buildLog.Write($"Rebuilding channel #{channel.Number}");

            ReportProgress(new ScheduleRebuildProgress(0, 1, channel.Name, "Preparing channel", 0));

            try
            {
                ChannelSchedule rebuilt = await BuildChannelAsync(config, channel, now, replan: true, cancellationToken,
                        progress => ReportProgress(new ScheduleRebuildProgress(0, 1, channel.Name, progress.Stage, progress.Percent)))
                    .ConfigureAwait(false);
                _buildLog.Channel(channel, rebuilt, System.Diagnostics.Stopwatch.GetElapsedTime(started));

                await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    ChannelSchedule[] updated =
                    [
                        .. _latest.Where(s => !string.Equals(s.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase)),
                        rebuilt
                    ];
                    _latest = Finish(config, updated, now);

                    _failures.TryRemove(channel.Id, out _);
                    _builtInputs[channel.Id] = inputs;
                    LastBuiltAt = now;

                    ReportProgress(new ScheduleRebuildProgress(1, 1, null, "Publishing", 0));
                    await PublishAsync(_latest, cancellationToken).ConfigureAwait(false);
                    _buildLog.Write($"Rebuild complete for #{channel.Number}");
                }
                finally
                {
                    _publishLock.Release();
                }

                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Channel {ChannelId} failed to rebuild: {Message}", channel.Id, ex.Message);
                _buildLog.Failure($"Rebuild #{channel.Number}", ex);

                var failure = new ChannelBuildFailure(channel.Id, channel.Name, Describe(ex), now);
                _failures[channel.Id] = failure;
                return failure;
            }
        }
        finally
        {
            if (lockTaken)
            {
                ReportProgress(null);
                _buildLock.Release();
            }
            Interlocked.Decrement(ref _building);
            StateChanged?.Invoke();
        }
    }

    // Inner exceptions carry the useful part; the outer one is usually just "an error occurred".
    private static string Describe(Exception ex) =>
        ex.InnerException is { } inner ? $"{ex.Message} ({inner.Message})" : ex.Message;

    /// <summary>Coalesce dashboard clicks across sessions, even when automatic builds are disabled.</summary>
    public async Task RefreshAsync()
    {
        if (Interlocked.CompareExchange(ref _building, 1, 0) != 0) return;
        try
        {
            StateChanged?.Invoke();
            if (!configProvider.Validation.IsValid)
            {
                _buildLog.Write($"ERROR Refresh blocked: {configProvider.Validation.Errors.Count} configuration error(s)");
                throw new InvalidOperationException("Fix the schedule configuration errors before refreshing.");
            }
            await Task.Run(() => BuildAsync(true, true, CancellationToken.None, false)).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _building);
            StateChanged?.Invoke();
        }
    }

    /// <param name="replan">
    /// Discards the future half of the previous plan and schedules it again. Off, only the stretch
    /// past the old horizon is added, which is what keeps a published guide from being rewritten.
    /// </param>
    public async Task<IReadOnlyList<ChannelSchedule>> RebuildAsync(
        bool publish,
        bool replan,
        CancellationToken cancellationToken,
        bool onlyChanged = false)
    {
        // Counted rather than a bool: builds queue on the lock, and the first to finish must not
        // report the whole run as complete.
        Interlocked.Increment(ref _building);
        StateChanged?.Invoke();

        try
        {
            return await BuildAsync(publish, replan, cancellationToken, onlyChanged).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _building);
            StateChanged?.Invoke();
        }
    }

    private async Task<IReadOnlyList<ChannelSchedule>> BuildAsync(
        bool publish,
        bool replan,
        CancellationToken cancellationToken,
        bool onlyChanged)
    {
        await _buildLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SchedulerConfig config = configProvider.Current;
            ConfigValidationResult validation = configProvider.Validation;

            if (!validation.IsValid)
            {
                logger.LogError("Refusing to build: configuration is invalid ({Count} error(s)).", validation.Errors.Count);
                _buildLog.Write($"ERROR Build blocked: {validation.Errors.Count} configuration error(s)");
                return _latest;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            List<ChannelSchedule> schedules = [];
            var previousById = _latest.ToDictionary(schedule => schedule.ChannelId, StringComparer.OrdinalIgnoreCase);
            var active = config.Channels.Where(config.IsActive).ToArray();
            var inputs = active.ToDictionary(channel => channel.Id, channel => BuildInputs(config, channel), StringComparer.OrdinalIgnoreCase);
            var affected = active.Where(channel => !onlyChanged
                || !previousById.TryGetValue(channel.Id, out ChannelSchedule? previous) || previous.End <= now
                || _failures.ContainsKey(channel.Id)
                || !_builtInputs.TryGetValue(channel.Id, out string? built) || built != inputs[channel.Id])
                .Select(channel => channel.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A new or advanced mirror can need more future programming from an unchanged
            // source. Extend its published plan without replacing the existing entries.
            var extend = active.Where(c => affected.Contains(c.Id) && c.MirrorOf is not null && c.MirrorDelay < TimeSpan.Zero)
                .Select(c => c.MirrorOf!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            extend.ExceptWith(affected);
            affected.UnionWith(extend);
            var builtInputs = new Dictionary<string, string>(_builtInputs, StringComparer.OrdinalIgnoreCase);
            bool lineupChanged = !previousById.Keys.SequenceEqual(inputs.Keys, StringComparer.OrdinalIgnoreCase);
            string pluginInputs = PluginInputs(config);
            if (onlyChanged && LastBuiltAt is not null && affected.Count == 0 && !lineupChanged)
            {
                // Plugin sections only change what processors send to the outputs, so they republish without replanning.
                if (publish && pluginInputs != _pluginInputs)
                {
                    await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        _pluginInputs = pluginInputs;
                        logger.LogInformation("Plugin settings changed; republishing without rebuilding.");
                        _buildLog.Write("Plugin settings changed; republishing existing schedules");
                        await PublishAsync(_latest, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _publishLock.Release();
                    }

                    return _latest;
                }

                logger.LogInformation("Schedule inputs unchanged; skipping rebuild and publication.");
                return _latest;
            }

            _pluginInputs = pluginInputs;
            long buildStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            string mode = onlyChanged ? "Changes" : replan ? "Full" : "Top-up";
            _buildLog.Write($"{mode} build | active={active.Length} affected={affected.Count} inactive={config.Channels.Count - active.Length} " +
                $"horizon={config.Settings.Horizon:g} publish={publish}");

            // Channels are planned side by side: each keeps its own playback state (every key starts with its id), so
            // none waits on another. The results keep the lineup's order whatever order they finish in.
            var slots = new ChannelSchedule?[config.Channels.Count];
            var timings = new TimeSpan[config.Channels.Count];
            var tracker = new ParallelProgress(active.Count(c => c.MirrorOf is null && affected.Contains(c.Id)), ReportProgress);
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = BuildParallelism, CancellationToken = cancellationToken };
            var builtLock = new Lock();

            // A build shares its library searches between channels: most of them ask for the same ads, bumpers and promos.
            using (library is ISearchScopeSource scoped ? scoped.BeginSearchScope() : null)
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, config.Channels.Count), parallel, async (index, token) =>
                {
                    ChannelConfig channel = config.Channels[index];
                    if (!inputs.ContainsKey(channel.Id) || channel.MirrorOf is not null)
                        return;

                    bool plan = affected.Contains(channel.Id);
                    if (plan) tracker.Start(channel.Name);
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    try
                    {
                        bool channelReplan = (replan && !extend.Contains(channel.Id)) || !_builtInputs.TryGetValue(channel.Id, out string? previousInputs)
                            || previousInputs != inputs[channel.Id];
                        var schedule = plan
                            ? await BuildChannelAsync(config, channel, now, channelReplan, token,
                                progress => tracker.Update(channel.Name, progress.Stage, progress.Percent)).ConfigureAwait(false)
                            : await WithHistoryAsync(config, channel, previousById[channel.Id], now, token).ConfigureAwait(false);
                        slots[index] = schedule;
                        if (plan) _buildLog.Channel(channel, schedule, System.Diagnostics.Stopwatch.GetElapsedTime(started));
                        lock (builtLock)
                        {
                            builtInputs[channel.Id] = inputs[channel.Id];
                        }

                        _failures.TryRemove(channel.Id, out _);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // One channel must not cost every other channel its playout: a renamed file or a
                        // collection that no longer resolves would otherwise take the whole build down.
                        logger.LogError(ex, "Channel {ChannelId} failed to build: {Message}", channel.Id, ex.Message);
                        _buildLog.Failure($"Channel #{channel.Number} ({(previousById.ContainsKey(channel.Id) ? "previous schedule retained" : "off air")})", ex);

                        _failures[channel.Id] = new ChannelBuildFailure(channel.Id, channel.Name, Describe(ex), now);

                        if (_latest.FirstOrDefault(s => string.Equals(s.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase)) is { } previous)
                        {
                            logger.LogWarning("Keeping the previous playout for {ChannelId}.", channel.Id);
                            slots[index] = previous;
                        }
                    }
                    finally
                    {
                        timings[index] = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                        if (plan) tracker.Finish(channel.Name);
                    }
                }).ConfigureAwait(false);
            }

            schedules.AddRange(slots.OfType<ChannelSchedule>());
            var timingById = config.Channels.Select((channel, index) => (channel.Id, timings[index]))
                .ToDictionary(pair => pair.Id, pair => pair.Item2, StringComparer.OrdinalIgnoreCase);

            await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                IReadOnlyList<ChannelSchedule> prepared = Finish(config, schedules, now);
                foreach (var mirror in active.Where(c => c.MirrorOf is not null))
                {
                    builtInputs[mirror.Id] = inputs[mirror.Id];
                    if (affected.Contains(mirror.Id) || affected.Contains(mirror.MirrorOf!))
                    {
                        var source = active.First(c => string.Equals(c.Id, mirror.MirrorOf, StringComparison.OrdinalIgnoreCase));
                        _buildLog.Write($"#{mirror.Number} mirror of #{source.Number} delay={mirror.MirrorDelay ?? TimeSpan.Zero:g}");
                    }
                }
                _latest = prepared;
                _builtInputs = builtInputs.Where(pair => inputs.ContainsKey(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
                foreach (string removed in _failures.Keys.Where(id => !inputs.ContainsKey(id))) _failures.TryRemove(removed, out _);
                LastBuiltAt = now;

                foreach (ChannelSchedule schedule in prepared.Where(schedule => affected.Contains(schedule.ChannelId)))
                {
                    logger.LogInformation(
                        "Built {Entries} entries for {ChannelName} in {Seconds:0.0}s ({Padding:g} padding, {Warnings} warning(s)).",
                        schedule.Entries.Count,
                        schedule.ChannelName,
                        timingById.GetValueOrDefault(schedule.ChannelId).TotalSeconds,
                        schedule.TotalPadding,
                        schedule.Diagnostics.Count(d => d.Level >= DiagnosticLevel.Warning));
                }

                logger.LogInformation("Planned {Count} channel(s) in {Seconds:0.0}s, {Parallel} at a time.",
                    affected.Count, System.Diagnostics.Stopwatch.GetElapsedTime(buildStarted).TotalSeconds, BuildParallelism);

                if (publish)
                {
                    await PublishAsync(prepared, cancellationToken).ConfigureAwait(false);
                }

                _buildLog.Write($"Build complete in {System.Diagnostics.Stopwatch.GetElapsedTime(buildStarted).TotalSeconds:0.00}s | " +
                    $"schedules={prepared.Count} failed={_failures.Count} plugin faults={_pluginFaults.Count}" +
                    (publish ? $" external={External.Count} disabled feeds={OfferedExternal.Count - External.Count}" : ""));
                return prepared;
            }
            finally
            {
                _publishLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _buildLog.Write("Build cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _buildLog.Failure("Build aborted", ex);
            throw;
        }
        finally
        {
            ReportProgress(null);
            _buildLock.Release();
        }
    }

    /// <summary>Runs the finishers again (e.g. to attach newly rendered promo files) and republishes what changed.</summary>
    public async Task RefreshFinishedSchedulesAsync(CancellationToken cancellationToken)
    {
        if (_finishers.Count == 0)
        {
            return;
        }

        await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<ChannelSchedule> prepared = Finish(configProvider.Current, _latest, timeProvider.GetUtcNow(), refreshOnly: true);
            if (prepared.SequenceEqual(_latest, ReferenceEqualityComparer.Instance))
            {
                return;
            }

            _latest = prepared;
            await PublishAsync(prepared, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _publishLock.Release();
        }

        StateChanged?.Invoke();
    }

    /// <summary>
    /// Plugin sections are left out of a channel's build fingerprint: the planner never reads them, so changing
    /// one must not replan (and rewrite) the guide. They're fingerprinted separately to trigger a republish.
    /// </summary>
    private static readonly JsonSerializerOptions InputsJson = new()
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                info =>
                {
                    if (info.Type == typeof(SchedulerSettings) || info.Type == typeof(ChannelConfig) || info.Type == typeof(BlockConfig))
                    {
                        for (int index = info.Properties.Count - 1; index >= 0; index--)
                        {
                            if (info.Properties[index].Name == nameof(ChannelConfig.Plugins))
                            {
                                info.Properties.RemoveAt(index);
                            }
                        }
                    }
                }
            }
        }
    };

    private string? _pluginInputs;

    // Keep only a fixed-size fingerprint between builds, not a copy of the settings and titles per channel.
    private static string Fingerprint<T>(T value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string PluginInputs(SchedulerConfig config) => Fingerprint(new
    {
        config.DisabledExternalChannels,
        Global = config.Settings.Plugins,
        Channels = config.Channels.Select(channel => new { channel.Id, channel.Plugins, Blocks = channel.Blocks.Select(block => new { block.Name, block.Plugins }) })
    });

    private static string BuildInputs(SchedulerConfig config, ChannelConfig channel)
    {
        // The ad breaks the channel and its blocks use: editing one rebuilds just the channels that use it.
        SortedDictionary<string, AdBreakConfig> adBreaks = new(StringComparer.OrdinalIgnoreCase);
        // A channel (or block) with none of its own uses the defaults.
        foreach (string name in AdBreakCompiler.Names(config, channel).Concat(channel.Blocks.SelectMany(block => AdBreakCompiler.Names(config, channel, block))))
        {
            if (config.AdBreaks.TryGetValue(name, out AdBreakConfig? adBreak))
            {
                adBreaks[name] = adBreak;
            }
        }

        JsonElement root = JsonSerializer.SerializeToElement(new { config.Settings, config.Titles, AdBreaks = adBreaks, Channel = channel }, InputsJson);
        var collections = new SortedDictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(root);
        return Fingerprint(new { Configuration = root, Collections = collections });

        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray()) Collect(item);
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.NameEquals(nameof(ContentSelector.Collection)) && property.Value.ValueKind == JsonValueKind.String
                        && property.Value.GetString() is { Length: > 0 } name && visited.Add(name)
                        && config.GlobalCollections.TryGetValue(name, out ContentSelector? selector))
                    {
                        JsonElement definition = JsonSerializer.SerializeToElement(selector);
                        collections[name] = definition;
                        Collect(definition);
                    }
                    Collect(property.Value);
                }
            }
        }
    }

    /// <summary>
    /// Publishes the latest schedules again without rebuilding, for plugins whose output-side contributions (such as
    /// external channels) changed. Does nothing before the first build: publishing then would hand the outputs a
    /// lineup without the scheduler's own channels.
    /// </summary>
    public async Task RepublishAsync(CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (LastBuiltAt is null)
            {
                return;
            }

            logger.LogInformation("Republishing without rebuilding.");
            await PublishAsync(_latest, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private async Task PublishAsync(IReadOnlyList<ChannelSchedule> schedules, CancellationToken cancellationToken)
    {
        using SchedularrTV.Plugins.Performance.WorkScope work = SchedularrTV.Plugins.Performance.Work.Begin("SchedularrTV", "Publishing schedules");

        // From the schedule as it is now, so a republish (not only a rebuild) carries a channel's latest encoding.
        schedules = WithEncoding(configProvider.Current, schedules);
        schedules = await ProcessAsync(schedules, cancellationToken).ConfigureAwait(false);

        // After the processors, which work on the scheduler's own channels and their configuration.
        IReadOnlyList<ChannelSchedule> external = await ExternalAsync(schedules, cancellationToken).ConfigureAwait(false);
        if (external.Count > 0)
        {
            schedules = [.. schedules, .. external];
        }

        foreach (IPlayoutPublisher publisher in publishers)
        {
            if (Progress is { } progress)
            {
                ReportProgress(progress with { ChannelName = null, Stage = $"Publishing: {publisher.Name}" });
            }
            try
            {
                await publisher.PublishAsync(schedules, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Publisher {Publisher} failed.", publisher.Name);
                _buildLog.Failure($"Publishing ({publisher.GetType().Name})", ex);
            }
        }
    }

    /// <summary>
    /// Each channel's own ErsatzTV encoding (<see cref="ChannelConfig.Encoding"/>), as an annotation on its schedule for
    /// the lineup to apply; channels without one are left as they are, and inherit the app-wide setting.
    /// </summary>
    public static IReadOnlyList<ChannelSchedule> WithEncoding(SchedulerConfig config, IReadOnlyList<ChannelSchedule> schedules)
    {
        // The audio and subtitle choices travel the same way.
        schedules = WithAnnotation(config, schedules, SchedularrTV.Providers.ErsatzTv.ErsatzTvEncoding.Annotation,
            channel => SchedularrTV.Providers.ErsatzTv.ErsatzTvEncoding.ToAnnotation(channel.Encoding));
        return WithAnnotation(config, schedules, SchedularrTV.Providers.ErsatzTv.ErsatzTvTracks.Annotation,
            channel => SchedularrTV.Providers.ErsatzTv.ErsatzTvTracks.ToAnnotation(channel.Tracks));
    }

    /// <summary>Each channel's <paramref name="key"/> annotation as <paramref name="value"/> says, removed where it says none.</summary>
    private static IReadOnlyList<ChannelSchedule> WithAnnotation(SchedulerConfig config, IReadOnlyList<ChannelSchedule> schedules,
        string key, Func<ChannelConfig, string?> value)
    {
        Dictionary<string, string> own = new(StringComparer.OrdinalIgnoreCase);
        foreach (ChannelConfig channel in config.Channels)
        {
            if (value(channel) is { } annotation)
            {
                own[channel.Id] = annotation;
            }
        }

        return [.. schedules.Select(schedule =>
        {
            bool had = schedule.Annotations?.ContainsKey(key) == true;
            if (!own.TryGetValue(schedule.ChannelId, out string? annotation) && !had)
            {
                return schedule;
            }

            Dictionary<string, string> annotations = new(schedule.Annotations ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            if (annotation is null)
            {
                annotations.Remove(key);
            }
            else
            {
                annotations[key] = annotation;
            }

            return schedule with { Annotations = annotations };
        })];
    }

    /// <summary>
    /// The plugins' whole channels (IPTV and the like), asked for at publish time. One whose number, id or guide id
    /// is already used is left out with a warning, so it can never take over one of the scheduler's own channels.
    /// </summary>
    private async Task<IReadOnlyList<ChannelSchedule>> ExternalAsync(IReadOnlyList<ChannelSchedule> own, CancellationToken cancellationToken)
    {
        List<IExternalChannelSource> sources = [.. externalSources ?? []];
        if (sources.Count == 0)
        {
            if (OfferedExternal.Count > 0)
            {
                OfferedExternal = [];
                _external = [];
                StateChanged?.Invoke();
            }

            return [];
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset until = now + configProvider.Current.Settings.Horizon;
        HashSet<int> numbers = [.. own.Select(schedule => schedule.ChannelNumber)];
        HashSet<string> ids = new(own.Select(schedule => schedule.ChannelId), StringComparer.OrdinalIgnoreCase);
        HashSet<string> guideIds = new(own.Select(schedule => schedule.TvgId), StringComparer.OrdinalIgnoreCase);
        List<ChannelSchedule> added = [];
        List<ExternalChannel> listed = [];
        var disabled = configProvider.Current.DisabledExternalChannels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ExternalChannel> enabled = [];

        foreach (IExternalChannelSource source in sources)
        {
            IReadOnlyList<ChannelSchedule> offered;
            try
            {
                offered = await source.GetSchedulesAsync(new ExternalChannelRequest(now, until, numbers), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "External channels from {Source} couldn't be read; they're left out of this publish.", source.Name);
                _buildLog.Failure($"External channels ({source.GetType().Name})", ex);
                continue;
            }

            foreach (ChannelSchedule schedule in offered)
            {
                if (numbers.Contains(schedule.ChannelNumber) || ids.Contains(schedule.ChannelId) || guideIds.Contains(schedule.TvgId))
                {
                    logger.LogWarning("{Source}'s channel {Name} ({Number}) uses a channel number or id that's already taken; it's left out.",
                        source.Name, schedule.ChannelName, schedule.ChannelNumber);
                    continue;
                }

                numbers.Add(schedule.ChannelNumber);
                ids.Add(schedule.ChannelId);
                guideIds.Add(schedule.TvgId);
                var feed = new ExternalChannel(schedule, source.Name, EditPathOf(source, schedule));
                listed.Add(feed);
                if (disabled.Contains(schedule.ChannelId)) continue;
                added.Add(schedule);
                enabled.Add(feed);
            }
        }

        OfferedExternal = listed;
        _external = enabled;
        StateChanged?.Invoke();
        return added;
    }

    // A plugin's answer, made relative to the app; one that throws (or a plugin built before 1.6) gives no Edit button.
    private string? EditPathOf(IExternalChannelSource source, ChannelSchedule schedule)
    {
        try
        {
            return source.EditPath(schedule)?.Trim().TrimStart('/') is { Length: > 0 } path ? path : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "{Source} couldn't say where {Channel} is set up.", source.Name, schedule.ChannelName);
            return null;
        }
    }

    /// <summary>
    /// Runs the plugins' playout processors over a copy of each schedule for the outputs. The planned schedules
    /// (served by the API and resumed by the next build) are left as they are, so a processor never sees its
    /// own earlier output. One that fails is skipped for that channel rather than holding back the publish.
    /// </summary>
    private async Task<IReadOnlyList<ChannelSchedule>> ProcessAsync(IReadOnlyList<ChannelSchedule> schedules, CancellationToken cancellationToken)
    {
        IReadOnlyList<IPlayoutProcessor> running = _processors;
        if (running.Count == 0)
        {
            return schedules;
        }

        SchedulerConfig config = configProvider.Current;
        List<ChannelSchedule> processed = new(schedules.Count);
        foreach (ChannelSchedule schedule in schedules)
        {
            ChannelConfig? channel = config.Channels.FirstOrDefault(candidate => string.Equals(candidate.Id, schedule.ChannelId, StringComparison.OrdinalIgnoreCase));
            ChannelSchedule current = schedule;
            foreach (IPlayoutProcessor processor in running)
            {
                try
                {
                    current = await processor.ProcessAsync(new PlayoutContext(config, channel, current), cancellationToken).ConfigureAwait(false) ?? current;
                    ClearFault(processor, PublishingStage, schedule.ChannelId);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Playout processor {Processor} failed on {Channel}; its changes were skipped.", processor.Name, schedule.ChannelName);
                    ReportFault(processor, PublishingStage, schedule.ChannelId, schedule.ChannelName, ex, timeProvider.GetUtcNow());
                }
            }

            processed.Add(current);
        }

        return processed;
    }

    /// <summary>
    /// Rebuilds one channel, resuming from the end of whatever has already been planned.
    /// </summary>
    /// <remarks>
    /// A routine rebuild keeps the whole unplayed plan and only tops it back up to the horizon. Planning
    /// the future again on every pass would be wasted work even if the result were identical, and it is
    /// not: sequences resume from a cursor the last pass advanced across the full horizon, so the same
    /// clock times come back with different episodes and any guide a client has cached becomes fiction.
    /// Re-planning is therefore reserved for the cases that mean it, and even then the entry on air is
    /// carried over verbatim rather than cut off mid-scene.
    /// </remarks>
    private async Task<ChannelSchedule> BuildChannelAsync(
        SchedulerConfig config,
        ChannelConfig channel,
        DateTimeOffset now,
        bool replan,
        CancellationToken cancellationToken,
        Action<ScheduleBuildProgress>? onProgress = null)
    {
        using SchedularrTV.Plugins.Performance.WorkScope work = SchedularrTV.Plugins.Performance.Work.Begin("SchedularrTV", "Building schedule", channel.Name);
        ChannelSchedule? previous = _latest
            .FirstOrDefault(s => string.Equals(s.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase));

        // When re-planning, keep what is on air up to the next grid boundary. Resuming at the end of just
        // the entry covering "now" lands mid-slot whenever that entry is a break or a mid-roll segment,
        // which pushes the next programme off the grid until it happens to re-align.
        DateTimeOffset boundary = replan
            ? SchedulingEngine.SlotBoundaryAfter(config, channel, now)
            : DateTimeOffset.MaxValue;

        var earliest = now - config.Lookback(channel);
        IReadOnlyList<ScheduleEntry> carryOver = previous?.Entries
            .Where(e => e.End > earliest && e.Start < boundary)
            .OrderBy(e => e.Start)
            .ToList() ?? [];

        // A cold start aligns to the grid too, otherwise the very first programme lands wherever the
        // service happened to start and every later slot inherits that offset. Starting slightly in
        // the past is fine: ErsatzTV seeks into whichever item covers the current instant.
        DateTimeOffset start = carryOver.Count > 0
            ? carryOver[^1].End
            : SchedulingEngine.AlignToGrid(config, channel, Floor(earliest, TimeSpan.FromSeconds(1)));

        // Measured from "now" rather than from the resume point, so topping up adds the interval that
        // has elapsed instead of another full horizon on top of the plan that is already there.
        DateTimeOffset end = now + config.Settings.Horizon + config.Lookahead(channel);
        DateTimeOffset alignedEnd = SchedulingEngine.AlignToGrid(config, channel, end);
        if (alignedEnd < end)
        {
            end = SchedulingEngine.SlotBoundaryAfter(config, channel, end);
        }

        if (end <= start && previous is not null && carryOver.Count > 0)
        {
            // Already planned past the horizon, which a shortened horizon can also cause. Nothing to add.
            return await WithHistoryAsync(config, channel, previous with
            {
                Entries = [.. carryOver], Start = carryOver[0].Start,
                ArchiveDays = ArchiveGuideDay.Clip(previous.ArchiveDays, carryOver[0].Start, previous.End)
            }, now, cancellationToken).ConfigureAwait(false);
        }

        ChannelSchedule built = await builder
            .BuildChannelAsync(config, channel, start, end, cancellationToken, onProgress)
            .ConfigureAwait(false);

        if (carryOver.Count == 0)
        {
            return built;
        }

        return await WithHistoryAsync(config, channel, built with
        {
            Start = carryOver[0].Start,
            Entries = [.. carryOver, .. built.Entries],
            ArchiveFollowEnabled = built.ArchiveFollowEnabled || previous!.ArchiveFollowEnabled,
            ArchiveDays = [.. ArchiveGuideDay.Clip(previous!.ArchiveDays, carryOver[0].Start, start), .. built.ArchiveDays]
        }, now, cancellationToken).ConfigureAwait(false);
    }

    // A newly added (or longer) delay can reach before the retained timeline. Fill only that
    // missing prefix, with throwaway cursors so adding a feed never reshuffles the live plan.
    private async Task<ChannelSchedule> WithHistoryAsync(SchedulerConfig config, ChannelConfig channel,
        ChannelSchedule schedule, DateTimeOffset now, CancellationToken token)
    {
        var delay = config.Lookback(channel);
        if (delay == TimeSpan.Zero || schedule.Start <= now - delay) return schedule;
        var start = SchedulingEngine.AlignToGrid(config, channel, Floor(now - delay, TimeSpan.FromSeconds(1)));
        var history = await PreviewAsync(config, channel, start, schedule.Start, token).ConfigureAwait(false);
        return schedule with
        {
            Start = history.Start, Entries = [.. history.Entries, .. schedule.Entries],
            ArchiveDays = [.. history.ArchiveDays, .. schedule.ArchiveDays]
        };
    }

    /// <summary>
    /// Dry-run build for a single channel. Uses a throwaway playback-state store so previewing from
    /// the editor cannot advance the live rotation cursors, and never publishes.
    /// </summary>
    public Task<ChannelSchedule> PreviewAsync(
        SchedulerConfig config,
        ChannelConfig channel,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        var previewBuilder = new ScheduleBuilder(library, new InMemoryPlaybackStateStore(), loggerFactory, builder.Features);
        return previewBuilder.BuildChannelAsync(config, channel, start, end, cancellationToken);
    }

    private static DateTimeOffset Floor(DateTimeOffset value, TimeSpan interval) =>
        new(value.Ticks - (value.Ticks % interval.Ticks), value.Offset);
}
