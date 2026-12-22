using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;

namespace SchedularrTV.Core.Scheduling;

public sealed record ScheduleBuildProgress(string Stage, int Percent);

/// <summary>
/// Builds schedules for every configured channel. Each channel's playback state is its own (every key starts with the
/// channel's id), so channels can be built side by side; <see cref="BuildAllAsync"/> still goes one at a time.
/// </summary>
public sealed class ScheduleBuilder
{
    private readonly SchedulingEngine _engine;
    private readonly ILogger _logger;
    private readonly Func<IReadOnlyCollection<PlannerFeature>>? _liveFeatures;
    private IReadOnlyList<PlannerFeature> _features;

    /// <param name="features">
    /// The planner features to run; null runs all of them. (Not an <c>IEnumerable</c>, which dependency injection
    /// would fill with an empty list and so switch everything off.)
    /// </param>
    public ScheduleBuilder(
        IMediaLibrary library,
        IPlaybackStateStore stateStore,
        ILoggerFactory? loggerFactory = null,
        IReadOnlyCollection<PlannerFeature>? features = null)
    {
        ILoggerFactory loggers = loggerFactory ?? NullLoggerFactory.Instance;
        _features = features is null ? PlannerFeature.All : [.. features.Distinct()];
        _engine = new SchedulingEngine(library, stateStore, loggers.CreateLogger<SchedulingEngine>())
        {
            Modules = features is null ? EngineModules.Default : EngineModules.For(_features)
        };
        _logger = loggers.CreateLogger<ScheduleBuilder>();
    }

    /// <summary>
    /// A builder whose features are asked for before every build, so plugins switched on or off while running take
    /// part (or stop) from the next build on.
    /// </summary>
    public ScheduleBuilder(
        IMediaLibrary library,
        IPlaybackStateStore stateStore,
        ILoggerFactory? loggerFactory,
        Func<IReadOnlyCollection<PlannerFeature>> features)
        : this(library, stateStore, loggerFactory, features())
    {
        _liveFeatures = features;
    }

    /// <summary>What viewers watch, for channels with viewer-aware scheduling switched on.</summary>
    public IViewerPreference? ViewerPreference
    {
        get => _engine.ViewerPreference;
        set => _engine.ViewerPreference = value;
    }

    /// <summary>The planner features this builder runs.</summary>
    public IReadOnlyList<PlannerFeature> Features
    {
        get
        {
            Refresh();
            return _features;
        }
    }

    private void Refresh()
    {
        if (_liveFeatures is null)
        {
            return;
        }

        PlannerFeature[] now = [.. _liveFeatures().Distinct()];
        if (now.Length == _features.Count && now.All(_features.Contains))
        {
            return;
        }

        _features = now;
        _engine.Modules = EngineModules.For(now);
    }

    public async Task<IReadOnlyList<ChannelSchedule>> BuildAllAsync(
        SchedulerConfig config,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken = default)
    {
        Refresh();
        List<ChannelSchedule> schedules = [];

        foreach (ChannelConfig channel in config.Channels.Where(c => c.Disabled != true && c.MirrorOf is null))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                ChannelSchedule schedule = await _engine
                    .BuildAsync(config, channel, start - config.Lookback(channel), end + config.Lookahead(channel), cancellationToken)
                    .ConfigureAwait(false);

                schedules.Add(schedule);
            }
            catch (SchedulerConfigurationException ex)
            {
                // One misconfigured channel must not take down the whole run.
                _logger.LogError(ex, "Skipping channel {ChannelId}: {Message}", channel.Id, ex.Message);
            }
        }

        return MirrorChannels.Expand(config, schedules);
    }

    public Task<ChannelSchedule> BuildChannelAsync(
        SchedulerConfig config,
        ChannelConfig channel,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken = default,
        Action<ScheduleBuildProgress>? progress = null)
    {
        Refresh();
        if (channel.MirrorOf is not null)
            return BuildMirrorAsync(config, channel, start, end, cancellationToken, progress);
        return _engine.BuildAsync(config, channel, start, end, cancellationToken, progress);
    }

    private async Task<ChannelSchedule> BuildMirrorAsync(SchedulerConfig config, ChannelConfig channel,
        DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken, Action<ScheduleBuildProgress>? progress)
    {
        var source = config.Channels.First(c => string.Equals(c.Id, channel.MirrorOf, StringComparison.OrdinalIgnoreCase));
        var delay = channel.MirrorDelay ?? TimeSpan.Zero;
        return MirrorChannels.Shift(await _engine.BuildAsync(config, source, start - delay, end - delay,
            cancellationToken, progress).ConfigureAwait(false), channel);
    }
}
