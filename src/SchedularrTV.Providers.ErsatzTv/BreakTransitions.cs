using System.Globalization;
using System.Text.Json.Nodes;
using SchedularrTV.Core.Configuration;
using SchedularrTV.Core.Scheduling;

namespace SchedularrTV.Providers.ErsatzTv;

/// <summary>Replace just the edges of seekable media with short FFmpeg sources. The guide,
/// original files, programme timing and the intervening normal playout items stay intact.</summary>
internal static class BreakTransitions
{
    internal static bool Enabled(ChannelSchedule schedule) =>
        schedule.BreakTransition is { Mode: not BreakTransitionMode.None, Fade.Ticks: > 0 };

    internal static IEnumerable<(ScheduleEntry Entry, ScriptSource? Script)> Apply(
        IEnumerable<ScheduleEntry> playable, ChannelSchedule schedule, ErsatzTvOptions options,
        IReadOnlyDictionary<string, IReadOnlyList<MediaStream>>? streams, IPlaybackUrlResolver? urls)
    {
        if (!Enabled(schedule))
        {
            foreach (var entry in playable) yield return (entry, null);
            yield break;
        }

        var settings = schedule.BreakTransition!;
        var encoding = ErsatzTvEncoding.Resolve(options.Encoding, schedule);
        var tracks = ErsatzTvTracks.For(schedule);
        var entries = playable.ToArray();
        // Both neighbours of a short bumper may need an edge. Budget from its
        // original duration so the second fade isn't shortened by the first.
        var edgeBudget = entries.Select(e => TimeSpan.FromTicks(e.Duration.Ticks / 2)).ToArray();
        var before = new Dictionary<int, (ScheduleEntry, ScriptSource)>();
        var after = new Dictionary<int, (ScheduleEntry, ScriptSource)>();

        Input? Resolve(ScheduleEntry entry)
        {
            if (entry.Item is not { } item || PlayoutPublisher.IsLive(item)) return null;
            var path = item.Path;
            var address = urls?.Resolve(item, options) ?? (string.IsNullOrWhiteSpace(path) ? null :
                PlayoutPublisher.IsHttp(path) ? path : PlayoutPublisher.MapPath(path, options.PathMappings));
            if (string.IsNullOrWhiteSpace(address)) return null;
            string? audio = "a:0";
            if (path is not null && streams?.TryGetValue(path, out var found) == true)
            {
                var selected = tracks is null ? null : TrackChooser.Choose(found, tracks).Audio;
                audio = (selected ?? found.FirstOrDefault(s => s.Kind == MediaStreamKind.Audio))?.Index.ToString(CultureInfo.InvariantCulture);
            }
            return new(address, audio);
        }

        int previous = -1;
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Kind == ScheduleEntryKind.Padding) continue;
            int j = previous;
            previous = i;
            if (j < 0) continue;
            var left = entries[j];
            var right = entries[i];
            bool intoBreak = left.Kind == ScheduleEntryKind.Program;
            if (intoBreak == (right.Kind == ScheduleEntryKind.Program)
                || left.Source is "block start" or "block end" || right.Source is "block start" or "block end"
                || Resolve(left) is not { } a || Resolve(right) is not { } b) continue;

            // Never blend across a real black interval. Fade each edge separately instead.
            bool cross = settings.Mode == BreakTransitionMode.Crossfade && left.End == right.Start;
            var fade = TimeSpan.FromTicks(Math.Min(settings.Fade.Ticks, Math.Min(edgeBudget[j].Ticks, edgeBudget[i].Ticks)));
            if (fade < TimeSpan.FromMilliseconds(50)) continue;
            var tail = fade;
            var head = fade;
            if (cross)
            {
                // Overlap costs one fade's worth of airtime. Stretch only a short handle
                // of the spot (pitch preserved), never the show or the whole commercial.
                var handle = TimeSpan.FromTicks(Math.Min(edgeBudget[intoBreak ? i : j].Ticks, fade.Ticks * 3));
                if (intoBreak) head = handle;
                else tail = handle;
            }
            var outgoing = left with { Start = left.End - tail, InPoint = left.InPoint + left.Duration - tail, Duration = tail };
            var incoming = right with { Duration = head };
            entries[j] = left with { Duration = left.Duration - tail, IsTrimmed = true };
            entries[i] = right with { Start = right.Start + head, Duration = right.Duration - head, InPoint = right.InPoint + head, IsTrimmed = true };
            if (cross)
            {
                after[j] = (outgoing with { Duration = tail + head },
                    Render(options, encoding, fade, false, (a, outgoing), (b, incoming)));
            }
            else
            {
                after[j] = (outgoing, Render(options, encoding, fade, false, (a, outgoing)));
                before[i] = (incoming, Render(options, encoding, fade, true, (b, incoming)));
            }
        }
        for (int i = 0; i < entries.Length; i++)
        {
            if (before.TryGetValue(i, out var intro)) yield return intro;
            if (entries[i].Duration >= TimeSpan.FromMilliseconds(1)) yield return (entries[i], null);
            if (after.TryGetValue(i, out var outro)) yield return outro;
        }
    }

    private sealed record Input(string Address, string? Audio);
    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static string Seconds(TimeSpan span) => Number(span.TotalSeconds);

    private static ScriptSource Render(ErsatzTvOptions options, EffectiveEncoding encoding, TimeSpan fade,
        bool fadeIn, params (Input Input, ScheduleEntry Part)[] parts)
    {
        bool cross = parts.Length == 2;
        string d = Seconds(fade);
        string size = $"{encoding.Width}:{encoding.Height}";
        string fps = encoding.FrameRate ?? "30";
        List<string> args = ["-nostdin", "-hide_banner", "-loglevel", "error"];
        List<string> filters = [];
        for (int i = 0; i < parts.Length; i++)
        {
            var (source, part) = parts[i];
            args.AddRange(["-ss", Seconds(part.InPoint), "-t", Seconds(part.Duration), "-i", source.Address]);
            var length = cross && part.Kind != ScheduleEntryKind.Program ? part.Duration + fade : part.Duration;
            string speed = Number(part.Duration.TotalSeconds / length.TotalSeconds);
            string time = Seconds(length);
            filters.Add($"[{i}:v:0]setpts=(PTS-STARTPTS)/{speed},scale={size}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
                $"pad={size}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p,tpad=stop_mode=clone:stop_duration={time},trim=duration={time}[v{i}]");
            string audio = source.Audio is null ? "anullsrc=r=48000:cl=stereo" :
                $"[{i}:{source.Audio}]asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,atempo={speed},apad";
            filters.Add($"{audio},atrim=duration={time}[a{i}]");
        }
        if (cross)
        {
            string offset = parts[0].Part.Kind == ScheduleEntryKind.Program ? "0" : Seconds(parts[0].Part.Duration);
            filters.Add($"[v0][v1]xfade=transition=fade:duration={d}:offset={offset},format=yuv420p[v]");
            filters.Add($"[a0][a1]acrossfade=d={d}[a]");
        }
        else
        {
            string direction = fadeIn ? "in" : "out";
            filters.Add($"[v0]fade=t={direction}:d={d}[v]");
            filters.Add($"[a0]afade=t={direction}:d={d}[a]");
        }
        args.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[v]", "-map", "[a]",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ar", "48000", "-ac", "2",
            "-muxdelay", "0", "-f", "mpegts", "pipe:1"]);
        return new ScriptSource
        {
            Command = options.ManageProcess && !string.IsNullOrWhiteSpace(options.FfmpegPath) ? options.FfmpegPath : "ffmpeg",
            Args = args,
            IsLive = false,
            ProbeHint = new JsonObject
            {
                ["format_name"] = "mpegts",
                ["video"] = new JsonArray(new JsonObject { ["stream_index"] = 0, ["codec"] = "h264", ["width"] = encoding.Width,
                    ["height"] = encoding.Height, ["pix_fmt"] = "yuv420p", ["frame_rate"] = fps }),
                ["audio"] = new JsonArray(new JsonObject { ["stream_index"] = 1, ["codec"] = "aac", ["channels"] = 2 })
            }
        };
    }
}
