# YAML reference

**`config/schedule.yaml`** defines global defaults, reusable collections, per-title bumpers, and channels. The Web UI writes the same format.

## Edit and validate

1. Open **YAML**.
2. Select **Load current edits** or **Load from disk**.
3. Edit the document.
4. Select **Apply to editor** and resolve validation errors.
5. Select **Save changes**.

**Apply to editor** stages changes; it does not write the file. For scripts, use [**`POST /api/config/validate`**](rest-api.md#validate-and-save-yaml) before saving.

## Minimal channel

```yaml
settings:
  time_zone: UTC
  horizon: 48h
  rebuild_interval: 1h
  seed: schedularrtv

channels:
  - id: movies
    name: Movie Channel
    number: 1
    base_rotation:
      query: "kind == 'Movie'"
      order: shuffle
```

This channel plays matching movies back to back. It needs matching media in an enabled library.

## Document structure

| Section | Purpose |
| --- | --- |
| **`settings`** | Global time zone, horizon, seed, excluded libraries, break defaults, and plugin settings |
| **`global_collections`** | Named selectors reused by channels and blocks |
| **`packages`** | Wrapper shows assembled from library clips or time ranges |
| **`titles`** | Per-show intro and outro defaults, keyed by series name |
| **`channels`** | Channel definitions |

Keys use **snake_case**. Durations use units such as **`500ms`**, **`10s`**, **`30m`**, and **`48h`**; quote clock times such as **`"20:00"`** and date strings such as **`"12-25"`**.

## Channel fields

| Field | Purpose |
| --- | --- |
| **`id`** | Unique channel identifier used by state and API routes |
| **`uid`** | Written by the app; leave it alone. It stays the same when `id` changes, so another channel's generated promos or overlays taken `from` this one, its voice-over takes and where its rotations are up to all follow the new id. Blocks have one too, so Archive Follow's block mapping and block voice-over takes follow a block's new name. Change `id` or a block's `name` in the file and the same happens when it's loaded. |
| **`name`** | Display name |
| **`number`** | Unique positive channel number |
| **`group`**, **`logo`** | Playlist grouping and logo URL |
| **`time_zone`** | Override of the global time zone |
| **`base_rotation`** | Selector for unclaimed time |
| **`pad_to_nearest`** | Grid interval; omitted for back-to-back programming |
| **`max_break`** | Total grid time available for mid-rolls and the trailing break combined; may relax grid alignment |
| **`min_time_between_breaks`** | Least time from one break's end to the next break's start (e.g. `15m`); shorter programmes play back to back until then. Mid-rolls don't count. Blocks can override it |
| **`stack_to_fill`** | Additional whole episodes of the same show within a slot |
| **`schedule_start`** | Explicit grid anchor as a date-time with offset |
| **`auto_temporal_tags`** | Seasonal commercial matching |
| **`interstitials`**, **`mid_roll`** | Break content and placement |
| **`anchors`**, **`blocks`** | Fixed starts and programming windows |
| **`themes`** | Annual or one-off programming for a day, week, month, custom number of days or date range |
| **`always_on`** | Continuous playback rather than on-demand streaming |
| **`always_on_counts_as_watched`** | Watched-only plugin behavior for a continuous channel; defaults to true |
| **`encoding`** | Per-channel ErsatzTV hardware, height, and bitrate overrides |
| **`viewer_aware`** | Audience-weighted scheduling |
| **`plugins`** | Plugin-owned settings keyed by plugin ID |

**`tvg_id`** is derived as `schedularrtv.<number>`; do not author it.

## Collections and selectors

```yaml
global_collections:
  cartoons:
    query: "kind == 'Episode' AND genre:'Animation'"
    title_order: shuffle
    order: season_episode
    exclude_seasons: [0]

channels:
  - id: cartoons
    name: Cartoons
    number: 2
    pad_to_nearest: 30m
    stack_to_fill: true
    base_rotation:
      collection: cartoons
```

| Selector field | Behavior |
| --- | --- |
| **`collection`** | Reference to a key in `global_collections` |
| **`package`**, **`segments`** | Named package show; set `segments: true` for individual features |
| **`query`** | Inline library query |
| **`include`** | Explicit show, movie, season, or episode picks; the visual editor generates these |
| **`filter`** | Additional query |
| **`filter_scope: collection`** | Filter within the selected pool; default |
| **`filter_scope: library`** | Search the full library instead of the selected pool |
| **`order`** | `chronological`, `random`, `shuffle`, `season_episode`, or `drop` |
| **`drop`** | Drop cadence for `order: drop` (days or every, time, count, release order, repeats); see [Drop new episodes](scheduling.md#drop-new-episodes-on-a-schedule) |
| **`title_order`** | Separate title rotation from episode ordering |
| **`min_duration`**, **`max_duration`** | Runtime limits |
| **`exclude_seasons`** | Seasons excluded unless explicitly selected |
| **`versions`** | Alternate-version selection |
| **`state_key`** | Explicit identity for persisted playback state |

An omitted **`order`** inherits from a referenced collection, otherwise defaults to shuffle. Each **`include`** entry can set its own **`order`**, **`weight`** and **`drop`**, so one show can drop new episodes inside a shuffled collection.

A show's **`include`** entry picks its seasons one of two ways: **`seasons: [1, 2]`** plays only those, and **`exclude_seasons: [5]`** plays every season but those, so seasons added to the library later join the rotation without being picked. (In the editor, the show's **Seasons…** popup has a **Ticked seasons are** choice for this.) When both are set, `seasons` wins; picked **`episodes`** win over either.

A show or movie entry's **`timeslots`** limit when it's considered for a programme, in the channel's time zone. Outside every slot, the collection's other titles play instead. Inside a slot it's considered as usual, which doesn't mean it's guaranteed to air. With no slots it can play any time.

```yaml
include:
  - show: Saturday Morning Toons
    timeslots:
      - days: [Saturday, Sunday]   # empty or left out: every day
        start: "07:00"             # left out: from midnight
        end: "12:00"               # left out: until midnight; earlier than start runs past midnight
  - show: Late Night Anime
    timeslots:                     # one slot per day gives each day its own times
      - days: [Friday]
        start: "22:00"
        end: "02:00"
      - days: [Saturday]
        start: "23:00"
        end: "03:00"
```

If nothing in a block may play at a moment, the slots are set aside rather than leave the time to adverts.

```yaml
include:
  - show: Rugrats
    exclude_seasons: [0, 9]   # no specials, no season 9; everything else, including new seasons
```

See [Query language](scheduling.md#query-language) for fields and operators.

## Package shows

Define reusable `packages` at the top level. Use a library item ID or an exact library path for every source, including opening, replacement and closing clips. All positions are absolute offsets within the original file. `end` is exclusive and defaults to the end of the file.

```yaml
packages:
  Cartoon Club:
    intro: /media/club/open.mp4
    credits: /media/club/close.mp4
    episodes:
      - season: 1
        number: 1
        title: Three adventures
        parts:
          - source: /media/cartoons/one.mp4
            title: The chase
            end: 7m
            intro: condensed
            intro_end: 30s
            keep_intro: 5s
            credits_start: 410s
          - source: /media/club/host.mp4
            link: true
          - source: /media/cartoons/one.mp4
            title: At the beach
            start: 7m
            end: 14m
          - source: /media/cartoons/two.mp4
            intro: replace
            intro_end: 25s
            replacement: /media/club/sting.mp4
channels:
  - id: cartoons
    name: Cartoons
    number: 2
    base_rotation:
      package: Cartoon Club
    interstitials:
      show_chance: 100
      shows:
        package: Cartoon Club
        segments: true
        order: shuffle
```

`season` and `number` are positive and unique as a pair. An episode can override `intro` and `credits` with its own clips. Without `title`, its guide title uses the feature names. Package selectors default to `season_episode`.

To mix a package with other titles, use `package` inside `include`. As with a library series, you can pick `seasons` or `episodes`, or omit both for the whole show:

```yaml
global_collections:
  Saturday:
    title_order: ordered
    order: season_episode
    include:
      - package: Cartoon Club
        seasons: [1]
      - show: Another Show
```

The editor saves Easy mode choices in `recipe`. A `target_duration` such as `22m` sets a soft runtime target including opening and closing clips. When omitted, `segments_per_episode` controls the count instead. These choices apply when generating episodes in the editor. The scheduler plays the explicit `episodes` list so manual edits survive rescans. An **interlude** in the editor is stored as `link: true`.

Part `intro` modes: `full` (default), `skip`, `condensed` (keep the first `keep_intro` of the selected range) and `replace` (play `replacement`). All except `full` require `intro_end`. `credits_start` moves the tail through `end` to the collected credits before the closing clip. With `segments: true`, those credits stay with the individual feature and `link: true` material is excluded.

## Blocks and anchors

Add this fragment inside a channel:

```yaml
anchors:
  - name: Noon show
    time: "12:00"
    count: 2
    show:
      query: "show:'Rugrats'"
      order: season_episode

blocks:
  - name: Saturday night
    time: "20:00"
    end_time: "23:00"
    days: [Saturday]
    shows:
      - collection: cartoons

  - name: Christmas
    time: "00:00"
    end_time: "23:59"
    schedule:
      date: "12-25"
      repeat: yearly
    shows:
      - query: "title CONTAINS 'christmas'"
        order: shuffle
```

**`time`** without **`end_time`** creates an anchor slot. A window can cross midnight, and **`blocks[].anchors`** adds fixed starts inside it; see [Layer precedence](scheduling.md#layer-precedence).

### Wheel shows

Set `wheel: true` on a channel or nested block anchor with at least two selectors. This example rotates through three series on successive Sundays:

```yaml
anchors:
  - name: Sunday detectives
    time: "20:00"
    days: [Sunday]
    wheel: true
    umbrella_title: Mystery Night
    shows:
      - include: [{show: Columbo}]
        order: season_episode
      - include: [{show: McCloud}]
        order: season_episode
      - include: [{show: McMillan & Wife}]
        order: season_episode
```

Each entry in `shows` gets one turn, even if it selects a whole collection. `count` defaults to 1; larger values take consecutive items from the same selector. Empty selectors are skipped. The next turn and episode progress are saved per slot (parent, anchor name, time and days). `umbrella_title` is optional and changes the guide listing without changing the underlying media.

## Themed programming

Add `themes` to a channel. Each `programming` entry is a standard selector and can use a collection, picked titles, a package or a query.

```yaml
themes:
  - name: Shark Week
    period: week
    start: "2027-07-11"
    yearly: false
    programming:
      query: "(kind == 'Episode' OR kind == 'Movie') AND (title:'shark' OR plot:'shark' OR show CONTAINS 'shark' OR tag:'shark')"
  - name: Movie Month
    period: month
    start: "2027-11"
    yearly: true
    programming:
      query: "kind == 'Movie'"
      order: shuffle
  - name: Action Day
    period: day
    start: "2027-03-24"
    yearly: true
    keep_anchors: true
    programming:
      query: "(kind == 'Episode' OR kind == 'Movie') AND genre:'Action'"
  - name: Winter break
    period: range
    start: "2027-12-26"
    end: "2028-01-02"
    programming:
      query: "genre:'Family'"
```

`period` defaults to `day`. `week` covers the Sunday through Saturday containing `start`, recalculated each year. To choose a week of a month, use `period: week`, `start: "2027-11"` and `week_of_month: 2` for the week starting on November's second Sunday. Use 1–5 or `-1` for the last Sunday. Annual fifth-week themes skip years without a fifth Sunday in that month.

`month` covers the whole calendar month. Use `period: days` with `days: 7` for seven days starting on the specified date (1–365 days supported), or `period: range` with `start` and `end` for inclusive calendar dates.

`yearly` defaults to true. Repeats begin with the chosen year and can cross New Year. An annual range must finish before the next anniversary. A February 29 start only occurs in leap years. Set `yearly: false` for a one-off event, including a longer multi-year range.

Give enabled themes unique names. The first playable theme in list order wins an overlap. `enabled: false` pauses a theme. `keep_anchors` defaults to false and applies to channel and nested anchors, including wheels. A theme has separate playback progress and replaces ordinary blocks, base rotation and holiday rules, below Archive Follow. The guide lists the theme name as a category.

## Holidays

A channel's **`holidays`** narrow what its blocks and base rotation play to holiday episodes on certain days of the year (see [Play holiday episodes for a season](web-ui-scheduling.md#play-holiday-episodes-for-a-season)):

```yaml
holidays:
  - name: Christmas
    dates: week_of          # the Sunday-to-Saturday week holding `date`
    date: "12-25"
    weeks_before: 1
    query: "plot:'christmas' OR plot:'xmas'"
    minimum_shows: 3        # fewer: the rest is filled in
    fallback: winter_specials   # a collection; omit for the usual episodes
  - name: May Day
    dates: range            # the default
    start: "05-01"
    end: "05-05"
    weeks_after: 1
    query: "plot CONTAINS 'may day'"
    global: true            # search the whole library
    order: season_episode   # holiday episodes shuffle unless set
    enabled: false
```

The first enabled holiday whose days hold a programme's start applies to it.

Holidays whose dates move each year are worked out for each year, with no internet lookup:

```yaml
holidays:
  - name: Thanksgiving
    dates: nth_weekday
    month: 11
    weekday: Thursday
    ordinal: 4              # 1 to 4, or -1 for the last; 1 if left out
    length: 4               # Thursday to Sunday; 1 if left out
    query: "plot:'thanksgiving'"
  - name: Canadian Thanksgiving
    dates: nth_weekday
    month: 10
    weekday: Monday
    ordinal: 2
    span: long_weekend      # Friday to Monday
    query: "plot:'thanksgiving'"
  - name: Easter
    dates: easter
    easter_offset: -2       # days from Easter Sunday: -2 Good Friday, -47 Mardi Gras, 49 Pentecost
    span: week              # the Sunday-to-Saturday week holding the day, instead of `length`
    orthodox: false         # true for the Orthodox Easter
    query: "plot:'easter'"
```

**`span`** is `days` (the default: `length` days from the day), `week` (Sunday to Saturday) or `long_weekend`: Friday to Monday around the nearest weekend, stretched to take in the day when it falls mid-week (a Thursday runs Thursday to Monday).

`weeks_before` and `weeks_after` work with these too.

Top-level **`global_holidays`** take the same fields and apply to every channel, after the channel's own (a channel holiday on the same days wins). A channel sets **`ignore_global_holidays: true`** to leave them off:

```yaml
global_holidays:
  - name: Halloween
    start: "10-01"
    end: "10-31"
    query: "plot:'halloween'"

channels:
  - id: news
    ignore_global_holidays: true
```

## Breaks

Add this fragment inside a channel, or put **`interstitials`** under **`settings`** for defaults:

```yaml
interstitials:
  max_shows_per_slot: 1
  show_chance: 70
  shows:
    query: "collection:'Shorts'"
    max_duration: 5m
    order: shuffle
  commercials:
    query: "tag:'Commercials'"
    strict_fit: true
    max_item_duration: 3m
    max_repeats_per_break: 1
  filler:
    query: "tag:'Bumpers' OR tag:'StationID'"
    trimmable: true
    fallback: true

mid_roll:
  mode: auto
  target_segment: 15m
  min_segment: 8m
  chapter_tolerance: 4m
  max_break_length: 3m
```

Break tiers inherit from **block → channel → global defaults**. **`show_chance`** uses a percentage from `0` to `100`; **`max_shows_per_slot: 0`** disables shorts.

**`mid_roll.mode`** accepts `none`, `chapters`, or `auto`. See [Mid-roll breaks](scheduling.md#mid-roll-breaks) for timing behavior.

## Plugin sections

Plugin settings use the plugin ID at the applicable scope:

```yaml
settings:
  plugins:
    promos:
      enabled: true
      lookahead: 12h
      max_per_break: 2

channels:
  - id: movies
    name: Movies
    number: 1
    base_rotation:
      query: "kind == 'Movie'"
    plugins:
      credit-squeeze:
        enabled: true
        style: side_by_side
        side: right
        split_percent: 60
```

Each plugin defines its own fields and override rules. Application-level plugin settings belong in **`settings.json`**, under **`Plugins:<id>`**; disabling a plugin keeps its schedule sections.

## Reference and recovery

The [example schedule](../src/SchedularrTV.Service/config/schedule.example.yaml) combines collections, anchors, blocks, commercials, and promos. The [configuration models](../src/SchedularrTV.Core/Configuration) define additional fields.

**Backups** restores earlier schedule versions. Changing **`settings.seed`** reshuffles deterministic rotations; **Start this channel over** resets one channel's playback positions.
