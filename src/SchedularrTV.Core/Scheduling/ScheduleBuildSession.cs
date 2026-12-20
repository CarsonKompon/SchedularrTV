using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Media;
using SchedularrTV.Core.Ordering;
using SchedularrTV.Core.Query;

namespace SchedularrTV.Core.Scheduling;

public sealed class SchedulerConfigurationException(string message) : Exception(message);

/// <summary>
/// Per-build cache that turns <see cref="ContentSelector"/>s into stateful <see cref="MediaSequence"/>s.
/// One session spans a single channel build so two rules referencing the same collection share a cursor.
/// </summary>
internal sealed class ScheduleBuildSession(
    SchedulerConfig config,
    IMediaLibrary library,
    IPlaybackStateStore stateStore,
    ChannelConfig channel,
    TimeZoneInfo timeZone,
    DateTimeOffset planStart)
{
    private const int MaxCollectionDepth = 8;

    private readonly Dictionary<string, MediaSequence> _sequences = new(StringComparer.Ordinal);
    internal sealed record WheelState(string Scope, PlaybackState Turn, int InitialCursor);
    private readonly Dictionary<string, WheelState> _wheels = new(StringComparer.Ordinal);

    // The slot owns both its next turn and its members' episode sequences. A guide rename
    // or an airing of the same show elsewhere on the channel must not move either.
    public async ValueTask<WheelState> WheelAsync(AnchorOccurrence occurrence, CancellationToken cancellationToken)
    {
        AnchorConfig anchor = occurrence.Anchor;
        string parent = occurrence.Block?.Uid ?? occurrence.Block?.Name ?? "";
        string slot = Fingerprint($"{parent}|{anchor.Time.Ticks}|{string.Join(",", anchor.Days.Order())}|{anchor.Name}");
        string key = $"{channel.Id}|wheel|{slot}";
        if (!_wheels.TryGetValue(key, out WheelState? wheel))
        {
            PlaybackState? saved = await stateStore.GetAsync(key, cancellationToken).ConfigureAwait(false);
            var turn = new PlaybackState { Key = key, Cursor = saved?.Cursor ?? 0 };
            wheel = new WheelState($"wheel:{slot}", turn, turn.Cursor);
            _wheels.Add(key, wheel);
        }
        return wheel;
    }

    // Forecast one firing without consuming the wheel or any episodes. The caller walks
    // occurrences in time order, starting at either plan start or the current break.
    public async ValueTask<ContentSelector?> PreviewWheelAsync(AnchorOccurrence occurrence, WheelState wheel,
        Dictionary<string, int> cursors, int start, CancellationToken cancellationToken)
    {
        var programs = occurrence.Anchor.AllSelectors().ToList();
        int next = cursors.GetValueOrDefault(wheel.Scope, start);
        for (int offset = 0; offset < programs.Count; offset++)
        {
            int index = (next + offset) % programs.Count;
            var sequence = await GetSequenceAsync(programs[index], wheel.Scope, cancellationToken).ConfigureAwait(false);
            if (sequence is null || sequence.IsEmpty) continue;
            DateTimeOffset? previous = sequence.At;
            sequence.At = occurrence.Start;
            bool available = sequence.PreviewOrder(1).Count > 0;
            sequence.At = previous;
            if (available)
            {
                cursors[wheel.Scope] = (index + 1) % programs.Count;
                return programs[index];
            }
        }
        return null;
    }
    // Configuration is stable within a build. Keep the identity cache too: even a sequence-cache
    // hit otherwise parses collection queries and fingerprints their full text on every programme.
    private readonly Dictionary<ContentSelector, Dictionary<string, MediaSequence>> _selectorSequences = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, IReadOnlySet<string>> _titles = new(StringComparer.Ordinal);
    private readonly Dictionary<TimeSpan, ChannelOutlook> _outlooks = [];
    private readonly Dictionary<string, IReadOnlyList<MediaItem>> _queryResults = new(StringComparer.Ordinal);
    private PackageLibrary? _packageLibrary;
    private readonly Dictionary<(string, bool), IReadOnlyList<MediaItem>> _packages = [];
    public List<ScheduleDiagnostic> PackageDiagnostics { get; } = [];

    public Dictionary<string, ScheduleDiagnostic> ShortEpisodeWarnings { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Apply only to automatic additions. A short-form series can stack normally, and an
    // explicitly requested short segment in an archive listing still plays as authored.
    public bool CanAddEpisode(MediaItem first, MediaItem candidate)
    {
        if (candidate.Kind != MediaKind.Episode || candidate.Duration >= TimeSpan.FromMinutes(1)
            || candidate.Duration.Ticks * 10 >= first.Duration.Ticks)
            return true;

        string title = TitleRotation.TitleOf(first);
        if (!ShortEpisodeWarnings.ContainsKey(title))
        {
            ShortEpisodeWarnings[title] = new(DiagnosticLevel.Warning, null,
                $"Skipped unusually short automatic additions for '{title}': the library reports " +
                $"'{candidate.Title}' ({candidate.Id}) as {candidate.Duration:g} versus {first.Duration:g} for '{first.Title}'. Check episode runtimes.");
        }
        return false;
    }

    public ChannelConfig Channel => channel;

    public SchedulerConfig Config => config;

    /// <summary>The channel's time zone, for what day of the year a moment is.</summary>
    public TimeZoneInfo TimeZone => timeZone;

    /// <summary>The query a selector plays from (its collection, query and picked titles, filtered as set).</summary>
    public QueryExpression ExpressionOf(ContentSelector selector) => ResolveExpression(selector, 0);

    /// <summary>Holidays' turns so far, by holiday and block, for sharing time with what fills in for them.</summary>
    public Dictionary<string, int> HolidayTurns { get; } = new(StringComparer.Ordinal);

    /// <summary>Selectors made for holidays (their fallback collections, their own query), kept so their sequences are too.</summary>
    public Dictionary<string, ContentSelector> HolidaySelectors { get; } = new(StringComparer.Ordinal);

    public int InterstitialShowsInSlot { get; set; }

    /// <summary>Viewer-aware scheduling's factors by show title for this build; null when it isn't in effect.</summary>
    public IReadOnlyDictionary<string, double>? TitleFactors { get; init; }

    /// <summary>Each block's turn credits among its shows, while viewer-aware scheduling weights them.</summary>
    public Dictionary<string, double[]> SelectorCredits { get; } = new(StringComparer.Ordinal);

    /// <summary>The features that lay slots over the timeline (Archive Follow). Set by the engine.</summary>
    public IReadOnlyList<ITimelineContributor> Overlays { get; init; } = EngineModules.Default.Overlays;

    /// <summary>Overlay slots of the timeline being built, by their synthetic block.</summary>
    public IReadOnlyDictionary<BlockConfig, IOverlaySlot> OverlaySlots { get; private set; } = new Dictionary<BlockConfig, IOverlaySlot>();

    public async Task<Timeline> BuildTimelineAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        Timeline timeline = await Timeline.BuildAsync(this, library, start, end, cancellationToken).ConfigureAwait(false);
        OverlaySlots = timeline.Slots;
        return timeline;
    }

    public async ValueTask<MediaSequence?> GetSequenceAsync(
        ContentSelector? selector,
        string scope,
        CancellationToken cancellationToken)
    {
        if (selector is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_selectorSequences.TryGetValue(selector, out var scopes)
            && scopes.TryGetValue(scope, out MediaSequence? resolved))
        {
            return resolved;
        }

        QueryExpression expression = ResolveExpression(selector, 0);
        PlaybackOrder order = ResolveOrder(selector, 0);
        TitleOrder? titleOrder = ResolveTitleOrder(selector, 0);
        string key = BuildKey(selector, scope, expression);

        if (_sequences.TryGetValue(key, out MediaSequence? cached))
        {
            CacheSelector(cached);
            return cached;
        }

        IReadOnlyList<MediaItem> items = await SearchAsync(expression, cancellationToken).ConfigureAwait(false);
        items = ApplyDurationBounds(items, selector);
        items = VersionCollapser.Collapse(items, ResolveVersions(selector, 0));

        PlaybackState? state = await stateStore.GetAsync(key, cancellationToken).ConfigureAwait(false)
                               ?? await InheritAsync(key, scope, items, titleOrder is not null, order, cancellationToken).ConfigureAwait(false);
        MediaSequence sequence;
        if (titleOrder is { } rotation)
        {
            sequence = BuildRotation(selector, items, rotation, order, key, state);
        }
        else if (order == PlaybackOrder.Drop || ResolveIncludes(selector, 0).Any(include => include.Order == PlaybackOrder.Drop))
        {
            // Drops are per show, so a collection with any drop show has to keep its shows apart.
            (Dictionary<string, TitleRotation.TitleRule> rules, _) = TitleRotation.RulesFrom(ResolveIncludes(selector, 0));
            sequence = MediaSequence.CreateMixed(key, items, order, rules, ResolveDrop(selector, 0), Drops, state);
        }
        else
        {
            sequence = MediaSequence.Create(key, order, items, state);
        }

        _sequences[key] = sequence;
        CacheSelector(sequence);
        return sequence;

        void CacheSelector(MediaSequence value)
        {
            if (scopes is null)
            {
                scopes = new Dictionary<string, MediaSequence>(StringComparer.Ordinal);
                _selectorSequences[selector] = scopes;
            }
            scopes[scope] = value;
        }
    }

    private MediaSequence BuildRotation(
        ContentSelector selector,
        IReadOnlyList<MediaItem> items,
        TitleOrder titleOrder,
        PlaybackOrder episodeOrder,
        string key,
        PlaybackState? state)
    {
        (Dictionary<string, TitleRotation.TitleRule> rules, List<string> order) =
            TitleRotation.RulesFrom(ResolveIncludes(selector, 0));

        // Viewer-aware scheduling: favourites earn more turns in the rotation, skipped shows fewer. Every title is
        // rescaled together (so an untouched title keeps its share relative to the others), and only when some
        // title in this pool actually moves, so pools viewers haven't judged are left exactly as they were.
        string[] titles = [.. items.Select(TitleRotation.TitleOf).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (ViewerWeights.Moves(TitleFactors, titles))
        {
            foreach (string title in titles)
            {
                rules.TryGetValue(title, out TitleRotation.TitleRule? rule);
                rules[title] = new TitleRotation.TitleRule(rule?.Order, ViewerWeights.Weight(rule?.Weight ?? 1, ViewerWeights.Of(TitleFactors, title)), rule?.Drop);
            }
        }

        return MediaSequence.CreateRotation(
            key,
            items,
            titleOrder,
            episodeOrder,
            rules,
            order,
            $"{config.Settings.Seed}|{key}", state,
            ResolveDrop(selector, 0),
            Drops);
    }

    /// <summary>Where and when this build happens, for working out which drop episodes are out.</summary>
    public DropContext Drops => _drops ??= new DropContext(timeZone, planStart);

    private DropContext? _drops;

    private DropConfig? ResolveDrop(ContentSelector selector, int depth)
    {
        if (selector.Drop is { } drop)
        {
            return drop;
        }

        if (depth <= MaxCollectionDepth
            && !string.IsNullOrWhiteSpace(selector.Collection)
            && config.GlobalCollections.TryGetValue(selector.Collection, out ContentSelector? global))
        {
            return ResolveDrop(global, depth + 1);
        }

        return null;
    }

    /// <summary>Ad-hoc pool lookup that bypasses sequencing (promos, one-off queries).</summary>
    public async ValueTask<IReadOnlyList<MediaItem>> SearchAsync(QueryExpression expression, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string key = expression.ToQueryString();
        if (_queryResults.TryGetValue(key, out var cached)) return cached;
        var items = await library.SearchAsync(expression, cancellationToken).ConfigureAwait(false);
        if (config.Packages.Count > 0)
        {
            foreach (var request in PackageLibrary.Requests(expression))
            {
                if (!config.Packages.TryGetValue(request.Value, out var show)) continue;
                bool segments = request.Field == "package_segments";
                if (!_packages.TryGetValue((request.Value, segments), out var virtualItems))
                {
                    _packageLibrary ??= new PackageLibrary(await library.SearchAsync(QueryExpression.All, cancellationToken).ConfigureAwait(false));
                    virtualItems = _packageLibrary.Build(request.Value, show, segments,
                        message => PackageDiagnostics.Add(new(DiagnosticLevel.Warning, planStart, message)));
                    _packages.Add((request.Value, segments), virtualItems);
                }
                items = items.Concat(QueryEvaluator.Filter(virtualItems, expression)).DistinctBy(item => item.Id).ToList();
            }
        }
        _queryResults[key] = items;
        return items;
    }

    /// <summary>
    /// Expands the channel's recurrence rules past the end of the window being built, so a promo can
    /// be checked against the slot it claims to advertise. Cached per horizon: the answer depends on
    /// the config rather than on the break asking.
    /// </summary>
    public async ValueTask<ChannelOutlook> GetOutlookAsync(TimeSpan horizon, CancellationToken cancellationToken)
    {
        if (_outlooks.TryGetValue(horizon, out ChannelOutlook? cached))
        {
            return cached;
        }

        DateTimeOffset end = planStart + horizon;
        // Built with the same overlays as the schedule, so trailers can name what an overlay slot will air.
        Timeline timeline = await Timeline.BuildAsync(this, library, planStart, end, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<BlockOccurrence> blocks = timeline.Blocks;
        IReadOnlyList<AnchorOccurrence> anchors = timeline.Anchors;

        List<UpcomingAiring> airings = [];
        Dictionary<string, int> wheelCursors = [];

        foreach (AnchorOccurrence anchor in anchors)
        {
            IEnumerable<ContentSelector> selectors = anchor.Anchor.AllSelectors();
            if (anchor.Anchor.Wheel)
            {
                var wheel = await WheelAsync(anchor, cancellationToken).ConfigureAwait(false);
                var program = await PreviewWheelAsync(anchor, wheel, wheelCursors, wheel.InitialCursor, cancellationToken).ConfigureAwait(false);
                if (program is null) continue;
                selectors = [program];
            }
            await AddAiringAsync(airings, anchor.Start, selectors, cancellationToken, anchor.Anchor.UmbrellaTitle).ConfigureAwait(false);
        }

        foreach (BlockOccurrence block in blocks)
        {
            await AddAiringAsync(airings, block.Start, block.Block.Shows, cancellationToken, block.Theme?.Name).ConfigureAwait(false);
        }

        HashSet<string> rotation = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> rotationPromoNames = new(StringComparer.OrdinalIgnoreCase);
        if (channel.BaseRotation is { } baseRotation)
        {
            rotation.UnionWith(await TitlesOfAsync(baseRotation, cancellationToken).ConfigureAwait(false));
            rotationPromoNames.UnionWith(await TitlesOfAsync(baseRotation, cancellationToken, includeAliases: true).ConfigureAwait(false));
        }

        ChannelOutlook outlook = new([.. airings.OrderBy(a => a.At)], rotation) { RotationPromoNames = rotationPromoNames };
        _outlooks[horizon] = outlook;
        return outlook;
    }

    private async ValueTask AddAiringAsync(
        List<UpcomingAiring> airings,
        DateTimeOffset at,
        IEnumerable<ContentSelector> selectors,
        CancellationToken cancellationToken,
        string? umbrella = null)
    {
        HashSet<string> titles = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> promoNames = new(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(umbrella)) promoNames.Add(umbrella.Trim());

        foreach (ContentSelector selector in selectors)
        {
            titles.UnionWith(await TitlesOfAsync(selector, cancellationToken).ConfigureAwait(false));
            promoNames.UnionWith(await TitlesOfAsync(selector, cancellationToken, includeAliases: true).ConfigureAwait(false));
        }

        if (titles.Count > 0)
        {
            string day = TimeZoneInfo.ConvertTime(at, timeZone).DayOfWeek.ToString().ToLowerInvariant();
            airings.Add(new UpcomingAiring(at, day, titles) { PromoNames = promoNames });
        }
    }

    /// <summary>Every title a selector could play, keyed by the query so two rules sharing a pool cost one search.</summary>
    public async ValueTask<IReadOnlySet<string>> TitlesOfAsync(ContentSelector selector, CancellationToken cancellationToken, bool includeAliases = false)
    {
        QueryExpression expression;
        try
        {
            expression = ResolveExpression(selector, 0);
        }
        catch (SchedulerConfigurationException)
        {
            // A broken selector is reported where it is scheduled; it must not take promos down too.
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        string key = expression.ToQueryString() + (includeAliases ? "|promo-aliases" : "");
        if (_titles.TryGetValue(key, out IReadOnlySet<string>? cached))
        {
            return cached;
        }

        IReadOnlyList<MediaItem> items = await SearchAsync(expression, cancellationToken).ConfigureAwait(false);
        HashSet<string> titles = new(items.Select(TitleRotation.TitleOf), StringComparer.OrdinalIgnoreCase);
        if (includeAliases) titles.UnionWith(items.SelectMany(item => ShowAliases.Names(config, item)));

        _titles[key] = titles;
        return titles;
    }

    /// <param name="identity">
    /// What the pool is, independent of the day: its shuffle state is kept under it. A seasonal pool's query names
    /// today's date, so keying on the query gave every day a new, empty state and the "no repeats until everything has
    /// played" cycle started over each midnight. Null keys on the query.
    /// </param>
    public async ValueTask<MediaSequence> GetPoolSequenceAsync(
        QueryExpression expression,
        PlaybackOrder order,
        TimeSpan? minDuration,
        TimeSpan? maxDuration,
        string scope,
        CancellationToken cancellationToken,
        string? identity = null)
    {
        string resolved = expression.ToQueryString();
        string key = $"{channel.Id}|{scope}|{Fingerprint($"{identity ?? resolved}|{order}|{minDuration}|{maxDuration}")}";

        // Within a build the same pool can resolve differently (breaks either side of midnight hold different seasonal
        // clips), so the cache also keys on the query. Only one sequence stands for the pool at a time: switching day
        // hands the current one's place to the next, and only that one is saved.
        string cacheKey = identity is null ? key : $"{key}|{Fingerprint(resolved)}";
        if (_sequences.TryGetValue(cacheKey, out MediaSequence? cached))
        {
            return cached;
        }

        if (identity is not null && _poolsByKey.TryGetValue(key, out MediaSequence? earlier))
        {
            // The same pool on another day of this build: carry on from where that one is now.
            PlaybackState carried = earlier.ToState();
            _sequences.Remove(_poolCacheKeys[key]);
            MediaSequence next = await CreatePoolAsync(expression, order, minDuration, maxDuration, key, carried, cancellationToken).ConfigureAwait(false);
            _sequences[cacheKey] = next;
            _poolsByKey[key] = next;
            _poolCacheKeys[key] = cacheKey;
            return next;
        }

        PlaybackState? state = await stateStore.GetAsync(key, cancellationToken).ConfigureAwait(false);
        MediaSequence sequence = await CreatePoolAsync(expression, order, minDuration, maxDuration, key, state, cancellationToken).ConfigureAwait(false);
        _sequences[cacheKey] = sequence;
        if (identity is not null)
        {
            _poolsByKey[key] = sequence;
            _poolCacheKeys[key] = cacheKey;
        }

        return sequence;
    }

    // Pools keyed by identity: the sequence currently standing for each, and the cache entry it's under.
    private readonly Dictionary<string, MediaSequence> _poolsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _poolCacheKeys = new(StringComparer.Ordinal);

    private async ValueTask<MediaSequence> CreatePoolAsync(
        QueryExpression expression,
        PlaybackOrder order,
        TimeSpan? minDuration,
        TimeSpan? maxDuration,
        string key,
        PlaybackState? state,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<MediaItem> items = await SearchAsync(expression, cancellationToken).ConfigureAwait(false);

        if (minDuration is { } min)
        {
            items = items.Where(i => i.Duration >= min).ToList();
        }

        if (maxDuration is { } max)
        {
            items = items.Where(i => i.Duration <= max).ToList();
        }

        items = VersionCollapser.Collapse(items, null);
        return MediaSequence.Create(key, order, items, state);
    }

    // ---- The channel's air log ----

    /// <summary>How long an ad that aired on the channel is passed over for others, while others fit.</summary>
    public static readonly TimeSpan AiredWindow = TimeSpan.FromHours(6);

    private PlaybackState? _airLog;

    /// <summary>
    /// When each ad last aired on this channel, across every pool (each block's ad breaks have their own shuffle, and the
    /// same clip can be in several). Times at or after this build's start belong to a plan being replaced, so they're dropped.
    /// </summary>
    public async ValueTask<IReadOnlyDictionary<string, DateTimeOffset>> AiredAsync(CancellationToken cancellationToken)
    {
        if (_airLog is null)
        {
            string key = $"{channel.Id}|aired|commercials";
            PlaybackState? saved = await stateStore.GetAsync(key, cancellationToken).ConfigureAwait(false);
            DateTimeOffset oldest = planStart - AiredWindow;
            _airLog = new PlaybackState
            {
                Key = key,
                Aired = (saved?.Aired ?? []).Where(pair => pair.Value < planStart && pair.Value >= oldest)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            };
        }

        return _airLog.Aired!;
    }

    /// <summary>Notes that <paramref name="id"/> airs on this channel at <paramref name="at"/>.</summary>
    public void RecordAired(string id, DateTimeOffset at)
    {
        if (_airLog?.Aired is { } aired && (!aired.TryGetValue(id, out DateTimeOffset before) || before < at))
        {
            aired[id] = at;
        }
    }

    /// <summary>Saves every sequence's place together (one write of the state file for the whole channel).</summary>
    public async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        List<PlaybackState> states = [.. _sequences.Values.Select(sequence => sequence.ToState())];
        states.AddRange(_wheels.Values.Select(wheel => wheel.Turn));
        if (_airLog?.Aired is { Count: > 0 } aired)
        {
            // Only what's still inside the window from the end of what was planned is worth keeping.
            DateTimeOffset oldest = aired.Values.Max() - AiredWindow;
            states.Add(new PlaybackState
            {
                Key = _airLog.Key,
                Aired = aired.Where(pair => pair.Value >= oldest).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            });
        }

        if (states.Count == 0)
        {
            return;
        }

        await stateStore.SaveAllAsync(states, cancellationToken).ConfigureAwait(false);
    }

    // Shared with the editors (ContentSelectorQuery), so what they list is what a build plays.
    public QueryExpression ResolveExpression(ContentSelector selector, int depth) => ContentSelectorQuery.Expression(config, selector, depth);

    private PlaybackOrder ResolveOrder(ContentSelector selector, int depth)
    {
        if (selector.Order is { } order)
        {
            return order;
        }

        if (depth <= MaxCollectionDepth
            && !string.IsNullOrWhiteSpace(selector.Collection)
            && config.GlobalCollections.TryGetValue(selector.Collection, out ContentSelector? global))
        {
            return ResolveOrder(global, depth + 1);
        }

        return selector.Package is not null ? PlaybackOrder.SeasonEpisode : PlaybackOrder.Shuffle;
    }

    private TitleOrder? ResolveTitleOrder(ContentSelector selector, int depth)
    {
        if (selector.TitleOrder is { } titleOrder)
        {
            return titleOrder;
        }

        if (depth <= MaxCollectionDepth
            && !string.IsNullOrWhiteSpace(selector.Collection)
            && config.GlobalCollections.TryGetValue(selector.Collection, out ContentSelector? global))
        {
            return ResolveTitleOrder(global, depth + 1);
        }

        return null;
    }

    private VersionSelection? ResolveVersions(ContentSelector selector, int depth)
    {
        if (selector.Versions is { IsEmpty: false } versions)
        {
            return versions;
        }

        if (depth <= MaxCollectionDepth
            && !string.IsNullOrWhiteSpace(selector.Collection)
            && config.GlobalCollections.TryGetValue(selector.Collection, out ContentSelector? global))
        {
            return ResolveVersions(global, depth + 1);
        }

        return null;
    }

    /// <summary>
    /// The clip blocks configured for a title, with every clip resolved to a library item. Extras
    /// are ordinary items, so this is a lookup by path rather than anything the pool already found.
    /// </summary>
    public async ValueTask<IReadOnlyList<ResolvedBumper>> GetBumpersAsync(
        ContentSelector selector,
        string title,
        CancellationToken cancellationToken)
    {
        // A collection naming its own blocks for a title replaces the show's own, so one channel can
        // run a themed version without every other channel inheriting it.
        List<BumperBlock> blocks = ResolveIncludes(selector, 0)
            .Where(i => i.Bumpers.Count > 0 && string.Equals(i.Show, title, StringComparison.OrdinalIgnoreCase))
            .SelectMany(i => i.Bumpers)
            .ToList();

        if (blocks.Count == 0 && config.Titles.TryGetValue(title, out TitleDefaults? defaults))
        {
            blocks = defaults.Bumpers;
        }

        if (blocks.Count == 0)
        {
            return [];
        }

        List<ResolvedBumper> resolved = [];

        foreach (BumperBlock block in blocks)
        {
            List<ResolvedClip> clips = [];

            foreach (BumperClip clip in block.Clips)
            {
                MediaItem? item = await GetExtraAsync(clip.Path, cancellationToken).ConfigureAwait(false);

                if (item is not null)
                {
                    clips.Add(new ResolvedClip(item, clip.Episodes));
                }
            }

            if (clips.Count > 0)
            {
                resolved.Add(new ResolvedBumper(block, clips));
            }
        }

        return resolved;
    }

    private async ValueTask<MediaItem?> GetExtraAsync(string path, CancellationToken cancellationToken)
    {
        if (_extras.TryGetValue(path, out MediaItem? cached))
        {
            return cached;
        }

        IReadOnlyList<MediaItem> found = await library
            .SearchAsync(new FieldExpression("path", ComparisonOperator.Equals, [path]), cancellationToken)
            .ConfigureAwait(false);

        MediaItem? extra = found.FirstOrDefault(i => i.Duration > TimeSpan.Zero);
        _extras[path] = extra;
        return extra;
    }

    private readonly Dictionary<string, MediaItem?> _extras = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<ContentSelector, List<ContentInclude>> _timeslotted = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Which of a selector's items may start at <paramref name="at"/>, by their titles' timeslots
    /// (<see cref="ContentInclude.Timeslots"/>, in the channel's time); null when none of its titles has any, so
    /// nothing needs checking.
    /// </summary>
    public Func<MediaItem, bool>? TimeslotFilter(ContentSelector selector, DateTimeOffset at)
    {
        // The selector's entries when any has slots; empty when none does (so the common case costs one lookup).
        if (!_timeslotted.TryGetValue(selector, out List<ContentInclude>? entries))
        {
            List<ContentInclude> all = ResolveIncludes(selector, 0);
            entries = all.Any(include => include.Timeslots.Count > 0) ? all : [];
            _timeslotted[selector] = entries;
        }

        if (entries.Count == 0)
        {
            return null;
        }

        DateTime local = TimeZoneInfo.ConvertTime(at, timeZone).DateTime;
        return item =>
        {
            // A title listed more than once (some seasons here, some there) may play when any of its entries allows it;
            // an entry without slots allows any time.
            bool listed = false;
            foreach (ContentInclude include in entries)
            {
                if (!Names(include, item))
                {
                    continue;
                }

                listed = true;
                if (TitleTimeslot.AnyAllows(include.Timeslots, local))
                {
                    return true;
                }
            }

            return !listed;
        };
    }

    /// <summary>Whether an include entry is the title <paramref name="item"/> belongs to (its show, or the movie itself).</summary>
    private static bool Names(ContentInclude include, MediaItem item)
    {
        if (!string.IsNullOrWhiteSpace(include.Package))
        {
            return string.Equals($"package:{include.Package}", item.SeriesId, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(include.ShowId))
        {
            return string.Equals(include.ShowId, item.SeriesId, StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(include.Show))
        {
            return string.Equals(include.Show.Trim(), item.SeriesName?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return !string.IsNullOrWhiteSpace(include.Movie) && item.Kind == MediaKind.Movie
            && string.Equals(include.Movie.Trim(), item.Title?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Per-title rules live on whichever selector actually names the titles.</summary>
    private List<ContentInclude> ResolveIncludes(ContentSelector selector, int depth)
    {
        List<ContentInclude> includes = [.. selector.Include];

        if (depth <= MaxCollectionDepth
            && !string.IsNullOrWhiteSpace(selector.Collection)
            && config.GlobalCollections.TryGetValue(selector.Collection, out ContentSelector? global))
        {
            includes.AddRange(ResolveIncludes(global, depth + 1));
        }

        return includes;
    }

    private static IReadOnlyList<MediaItem> ApplyDurationBounds(IReadOnlyList<MediaItem> items, ContentSelector selector)
    {
        if (selector.MinDuration is null && selector.MaxDuration is null)
        {
            return items;
        }

        return items
            .Where(i => (selector.MinDuration is not { } min || i.Duration >= min)
                && (selector.MaxDuration is not { } max || i.Duration <= max))
            .ToList();
    }

    private string BuildKey(ContentSelector selector, string scope, QueryExpression expression)
    {
        // Ordering is deliberately not part of the identity: it is still the same collection, so
        // changing how it is ordered should not lose the viewer's place in it. Nor is what a collection holds: a
        // selector that plays a collection is that collection by name, so adding or removing one of its shows keeps
        // every other show's place (the pool changing is handled where the sequence is made).
        string identity = selector.StateKey ?? Fingerprint(
            CollectionIdentity(selector) ?? $"{expression.ToQueryString()}|{selector.MinDuration}|{selector.MaxDuration}");
        return $"{channel.Id}|{scope}|{identity}";
    }

    /// <summary>
    /// What a selector that only plays a collection is, independent of the collection's contents; null for any other
    /// selector (a query or titles of its own, which are its identity).
    /// </summary>
    private static string? CollectionIdentity(ContentSelector selector) =>
        !string.IsNullOrWhiteSpace(selector.Collection) && string.IsNullOrWhiteSpace(selector.Package)
            && string.IsNullOrWhiteSpace(selector.Query) && selector.Include.Count == 0
            ? $"collection:{selector.Collection.Trim().ToLowerInvariant()}|filter:{selector.Filter}|{selector.FilterScope}"
              + $"|exclude:{string.Join(',', selector.ExcludeSeasons)}|{selector.MinDuration}|{selector.MaxDuration}"
            : null;

    /// <summary>
    /// A starting place for a sequence that has no saved state of its own because its key changed (a selector's own
    /// titles were edited, its collection renamed, or it was saved before collections were keyed by name): each show's
    /// place from the most recent sequence on this channel that played the same shows, so they carry on rather than
    /// starting again from the first episode. Null when there's nothing to carry on from.
    /// </summary>
    private async ValueTask<PlaybackState?> InheritAsync(string key, string scope, IReadOnlyList<MediaItem> items, bool rotation,
        PlaybackOrder order, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return null;
        }

        IReadOnlyList<PlaybackState> saved = await stateStore.FindAsync($"{channel.Id}|{scope}|", cancellationToken).ConfigureAwait(false);
        IEnumerable<PlaybackState> others = saved
            .Where(state => state.Key != key && !state.Key.Contains("|title|", StringComparison.Ordinal))
            .OrderByDescending(state => state.UpdatedAt ?? DateTimeOffset.MinValue);

        if (rotation)
        {
            // The most recent rotation sharing at least half of its shows with this one (so an unrelated block's
            // rotation, which happens to share a show, isn't taken for it).
            HashSet<string> titles = new(items.Select(TitleRotation.TitleOf), StringComparer.OrdinalIgnoreCase);
            PlaybackState? from = others.FirstOrDefault(state => state.Titles is { Count: > 0 } shows
                && shows.Keys.Count(titles.Contains) is var shared and > 0
                && shared * 2 >= Math.Min(titles.Count, shows.Count));
            return from is null
                ? null
                : new PlaybackState
                {
                    Key = key,
                    RandomState = from.RandomState,
                    Titles = from.Titles!.Where(pair => titles.Contains(pair.Key))
                        .ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.OrdinalIgnoreCase),
                    TitleCredits = from.TitleCredits is null
                        ? null
                        : from.TitleCredits.Where(pair => titles.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                };
        }

        HashSet<string> ids = new(items.Select(item => item.Id), StringComparer.Ordinal);

        // A shuffle carries on with its cycle: what's left stays left and what played stays played (newcomers are
        // dealt in where the sequence is made), from the most recent shuffle of mostly the same things.
        if (order == PlaybackOrder.Shuffle)
        {
            PlaybackState? cycle = others.FirstOrDefault(state => state.Titles is null && state.Played is not null
                && state.Bag.Concat(state.Played).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } known
                && known.Count(ids.Contains) * 2 >= Math.Min(ids.Count, known.Count));
            return cycle is null
                ? null
                : new PlaybackState
                {
                    Key = key, Bag = [.. cycle.Bag], Played = [.. cycle.Played!], RandomState = cycle.RandomState,
                    PoolFingerprint = cycle.PoolFingerprint, LastItemId = cycle.LastItemId
                };
        }

        // Random keeps nothing; an ordered run carries on after the last thing it played, wherever that now sits.
        if (order == PlaybackOrder.Random)
        {
            return null;
        }

        PlaybackState? last = others.FirstOrDefault(state => state.Titles is null && state.LastItemId is { } id && ids.Contains(id));
        return last is null ? null : new PlaybackState { Key = key, LastItemId = last.LastItemId, RandomState = last.RandomState };
    }

    private static string Fingerprint(string text) => DeterministicRandom.Hash(text).ToString("x16");
}
