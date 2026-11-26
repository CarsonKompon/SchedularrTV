# ErsatzTV integration

**ErsatzTV Next** transcodes and streams schedules published by SchedularrTV. Integration uses lineup, playout, and XMLTV files.

## Manage the process

1. Open **App settings → ErsatzTV Next**.
2. Enable **Start and stop ErsatzTV Next together with the scheduler**.
3. Select the executable and **Lineup folder**.
4. Save and wait for the first schedule publication.
5. Select **Check guide** and test a channel's play button.

The managed process starts after playouts exist, restarts after failure or lineup changes, and stops with the scheduler. Its output goes to **`logs/server.log`**.

Managed channels automatically use the app's resolved **ffmpeg** and **ffprobe** paths, including Homebrew installations on Intel and Apple Silicon Macs launched from Finder. These paths are published in generated overlays for existing channels as well as new ones; changing a tool path updates the overlay and restarts managed ErsatzTV on publication. `ErsatzTv:FfmpegPath` and `ErsatzTv:FfprobePath` can override the app defaults. Unmanaged installations keep their own channel tool paths, since they may run on another computer or in a container.

## Use an unmanaged process

Set **Lineup folder** to the directory containing the lineup ErsatzTV actually opens. Start ErsatzTV with **`ersatztv <lineup>`**:

```sh
ersatztv /srv/schedularrtv/etv/config/lineup.json
```

ErsatzTV reads the channel list at startup; restart it after channel-list or encoding-overlay changes. Existing-channel playout updates are read live.

## Watch and check the guide

| Resource | Default URL |
| --- | --- |
| **Playlist** | `http://localhost:8409/channels.m3u` |
| **Guide** | `http://localhost:8409/xmltv.xml` |
| **Channel stream** | `http://localhost:8409/channel/{number}.m3u8` |

The **Channels** play button proxies a live preview through SchedularrTV. It counts as a viewer; non-native HLS playback loads **hls.js** from jsDelivr.

**Check guide** tests the playlist and XMLTV response. If listings exist there but not in Jellyfin, verify Jellyfin's guide source and run **Dashboard → Scheduled Tasks → Refresh Guide**.

## Keep a channel running

Enable **Playback → Play around the clock (24/7)**, or set **`always_on: true`** on the channel. The scheduler requests playlists every 20 seconds to keep ErsatzTV encoding without downloading video.

**`always_on_counts_as_watched`** defaults to `true` for watched-only rendering features; set it to `false` to exclude the keepalive from those decisions. Keepalives never count as direct viewers in statistics.

Continuous playback consumes resources without viewers. Only schedule-defined channels support this setting; external IPTV and streamer channels remain on demand.

## Encoding and hardware acceleration

**App settings → Video encoding → ErsatzTV channels** controls the default encoder, picture size, and bitrate. Channel **Playback → Encoding** overrides individual fields.

```yaml
encoding:
  hardware: none
  height: 720
  bitrate_kbps: 3000
```

The default standard profile uses software encoding at **1080p, 6000 kbps**; low-power defaults use **720p, 3000 kbps**. Available hardware choices depend on ErsatzTV and the installed GPU.

SchedularrTV writes generated encoding overlays referenced by the lineup. They override matching hardware, height, and bitrate values in **`channel.json`**; other hand-edited channel settings remain effective.

Changing these overlays restarts managed ErsatzTV and briefly interrupts viewers. IPTV preserves source dimensions where known; streamer output follows the live-page encoding dimensions.

On NVIDIA (`cuda`) channels the overlay also disables two of ErsatzTV's filters that put a green line along the bottom of the picture; each step is done in software instead, with decoding, scaling and encoding still on the card:

- `pad_cuda`, which left the line under letterboxed and pillarboxed programmes.
- `overlay_cuda`, used for graphics (overlays, screen bugs, burned-in picture subtitles). From the start of a programme it made the stream 1920x1088 with the extra 8 rows green ([ffmpeg #11674](https://trac.ffmpeg.org/ticket/11674)). Overlaying in software costs some processor time, on programmes that carry graphics.

Filters a channel's own `channel.json` disables are kept.

## Audio and subtitles

Channel **Playback → Audio and subtitles** picks each programme's audio track and adds subtitles:

```yaml
tracks:
  audio_languages: [ja, en]      # first one the file has; otherwise the file's default audio
  subtitles: selectable          # off, selectable (a track viewers turn on), or burn_in
  subtitle_languages: [en]       # blank: the audio languages
  only_for_foreign_audio: true   # programmes already in English get only a forced (signs) track
  avoid_hearing_impaired: true   # prefer non-SDH subtitles
```

Languages can be names or ISO 639 codes (`English`, `en`, `eng`). Both subtitles inside the file and subtitle files beside it (`Episode.en.srt`, `Episode.en.forced.srt`, `Episode.en.sdh.srt`) are used.

- **Selectable** carries subtitles as a WebVTT track in the HLS stream (ErsatzTV's `convert` mode). Only text subtitles (SRT, ASS, WebVTT) can be carried; programmes with only picture subtitles (PGS, DVD) go without.
- **Burn in** draws them into the picture for every viewer, text or picture subtitles alike, and re-encodes video even on passthrough channels.

Tracks are read with ffprobe from the files SchedularrTV can see, just before a schedule is published, and kept in `state/track-probe-cache.json` until a file changes. Files only ErsatzTV can reach (another machine, without a shared path) play their default tracks. Changing the subtitle setting rewrites the channel's encoding overlay, which restarts ErsatzTV.

## Path mappings and guide options

### Jellyfin on another computer — no shared drive required

For the usual setup where SchedularrTV starts and stops ErsatzTV on the same computer, enter the remote Jellyfin server's address and API key in **App settings → Jellyfin**. Videos unavailable on the scheduler computer automatically stream from Jellyfin over HTTP. No SMB/NFS share or path mapping is required. After upgrading an existing installation, restart and rebuild the schedule so library items carry their Jellyfin playback identity.

SchedularrTV relays the original file with byte-range support for seeking; ErsatzTV still handles channel encoding and scheduled mid-roll in/out points. The Jellyfin API key is sent only to Jellyfin in an authentication header. Generated playouts contain protected, item-specific relay URLs instead of the key. Keep both servers running during playback.

Existing local files and explicit path mappings take precedence. Plugins that analyze or render local files still need access to those files; HTTP channel playback does not make remote media available as local files. Remote-file playback currently uses ErsatzTV's default audio/subtitle selection rather than the local track-probing preferences.

If ErsatzTV runs separately on another machine or in a container, set **`ErsatzTv:JellyfinStreamBaseUrl`** to the scheduler's address reachable from that installation (for example `http://192.168.1.20:5252`) to enable this fallback. Otherwise unmanaged installations continue using their existing media paths.

Merge required options into **`settings.json`**:

```json
{
  "ErsatzTv": {
    "PathMappings": [
      { "From": "/media", "To": "D:\\Media" }
    ],
    "GuideMode": "Programs",
    "LocalArtworkBaseUrl": "http://192.168.1.20:5252"
  }
}
```

| Option | Purpose |
| --- | --- |
| **`PathMappings`** | Translate library media paths to paths visible to ErsatzTV |
| **`GuideMode: Programs`** | Extend programme listings over trailing breaks; default |
| **`GuideMode: All`** | List individual commercials and bumpers for diagnostics |
| **`ArtworkBaseUrl`** | Player-reachable Jellyfin artwork address |
| **`LocalArtworkBaseUrl`** | Player-reachable scheduler address for local artwork |
| **`WriteLineup`** | Generate the lineup; default true |

Live-source plugins also need their own **Stream address** when ErsatzTV runs on another computer or in a container. Generated graphics and rendered clips must be readable by ErsatzTV.

## Output ownership

The default output root is **`<data folder>/etv/config`**.

| Path | Ownership |
| --- | --- |
| **`lineup.json`** | Generated channel list; manual edits overwritten |
| **`channels/{number}/playout/{start}_{finish}.json`** | Generated timeline |
| **`xmltv/{tvg_id}.xml`** | Generated programme fragment |
| **`channels/{number}/channel.json`** | Created once; schema migration can update it |
| **`overlays/`** | Generated encoding overrides |
| **`hls/`** | ErsatzTV stream segments |

Trimmed filler uses source out-points. **Padding** becomes black video and silence; supported **`ersatztv.graphics`** annotations become graphics layers.

## Channel config versions

Older channel files can cause **missing schema version** errors while guide generation still works. Publication migrates generated channel files to **`https://ersatztv.org/channel/version/0.1.0`**, retaining **`channel.json.bak`**.

The migration also changes legacy **`"format": null`** to **`"mode": "copy"`**. With **`WriteLineup: false`**, maintain your own lineup and channel schema versions.

## Performance

Open **Performance** to see where CPU and memory go, sampled every five seconds over fifteen minutes. The charts and the **Where it's going** table break usage down by plugin and job (**Auto Chapters – Chapter detection**, **Generated Promos – Generating promo**, **Local AI – Whisper transcribing**, a live channel's browser or encoder), with each one's peak and when it happened; work one plugin does for another shows what it was for. **Recent work** lists every job of the last fifteen minutes with how long it took and its average and peak CPU, so a hitch can be matched to what ran at the time. **By group** switches the charts back to **SchedularrTV**, **ErsatzTV**, and **Helpers**. Supported NVIDIA metrics use **nvidia-smi**.

Programs a plugin starts are measured exactly. Work done inside SchedularrTV itself (Whisper, the built-in AI writer, drawing promo frames) can't be measured on its own, so it's estimated as the app's CPU above its usual idle level, shared between the jobs running at the time.

### Channels on air come first

Background work never competes on equal terms with the channels being watched:

- Programs started for work made ahead of time (promo and credit-squeeze renders, Auto Chapters, credits OCR, overlay animations, voice-overs, library and track probing) run **below normal priority**, so the operating system hands the processor to ErsatzTV's live encodes whenever both want it.
- Rendered clips default to **half the processor's threads** (at least two) and the **veryfast** preset. Set **App settings › Video encoding › Rendered clips** to change either.
- While someone is tuned in, **Auto Chapters** analyses only programmes for the channels being watched; the library backlog and other channels' programmes wait until they stop. Channels kept on 24/7 don't count, since they never stop.

The **24/7** advice on the Performance page names the always-on channels and estimates what they cost between them around the clock.

**`GET /api/performance`** exposes the same current measurements (each sample's **`sources`**), the **`recentWork`** list, and advice. See [Troubleshooting](troubleshooting.md#reduce-cpu-usage) for encoding adjustments.
