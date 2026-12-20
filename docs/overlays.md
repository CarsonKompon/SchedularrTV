# Overlays

**Overlays** adds logos, lower thirds, captions, and timed graphics to programmes. ErsatzTV Next composites them during encoding.

## Add an overlay

1. Install **Overlays** from the scheduler's release and restart.
2. Verify ErsatzTV Next supports graphics layers.
3. Open a channel's **Overlays** tab.
4. Choose the channel or block under **Settings for**.
5. Select **Add overlay** and choose a preset. Hover over a preset for a description.
6. Edit its design, timing, and programme/break scope.
7. Select **Save changes** and test the live channel.

Presets include logo and text screen bugs, lower thirds, coming-up graphics, rating badges, and a blank design. Lower entries in the list draw above earlier entries.

## Countdown timer

Choose **Add overlay → Countdown timer** for a corner graphic with an editable title, timer and banner. Or use **Countdown** in the canvas toolbar to add a timer text layer to an existing design.

- **Next show** counts down to the next scheduled programme. Breaks, intros, outros and returns from mid-roll breaks don't start a new countdown.
- **Next premiere** looks past regular programmes to the next first airing marked new by a `drop` order.
- **Show up to (hours before)** limits the whole design, including the banner. Enter `0.5` for the last 30 minutes or `2` for two hours. On-air timing and conditions can narrow this further. With no matching programme in the schedule the design stays hidden.
- Choose `HH:MM:SS` or total minutes and seconds. All timer text in one design shares the same target. The editor uses a sample time; scrub the timeline to see it tick.
- For artwork beside the clock, configure `show_art` under **Overlay settings → Variable images**. Its **Countdown target** selector follows the chosen show even if a premiere is several programmes away. The preview uses the first upcoming sample show.

Countdown designs use a seekable transparent canvas rendered at one frame per second, including any keyframed movement. They need FFmpeg and an ErsatzTV Next build supporting `kind: canvas`. The overlay stays hidden until the render is ready. To prepare before anyone tunes in, turn off the watched-only setting below.

## When overlays are prepared

Under **Plugins → Overlays → Settings**:

| Setting | Default | Behavior |
| --- | --- | --- |
| **Only prepare for channels someone is watching** | On | Uses ErsatzTV's stream activity to gate new background work. |
| **Start preparing when an overlay appears within (minutes)** | 60 | Prepares overlays appearing within the next hour. Set 0 to allow the whole future playout. |

Both conditions apply to **new automatic-image searches, AI captions, PNG rendering, animation rendering, and GIF-to-video conversion**. The time check uses the overlay's next actual appearance, including late-programme and repeating slots. Past appearances don't queue work. Deferred overlays are rechecked about every 30 seconds so tuning in or entering the lead window starts preparation without waiting for a schedule rebuild. Changes to these settings apply on subsequent checks without a restart.

Cached assets and existing static files remain reusable. A design without a prepared asset may be absent until it is prepared. Work already started can finish. Like Generated Promos, **unknown viewer status is treated as potentially watched** so targets that can't report viewers still work. Opening an editor preview, rendering a preview video, trying AI text, or loading a cache preview is an explicit request and can still perform the necessary work while nobody watches the channel.

An overlay showing three variable images prepares all three when **that overlay** is due—even if “Up next 2” refers to a programme outside the lead window, because its image is needed by the overlay that is appearing now. Identical cached queries are reused.

## Design graphics

- Add **text**, **pictures**, **shapes**, or **video layers**
- Drag boxes and resize handles on the canvas, and turn them with the round handle (Shift for 15° steps)
- Hold **Alt** to bypass center-line snapping
- Set fonts, colors, opacity, alignment, and shadows
- Match the canvas shape to the output channel

Long text shrinks to its box. [Local AI writer](local-ai.md) can generate captions while retaining the typed text as fallback.

The canvas editor works like the [Generated promos](generated-promos.md) one:

- **Undo** and **Redo** (the arrows above the canvas, or **Ctrl/⌘ + Z** and **Ctrl/⌘ + Shift + Z** / **Ctrl + Y**) step back and forward through every change to the overlay: layers, timing, conditions and settings alike. A drag, or several changes made together, is one step. Inside a text box the keys undo your typing instead. History lasts while the overlay is open in the editor (up to 100 steps), and saving doesn't clear it.

- **Layers** lists the top first, with each group's layers indented under it (▸ folds a group). Ctrl (⌘) + click or Shift + click selects several, in the list or on the canvas. **Drag rows** to reorder them; dropping on the middle of a group's row puts them inside it. **Lock** a layer with 🔓 so it can't be picked or moved on the canvas (locking a group locks what's inside). **Group** puts the selected layers in a group without moving them; **Ungroup** takes them back out.
- **+ Shape** adds a rectangle that can be changed to an **Ellipse**, **Triangle**, **Diamond** or **Star**, with **Soft edges** and, for rectangles, **Corner radius**. Older color blocks are rectangles and look as before.
- A shape or picture can be a **mask** instead of artwork: under **Use as**, choose **Add mask — reveal inside** or **Subtract mask — hide inside**, then the layer or **group** under **Mask target** beneath it. Picture masks use the picture's transparency. A group mask cuts its combined contents, including nested groups, after their own masks have been applied; partial opacity is applied once to that combined image. A mask inside a group can target that group too. Groups with timed contents are rendered together as an animation so their masks remain correct on air. Masks can't target other masks, videos, or groups containing videos, because ErsatzTV plays video layers separately.


- **Animated GIFs** (and animated WebP) play in picture layers, variable images and file overlays. In a design, a GIF plays from when its layer comes in, looping (or once, holding its last frame, with **Loop** off), and makes the design animated: it airs as a transparent video of each appearance, like a keyframed one (a whole-programme overlay plays it for its **Animation length**, then holds). A file overlay's GIF is turned into a transparent video once, in the background, and shows as its still picture until then.

### Render a preview video

At the bottom of the overlay editor, open **Preview video**:

1. Choose **Transparent WebM (alpha)** for an export with a transparent background, or **MP4 over the canvas test background** to inspect it against the same stand-in picture as the canvas.
2. Choose **Quick preview** (up to 640 px wide), **Preview** (up to 1280 px), or **Full canvas size**. File overlays use a 1920×1080 canvas before this scaling. Output dimensions are rounded to even pixels for encoding.
3. Set **Preview length** (up to 300 seconds). It starts with the editor's timeline length and renders from the beginning of one appearance; whole-programme overlays preview their opening animation without an end fade.
4. Click **Render preview video**. Progress and **Cancel** are shown while it renders. When ready, play it in the editor or use **Download transparent WebM / MP4**.

Previews use the current editor settings, its frame rate, sample text tokens, and **Preview show contexts** for variable images. Pending automatic-image lookups are awaited before rendering. Keyframes, masks, nested groups, GIFs, fades, and actual frames from video layers are included. Video layers play from their appearance time and loop, or hold their last frame after they end when **Loop** is off, as in canvas scrubbing. File overlays are anchored and sized as configured. These are **silent visual previews**; source-video audio is not included.

The WebM player has a checkerboard behind it to show transparency; that checkerboard is not part of the exported video. Browser support for WebM alpha varies. Rendering needs ffmpeg with `libvpx-vp9` for WebM or `libx264` for MP4. Completed previews are stored separately from on-air graphics in the Overlays plugin's `previews` folder. Each is a snapshot, so render again after editing the overlay.

### Timeline and keyframes

Drag along the timeline under the canvas to scrub through one appearance: layers coming in late or going early fade as they will on air. For a whole-programme overlay, the timeline is its **Animation length** (10 seconds unless set under Timing). The **« ‹ › »** buttons and **← / →** (Shift for a second), **Home / End**, **[ / ]**, **K** and **Delete** work as in Generated promos.

Video layers show their frame at the playhead, playing from when the layer comes in. After they end they start over, or hold their last frame when **Loop** is off. The first time a video is scrubbed, the frames the timeline covers are taken once in the background (kept under the plugin's `stills/frames` folder and cleared after a week unused); until then each frame is fetched as you land on it.

**Frame rate** (under Canvas) sets the timeline's frames, which keyframes land on, and the rate an animated design's video is made at. It's 30 unless set. Choosing the design's first video sets it to that video's rate, and **Match the video's … fps** sets it to another's, so keyframed layers line up frame for frame with the video under them. In YAML it's `fps: 25`.

Select a layer or group and choose **◆ Animate with keyframes**. Its position, size, turn and opacity then come from keyframes: move the playhead and drag, resize or turn the box (or change its numbers) to set one there. Drag a diamond to retime it; **Then** sets the easing to the next one. A group's animation carries everything inside it. Video layers are placed by ErsatzTV, so they can't be animated, turned or masked.

**Ctrl/⌘-click** toggles individual keyframes in the selected layer's timeline, and **Shift-click** selects a range from the last clicked keyframe. Drag any selected diamond to move them together, preserving their spacing and stopping as a group at the timeline edges. With several selected, **Then (all)** changes all their easing types (or shows **Mixed easing**), and **Delete selected** or **Delete / Backspace** removes them together. **Clear selection**, **Escape**, or scrubbing empty timeline space clears the selection. With none selected, Delete removes the keyframe at the playhead. These controls match the Generated Promos editor.

On air, an animated design is sent as a transparent video (VP9 WebM, or ProRes 4444 if ffmpeg lacks VP9) of each appearance, made in the background with the ffmpeg set for Generated promos when the [preparation conditions](#when-overlays-are-prepared) allow it; the schedule is published again as each is ready. Until then an available still is used. A whole-programme animated overlay plays its animation as each part of the programme starts, then stays as it ends up. In YAML:

```yaml
layers:
  - id: bar
    name: Bar
    kind: rect
    shape: ellipse # rectangle (default), ellipse, triangle, diamond, star
    soft_edges: 6
    x: 80
    y: 830
    width: 940
    height: 140
    keyframes:
      - at: 0s
        x: -960
        y: 830
        width: 940
        height: 140
        opacity: 100
        easing: ease_out
      - at: 0.8s
        x: 80
        y: 830
        width: 940
        height: 140
        opacity: 100
  - name: Cutout
    kind: rect
    parent: group_id # inside a group (kind: group, id: group_id)
    mask:
      mode: subtract # or add
      target: bar
```

Keyframe times are from the start of each appearance and opacity is 0–100, like the layer's own. `rotation` is degrees clockwise, `locked: true` only affects editing, and a whole-programme overlay's animation length is `animation_seconds`.

### Text tokens

| Token | Value |
| --- | --- |
| **`{title}`** | Show or movie title |
| **`{episode}`** | Episode title |
| **`{season_episode}`** | Season and episode, such as `S02E05` |
| **`{year}`** | Premiere year |
| **`{channel}`** | Channel name, or referenced channel's name |
| **`{next}`** | Next programme |
| **`{next_time}`** | Next start time |
| **`{countdown}`** | Countdown clock. Adding this token enables the timer controls for the design. |
| **`{countdown_title}`** | Name of the countdown target, which can be later than `{next}` |
| **`{countdown_label}`** | `UP NEXT` or `NEW EPISODE`, based on the countdown target setting |
| **`{new}`** | `NEW` when this programme is a new episode, else blank |
| **`{next_new}`** | `NEW` when the next programme is a new episode, else blank |
| **`{tag.name}`** | The item's tag written as `name: value`, such as `{tag.artist}` for a tag `artist: Nirvana`; blank when it has none |

**Tag tokens** work for any name: tag an episode in Jellyfin (or its NFO's `<tag>`) as `artist: Nirvana`, `album: Nevermind`, `label: DGC` or `director: Samuel Bayer`, and `{tag.artist}`, `{tag.album}`, `{tag.label}` and `{tag.director}` show them. Names are matched ignoring case and spaces at either end. Several tags with one name are listed together, separated by commas (two `director:` tags read `Jonas Åkerlund, Dave Meyers`). In the editor's preview, a tag token shows its name (`Artist`).

### Layer FX

Every layer except a video has a **Layer FX** list in the inspector; generated promos and Credits Squeeze have the same list. Add as many effects as you like, in any order:

- **Outline:** colour, opacity and width.
- **Drop shadow:** colour, opacity, distance, angle (90° falls straight down) and blur.
- **Glow:** colour, opacity and size.
- **Emboss:** raised, bevelled edges inside the layer, lit on the side facing the light and shaded on the other, for a 3D or metallic look. Set the lit and shaded sides' colours, opacity, size (how far in the bevel reaches), depth (how sharp and raised it looks) and where the light comes from (270° is from above, 225° the top left). Tinted lit and shaded sides (pale gold over dark brown, say) on coloured text read as metal. An emboss after an outline bevels the outline too.

Effects apply top to bottom, each to everything above it. Two outlines make an outline of an outline, and a shadow after them is cast by the layer and both outlines. Another outline after that goes round the whole lot. Use the arrows to reorder effects, the eye to switch one off without losing it, and the copy button to duplicate one.

- **Sizes** are canvas pixels. A shadow keeps falling the same way on screen when its layer or group turns.
- **On a group**, the effects go round everything inside it together. An overlay video inside a group is played by ErsatzTV, so it never gets the group's effects on air.
- **Text from before Layer FX:** a text layer's older outline and shadow appear in the list as the effects that draw the same. Nothing changes until you edit the list; from then on the list replaces them.

In YAML:

```yaml
effects:
  - { kind: outline, color: '#000000', opacity: 100, width: 4 }
  - { kind: outline, color: '#ffffff', opacity: 100, width: 3 }
  - { kind: shadow, color: '#000000', opacity: 63, distance: 6, angle: 90, blur: 6 }
  - { kind: glow, color: '#ffffff', opacity: 80, blur: 12, hidden: true }
  - { kind: emboss, color: '#ffffff', shade_color: '#000000', opacity: 75, width: 4, distance: 3, angle: 225 }
```

A text layer's **Text** box takes several lines: Enter starts a new line on screen, whether or not word wrap is on. The box grows as you type, and the canvas follows a moment after you pause. Generated promos and Credits Squeeze text layers work the same way.

Text layers share the generated promo editor's text controls: **Align in its box** is a 3 × 3 pad placing the text left, centre or right and top, middle or bottom (middle by default), and **Letters** can force ALL UPPERCASE or all lowercase, filled-in tokens and AI-written text included. **Word wrap** breaks long text between words (and at new lines) to fill the box before it shrinks. **Letter spacing** adds space between letters as a percentage of the text size (negative tightens), and **Line spacing** sets the distance between wrapped lines as a multiple of the font's own; both are part of the fit. In YAML: `vertical_align: bottom`, `text_case: upper`, `word_wrap: true`, `letter_spacing: 10`, `line_spacing: 1.3`.

### Video and file overlays

Transparent **ProRes 4444 MOV** or **VP9 WebM** supports animated graphics over the programme. **Fit box to its shape** preserves video proportions.

Use **Comes in after** and **Goes before the end** to keep text clear of a video's entrance and exit animation. Video layers use their own animation rather than overlay fades.

A **file overlay** places an existing image or video at a preset position with percentage sizing and margins. **Keep inside the picture** avoids letterbox bars.

**Add pictures to take turns with…** gives a file overlay several pictures or videos, and one is picked at random each time it shows. In YAML, list the extra ones under `more_files:`.

- **Shown throughout:** a bug shown for the whole programme picks once per programme.
- **Timed:** a timed bug (every few minutes, at the start, at the end) picks for each appearance, never the same picture twice in a row within a programme.
- **Repeatable:** picks are the same each time the schedule is published, so publishing again never changes the bug on a programme that's already on.
- **Other pictures win:** a matching variant under **Other pictures** (a holiday bug, a rating badge) still takes over.
- **Very frequent bugs:** past 48 appearances in one programme, the bug keeps one picture for the whole programme.

**Loop** is on a file overlay, each video layer, and each picture layer showing an animated GIF. It's on by default, as ErsatzTV always starts graphics videos over when they run out. Turn it off to play the video or GIF once and then keep its last frame on screen until the appearance ends. In YAML: `loop: false`.

- **Editor and preview videos:** a looping video or GIF starts over; one that plays once holds its last frame.
- **On air:** ErsatzTV can't stop a video looping, so a video that plays once is sent in two parts. The video shows for its own length, then a still of its last frame takes over. The still comes in over the video's final moments, so there's no gap. Measuring the video and taking its last frame happens once, in the background, and the schedule is published again when it's done. Until then the video loops.
- **Timing:** ErsatzTV starts a graphics video when each part of the programme starts, not when a timed appearance begins. A video that plays once lines up exactly with whole-programme overlays. For an appearance later in the programme, the video is part-way through when it comes in.

For a full-screen picture or video that already has its bug drawn in the right place (a 1920×1080 transparent bug video, say), tick **Fill the screen** under **Placement**. It then covers the whole frame from the top-left corner at full width, keeping its shape, and the position, width, margins and **Keep inside the picture** are ignored. Make the file the same shape as the channel's picture so it lines up exactly. In YAML: `fill_screen: true`.

## Variable images for overlays and screenbugs

Use **Variable images → + Variable image** to create an image slot, then choose its **Shared image**, or **New shared image…**. Shared images are the same ones [Generated promos](generated-promos.md#shared-images) use, kept once for the whole schedule: **Edit shared images…** sets each one's **default image**, **per-show and per-block overrides**, and an optional [automatic picture](generated-promos.md#automatic-pictures-for-shared-images) found with a picture search (such as `{show} main character png`) for shows without an override. Show titles match loosely. A variable from before shared images keeps its own pictures until **Move to a shared image**.

Automatic pictures are looked for in the background when the overlay meets the [preparation conditions](#when-overlays-are-prepared)—a watched channel and an appearance within 60 minutes by default. The schedule is published again as they're found; until then an available shared-image default is used. Exported overlay packages carry the shared images they use, merged by id on import, along with the automatic pictures already found for them, so those show on the importing computer without searching.

- **Currently watching / before the break** uses the programme being shown. During an ad break it uses the preceding programme, when the overlay is set to appear during breaks.
- **Up next** selects the next show, two shows ahead, or up to ten shows ahead. Continuation segments, intros/outros, and stacked episodes are skipped; consecutive listings of the same show count once.

For a canvas design, add/select a **Picture** layer and choose the variable under **Image source**. The image keeps the layer's position, size, opacity, and timing. For a file-based screenbug, choose the variable under **File source**; placement, sizing, margins, and fades work as usual.

Each use has a **For which show** selector: **Its usual one**, **Currently watching / before the break**, **Up next**, **Up next 2**, through **Up next 10**. This lets several layers use the same variable for different shows at once. Leaving it at **Its usual one** uses the variable's **Usual show** setting. The preview and live output both honor this choice. In YAML, set `variable_image_show: watching`, `next`, `next2` … `next10` beside `variable_image` on the image layer or file overlay.

Shows without an override (or automatic picture) and unavailable schedule contexts use the default image. With no default, that image is hidden. Matching **Other pictures** variants (such as holiday or rating badges) take priority over a screenbug's variable image.

Use **Preview show contexts** to enter a current show and upcoming titles and see their images on the canvas; a picture layer showing a variable with an automatic picture says what was found for the preview's show. These fields only affect the preview; the live overlay uses the actual schedule.

Automatic image searches reuse cached result lists and downloaded pictures. Open **Edit shared images… → Cache & blocked results** to inspect them and block an unwanted result for a resolved show/query. The next lookup picks from the remaining usable cached results. Blocks are saved immediately, shared with promos using the same query/provider/filters, and survive restarts and cache cleanup. **Unblock** makes a result eligible again. See [cache and blocklist controls](generated-promos.md#inspecting-cached-images-and-blocking-unwanted-results).

Example inside an overlay's YAML (the shared image itself is under `settings.plugins.generated-promos.shared_images`, as for Generated promos):

```yaml
kind: file
variable_image: variable_image_01
variable_images:
  - name: variable_image_01
    context: currently_watching
    shared: 6f1c2b0e9a8d4c7fb3e2a1d0c9b8a7f6
```

Older overlays whose variables carry their own `default_path` and `shows` keep working.

For an upcoming show, use `context: up_next` and `offset: 0` for next or `offset: 1` for two shows ahead. Canvas image layers reference the same slot with `variable_image: variable_image_01` instead of `path`.

## Set timing

| Timing | Controls |
| --- | --- |
| **Whole programme** | Fade around breaks |
| **Near start** | Offset and duration |
| **Near end** | End offset and duration |
| **Part-way through** | Percentage and duration |
| **Every few minutes through the programme** | Interval, first appearance, duration |
| **Every few minutes by the clock** | Clock interval, offset, duration |

Programme timing spans all mid-roll segments. Choose **programmes only** or **everything, breaks too** for scope.

Test animated video on the installed ErsatzTV version; repeated graphics-video timing depends on its playback behavior.

## Show overlays only when conditions hold

Open **Conditions and sharing the screen** under the overlay's timing.

| Condition | Shows only when |
| --- | --- |
| **Only on** | What's airing is one of these: episodes, movies, any programme, Up Next promos, any promo, commercials, filler and bumpers, interstitials, or anything in a break |
| **The programme is** | The programme is a new episode, or isn't. In a break, the programme is the one the break interrupts or follows |
| **What's on next is** | The next programme is a new episode, not one, an episode, or a movie |
| **The programme matches** | The programme matches a library query |
| **Only on these shows** | What's on screen is an episode of one of these shows. Judged on the entry itself, so with **Interstitials** ticked it's the interstitial playing (each video of a music video show, say), not the programme the break interrupts |

Every condition set must hold. A new episode is the first airing of one released by a [Drop order](scheduling.md#drop-new-episodes-on-a-schedule). Naming something in a break under **Only on** (an Up Next promo, say) reaches it even when the overlay is set to programmes only. The **New episode up next** and **New episode badge** presets start from these.

## Share the screen or take turns

**Additive** overlays always show, alongside anything else. Overlays that aren't additive take turns: where several would be on screen at the same time on an entry, one of them is picked at random and the others stand down. The pick is the same every time that airing is published, and holds across a programme's parts. Conditions are checked first, so only overlays that could show take part. Use this for variations of one graphic: three lower-third designs at the same time pick one per airing.

Screen bugs are usually additive; lower thirds and Up Next cards usually aren't. Overlays saved before this setting existed count as additive and keep stacking until you change them.

```yaml
overlays:
  - name: Bug
    kind: file
    file: D:\Media\Logos\bug.png
    additive: true
  - name: New episode up next
    additive: false
    when: end
    offset_seconds: 45
    conditions:
      next: new            # new, repeat, episode or movie
  - name: Movie lower third
    additive: false
    conditions:
      on: [movie]          # episode, movie, programme, up_next, promo, commercial, filler, interstitial, break
      episodes: repeat     # new or repeat
      query: genre:'Comedy'
      shows: [Music Videos]  # what's on screen is an episode of one of these
```

## Skip screen bugs on recordings that already have one

Recordings taken off air often have the original network's bug burned in. Tick **This is a screen bug** on an overlay, then on the show's page under **TV Shows** tick **Recordings have a screen bug burned in**. Screen bug overlays stand down while those episodes play (breaks between them still get the bug). A season or a single episode can override the show: choose Yes or No, or leave it following the level above. The most specific setting wins.

```yaml
titles:
  Rugrats:
    screen_bug: true
    seasons:
      4:
        screen_bug: false      # season 4 is clean
        episodes:
          12:
            screen_bug: true   # …except this one
channels:
  - id: cartoons
    plugins:
      overlays:
        overlays:
          - name: Bug
            kind: file
            file: D:\Media\Logos\bug.png
            screen_bug: true
```

## Import from ErsatzTV

Bring legacy ErsatzTV's watermarks and graphics elements into a channel (or block) as overlays:

1. On the scheduler's computer, open the channel's **Overlays** tab and choose the channel or block under **Settings for**.
2. Select **From ErsatzTV**, choose ErsatzTV's `ersatztv.sqlite3` (or its config folder), and select **Find graphics**.
3. Under **Show**, pick the ErsatzTV channel whose graphics to bring (it starts on the one with this channel's number or name), or all of them.
4. Tick the ones to bring and select **Add overlays**, then **Save changes**.

Watermarks become screen bugs at the same corner, size, margins and opacity, shown throughout or every few minutes by the clock. Image and motion elements become file overlays, and text elements become designs with one text layer. Pictures and videos are copied in with the other overlay files. A watermark that showed the channel logo uses the ErsatzTV channel's logo, else this channel's. Anything that couldn't come over exactly is listed after adding. See [Import channels](import.md#watermarks-and-graphics-elements) for the full mapping, and to keep them when importing whole channels.

## Share or override designs

**Same as another channel** follows that channel's current overlays. **Copy in another channel's** creates independent copies.

Blocks can inherit the channel, use their own overlays, follow another channel, or show none. Missing or circular references show no overlays and report the problem in the editor.

## Select alternate pictures

1. Open a file overlay's **Other pictures** section.
2. Add a picture and its conditions.
3. Order variants from most specific to least specific.
4. Save the schedule.

Conditions cover ratings, library queries, holidays, seasons, months, date ranges, weekdays, and time ranges. All conditions on a variant must match; the first matching variant wins in the channel's time zone.

## Files and output

Designs render to cached transparent PNGs under **`plugin-data/overlays/rendered`**. Video layers and file overlays retain their source files.

ErsatzTV must read all graphic paths. For remote or containerized playout, set **Folder for drawn overlays** to shared storage at a path both processes can read.

Saving overlay changes republishes graphics. Items with overlays are re-encoded even when the channel otherwise uses passthrough.
