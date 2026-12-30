# Configure breaks and promos

SchedularrTV lets you insert your own commercials, channel bumpers and promos into [home IPTV channels](home-iptv.md). An **ad break** is a reusable set of files and folders. Channels can pick one or more sets on their **Ad breaks** tab, for example an "Any channel" set plus a "Kids channel" set. Their clips are pooled.

Start with [Simple setup](#simple-setup) for prerecorded clips, [insert mid-rolls](#insert-mid-rolls) for breaks inside a show or movie, or [generate custom promos](generated-promos.md) from upcoming programmes.

## Transitions between shows and breaks

Open a channel's **Ad breaks** tab and choose **Break transition**. It applies in both directions, including mid-rolls, without adding transitions between individual ads.

* **No fades** (default): set **Pause** to `0` for a direct cut, or enter seconds of black and silence at each end.
* **Fade to black**: set **Fade duration** for each fade out and in, and **Hold on black** for the pause between them. For example, `1` and `0.5` fade out for one second, hold for half a second, then fade in for one second.
* **Crossfade**: set how long the pictures and sounds overlap. A short portion of the ad is slowed with pitch preserved so programme timing stays fixed.

Pauses and holds come out of the break's available time. Any unfilled time still plays as black; across that gap, crossfades fade out and back in instead. Short clips limit the fade length. Fades use FFmpeg on the ErsatzTV Next host (on `PATH` for an independently managed server) and require seekable media. Live feeds use cuts.

## Create an ad break

### Simple setup

1. Open **Programming → Ad breaks → New ad break**. Name it, keep **Simple setup** selected and choose **Next**.
2. Under each category you need, use **Add folder** or **Add files**. You can mix sources on different drives. From another computer, use **Enter paths** with one full path on the scheduler's computer per line. No copying or shared parent folder is required.
3. Check the clip counts and durations. Turn off **Search subfolders** to use only the videos directly in a folder. A more specific assignment takes priority: for example, a single bumper inside your ads folder plays as a bumper. **Rescan** checks the files again.
4. Choose where bumpers play. For promos, select a type such as **Up Next** for loose clips, or **Detect by subfolder** for a folder organized by promo type. Expand **Block intros & outros** for block-specific clips.
5. For date-specific commercials, expand **Seasonal Ads** and choose **Add season**. Give it an optional name, choose when it plays, then add files, folders or server paths to that season.
6. Choose **Next** to preview, then **Create ad break** and **Save changes**. Assign the break to a channel on its **Ad breaks** tab.

Saving automatically registers the selected sources with the local commercials library. An individual file doesn't import its neighbours. See **Settings → Commercials library → Sources registered by ad breaks**. Removing a source doesn't delete media. Sources still used by other breaks or configured separately in Settings remain available.

Switch between **Simple setup** and **Folder tree** in the editor at any time. Both edit the same configuration. Individual files are listed separately in the tree. The YAML `scope` on each source is `file`, `direct` (folder only), or `tree` (including subfolders). Omit it for an existing library folder, or use `library_direct` to limit that folder without registering a local scan.

### Folder tree

1. Add clip folders under **App settings → Commercials library** and select **Save**.
2. Open **Programming → Ad Breaks** and select **Create**.
3. Name it and pick the folder holding all of its commercials, bumpers, filler and promos. Everything in that folder plays as an ad unless a folder inside it is given another job.
4. On the next page, untick any of the suggested folders that aren't what they look like (`Bumpers` as bumpers, `Up Next` as Up Next promos, a `Promos` folder sorted by show as all promo types, and so on). Seasonal folders are switched on when the folder has month, season, holiday or date folders.
5. Select **Create ad break**. It opens on its own page, showing just its folder, where each folder can be given a job (**Change folder** picks another):

| Choice | Behavior |
| --- | --- |
| **Ads** | Whole clips packed to fit the break, never cut off |
| **Bumpers** | Station idents; mixed in with the ads, or at the start and/or end of each break (**Settings → Bumpers go**) |
| **Block start** | One full clip opens a block using this collection, before its first programme |
| **Block end** | One full clip caps the block, after its programming and final break |
| **Filler** | Closes whatever the ads can't, cut short (or looped, under **Advanced**) instead of leaving a black screen |
| **Skip** | Leaves a folder out, inside a folder that is used |
| **Promos: all types** | Promos sorted by show and type in either order (`Promos/Looney Tunes/Back To The Show/`, `Promos/Up Next/Top Cat/`); each type is found by its folder's name |
| **Promo: … only** | A folder of one type: Up Next, Now Playing, This Has Been, You're Watching, Back To The Show, Coming Up, Later Today or Eventually |

Folders inside a chosen folder follow along unless you pick otherwise. Folders named like a job (`Bumpers`, `Filler`, `Up Next`, `Now Playing`…) keep being offered as one-click suggestions; **Add all** takes them all.

6. Select **Save changes**.

### Paired promos

Some promos only make sense together: a quiz question going into a break and its answer coming out, or two halves made as a set. Under **Paired promos**, **Add a pair**, choose which two spots it joins, and pick the two clips.

| Pair | The first plays | Then its partner plays |
| --- | --- | --- |
| **You're Watching, then Back To The Show** | Opening a break in the middle of a show | Closing that same break, just before the show comes back |
| **Now Playing, then This Has Been** | Just before a show starts | Just after it ends (after the last episode of a stacked slot) |

- **First, then second:** when the first clip is picked, its partner is the one that follows, and a partner never plays on its own.
- **Same break:** a You're Watching that starts a pair is only picked when its answer fits in the same break. Otherwise another You're Watching plays.
- **Across a show:** a Now Playing's partner waits for the end of that show. If the show doesn't get a sign-off, the partner doesn't play.
- **Folders still decide:** keep both clips in this ad break's promo folders of their kind (the first in a You're Watching or Now Playing folder), so the first is picked in the first place.

In YAML:

```yaml
promo_pairs:
  - kind: break          # break: You're Watching → Back To The Show; show: Now Playing → This Has Been
    first: 'D:\Media\Commercials\Any Channel\You''re Watching\quiz 1 question.mp4'
    second: 'D:\Media\Commercials\Any Channel\Back To The Show\quiz 1 answer.mp4'
```

### Bumpers as Now Playing and This Has Been

Under **Settings**, **Bumpers as "Now Playing"** and **Bumpers as "This Has Been"** let the ad break's bumpers stand in as those promos for any show. In YAML they're `bumpers_as_now_playing` and `bumpers_as_this_has_been`.

| Choice | YAML | What happens |
| --- | --- | --- |
| **No** | (left out) | Bumpers are only bumpers |
| **When there's no promo** | `when_no_promo` | A bumper plays in the spot when it has no promo that fits, whether that's none for the show, none for any show, or none short enough |
| **Mixed in with the promos** | `mixed` | Bumpers join the spot's "any show" promos, and one is picked at random each break so they take turns |

- **Time of year:** only seasonal bumpers play. A `Christmas` or `December` folder's bumpers only play then, and bumpers outside such folders play all year, whether or not **Seasonal folders** is ticked.
- **Show promos first:** a promo made for the show (in its own show folder) still comes first.
- **Folder layout:** folders inside the bumpers folder aren't read as shows, so `Bumpers/Station/ident.mp4` counts for any show.

On the **Ad Breaks** list, each ad break has **Edit**, **Rename** and delete buttons, and the same three on right-click. **Rename** opens a popup; channels, blocks and the default ad breaks that use it switch to the new name.

## Open and close a block

Assign folders the **Block start** and **Block end** jobs, then select the ad break collection under **Schedule → [block] → Override channel settings → Ad breaks**. Blocks with no collection selected inherit the channel's collections.

One clip is chosen from each role's pooled folders per block occurrence. For a timed block, the opening clip starts at the block boundary and the closing clip ends at the block's end; its time is reserved before scheduling programmes and ads. A start-only (anchor-slot) block plays the opener before its programme and the closer immediately afterwards. Ordinary base rotation and individual mid-roll breaks don't trigger these clips.

These folders are excluded from ordinary ads, even when nested under an Ads folder. Seasonal folder rules and nested **Skip** folders still apply. Folders named `Block Start`, `Block Intro`, `Block End`, or `Block Outro` are offered as suggestions.

Clips play whole; if no eligible clip fits, that boundary clip is omitted. Fixed anchors can overrun reserved closing time, in which case the closer is skipped rather than cutting programming. A build starting or ending partway through a block doesn't treat that cut as a new block boundary.

## Preview an ad break

The top of each ad break shows an example half-hour slot: a 22-minute show split by two mid-rolls, then the break before the next show. Each break is filled from the ad break's real clips in the order a playout plays them: the opening promo (You're Watching or This Has Been), an opening bumper, Coming Up and Later Today, the ads with Up Next and Eventually mixed in, filler, a closing bumper, then Back To The Show or Up Next and Now Playing. **Shuffle** picks other clips.

Block start/end clips are outside this per-show preview; inspect a built block in the schedule to see them.

## Match seasonal commercials

### Simple setup: Seasonal Ads

Choose a month, season of the year, holiday, weekday, specific date or inclusive date range. For dates and ranges, leave **Repeat every year** checked for recurring events (including December into January), or clear it for a one-time campaign. Holidays follow the windows in **Channel defaults → Seasonal tags and holidays**.

Matching ads mix with regular commercials. A seasonal clip inside a regular commercials folder is reserved for its seasons. If several seasons include it, any enabled match makes it eligible. Use **Preview date** to check which seasons apply and see an example break.

### Folder tree: Seasonal folders

Turn on **Seasonal folders** in the ad break's settings. Clips inside a folder named for a month, season, holiday or date (`December`, `Winter`, `Christmas`, `12-25`, `2026-12-25`) then only play at that time; everything else (including an `Any Time` folder) plays all year. The tree shows greyed-out example folders under each ads, bumpers or filler folder. Holidays come from **Channel defaults → Seasonal tags and holidays**.

## Set up promos

Pick a promo choice for a folder in the tree, then adjust it under **Promos**:

| Option | Folder layout |
| --- | --- |
| **Show folders** | `Up Next/Top Cat/clip.mp4` plays only for Top Cat |
| **Other clips suit any show** | Clips loose in the folder, or in `Any Show/`, play for any show |
| *(always)* `Any Movie/` | `Now Playing/Any Movie/clip.mp4` (or `Promos/Any Movie/Now Playing/`) plays for any movie, ahead of the `Any Show` clips, and never for a show |
| **Rating folders** | `Now Playing/Rated 18+/clip.mp4` plays for any show or movie rated TV-MA, R… (as you set), ahead of `Any Movie` and `Any Show` |
| **Start time folders** | `Up Next/Top Cat/8pm/` plays only for an 8pm start (also `8:30pm`, `830pm`, `20:30`) |
| **Weekday folders** | `Eventually/Top Cat/Saturday/` plays only for a Saturday airing; `Weekdays/` covers Monday to Friday and `Weekends/` Saturday and Sunday, so `Eventually/Top Cat/Weekdays/4pm/` plays for a 4pm airing on any weekday |
| **New episode folders** | `Up Next/Top Cat/New/` plays only before a new episode (a [Drop](scheduling.md#drop-new-episodes-on-a-schedule) premiere), and wins over the others then; it works for Up Next, Now Playing, This Has Been, You're Watching and Back to the Show |

With seasonal folders on, a promo under a month, season, holiday or date folder (`Promos/Christmas/Top Cat/Up Next/`) only plays then, and that folder isn't taken for a show. The tree shows greyed-out examples of the show, time and day folders each promo looks for. Clips made for the show win over clips for any show. When a movie is on, its own folder (named as the library titles it, such as `Now Playing/Good Burger/`) wins, then `Any Movie`, then `Any Show`; `Any Movie` clips never play for a show. The **"Any movie" folder name** under the ad break's **Advanced** settings renames it, as **"Any show" folder name** does for `Any Show`. Generated promos can still fill a spot no ad break has a folder for.

### Promos by rating

**Rating folders** (a card on the ad break's page) give programmes with certain content ratings their own promos, such as a "viewer discretion is advised" Now Playing before anything rated 18+. Each one is a folder name and the ratings it covers:

| Folder | Ratings |
| --- | --- |
| `Rated PG` | TV-PG, PG |
| `Rated 14+` | TV-14, PG-13, 14A |
| `Rated 18+` | TV-MA, R, NC-17, 18A |

Put the folder where a show folder would go: `Now Playing/Rated 18+/discretion.mp4`, or `Promos/Rated 18+/Now Playing/` in a folder of promos sorted by show. **Add the usual age groups** adds Kids, PG, 14+ and 18+ groups covering US and Canadian TV and film ratings, ready to edit.

- **Order:** a promo made for the programme itself still wins. Then the rating folder, then `Any Movie` (for a movie), then `Any Show`.
- **Matching:** the rating comes from the library (the episode's own, else its series'). It's compared ignoring case, spaces and dashes, so `TV-14` matches `TV14`. Programmes without a rating never match.
- **Not a show:** a rating folder's clips are never used for a show of that name, nor for Eventually trailers.

In YAML:

```yaml
ad_breaks:
  Late Night:
    rating_folders:
      - folder: Rated 18+
        ratings: [TV-MA, R, NC-17]
```

## Use ad breaks on a channel

1. Open the channel's **General → Scheduling grid** and set **Start programmes on a boundary of**, such as `30m`.
2. Open **Ad breaks** and add one or more ad breaks.
3. Add interstitial shows and mid-rolls on the same tab if wanted.
4. Select **Save changes**.

A block can use its own ad breaks: open it under **Schedule** and pick them under **Override channel settings → Ad breaks**; left empty, it uses the channel's. A channel that picks none uses **Channel defaults → Default ad breaks**; with no defaults either, its breaks are empty (black).

## Fine tuning

Set **Minimum ad length** and **Maximum ad length** in seconds when creating an ad break or under its **Settings**. Leave either field blank for no limit on that side. For example, `15` and `30` allow files from 15 through 30 seconds, including both endpoints. The limits apply to the original file length of regular and seasonal ads in that collection, even when several collections are combined. They don't filter bumpers (including those mixed with ads), promos, filler or block intros and outros.

Repeats per break, tolerance, strict fit, trimming and looping are under **Settings → Advanced**.

## Upgrading from tag-based breaks

Before ad breaks, each channel picked commercials by folder tag (brands, clip folders, filler, seasonal tags) and had its own promo settings. The first time an older schedule loads, those settings are moved into ad breaks and the channels are pointed at them, so breaks fill exactly as before:

- Channels that used the global defaults share an ad break called **Default**.
- A channel with settings of its own gets an ad break named after it; a block with its own gets one named "Channel – Block".
- The original file is kept beside the schedule as `.before-ad-breaks.bak`, and a copy is under **Backups**.

Each moved ad break keeps the old settings as **Tag rules**, which you can still edit on its page. Its clips are pooled with any folders you add. Once your folders cover the same clips, select **Remove tag rules**. Folder names supply tags; see [Commercials on disk](configuration.md#commercials-on-disk).

## Add short shows between programmes

Select interstitial shows on **Ad breaks**, then limit their length, chance, and count per programme slot. Use short content from the library or virtual [weather](web-channels.md), [news](news.md), [radio](radio.md), and [guide](tv-guide.md) shows.

Shorts play in the trailing break rather than interrupting the programme. Their configured lengths must fit the available gap.

## Insert mid-rolls

1. Open **Ad breaks → Enable mid-rolls**.
2. Choose **Chapters only** or **Auto** under **Mode**.
3. Set the cadence and limits below.
4. Select **Save changes**.

| Control | Effect |
| --- | --- |
| **Break roughly every** | Target programme-segment length |
| **Never leave a part shorter than** | Prevent tiny segments |
| **Snap to a marker within** | Limit chapter snapping distance |
| **Longest single break** | Cap each interruption |
| **Hard cap on breaks per programme** | Limit total interruptions |
| **Skip breaks shorter than** | Avoid undersized breaks |

**Chapters only** leaves files without markers uninterrupted. **Auto** uses timed cuts when suitable markers are unavailable; [Auto Chapters](auto-chapters.md) detects boundaries in files without embedded chapters.

**Maximum total break time per slot** under **Scheduling grid** limits the time shared by all mid-rolls and the end break. For example, five mid-rolls plus an end break need at least 3 minutes of available time at a 30-second minimum. If the share is too short, all mid-rolls are skipped. **Longest single break** caps each mid-roll individually.

For opening and closing clips attached to a title, use [Intros and outros](web-ui-collections.md#add-intros-and-outros).

## Generate announcements and credit panels

| Feature | Starting point |
| --- | --- |
| **Generated promos** | Create templates in **Generated Promos**, add matching show layers, preview, and save |
| **Voice-overs** | Install a voice provider and select it in the template |
| **AI wording** | Enable the writer in supported voice or text settings |
| **Credit squeeze** | Enable **Credit Squeeze** and choose panel content and frequency |
| **Background music** | Choose files or a music library in the feature's music controls |

See [Generated promos](generated-promos.md), [Local AI writer](local-ai.md), [Credit squeeze](credit-squeeze.md), and [Background music](background-music.md) for setup. Generated clips may remain unrendered until their lead time and watched-only conditions are met.

## YAML

```yaml
ad_breaks:
  Any channel:
    seasonal: true
    bumper_placement: StartAndEnd
    folders:
      - { path: 'D:\Media\Commercials\Any Channel\Ads', role: Ads }
      - { path: 'D:\Media\Commercials\Any Channel\Ads\Old', role: Skip }
      - { path: 'D:\Media\Commercials\Any Channel\Bumpers', role: Bumpers }
      - { path: 'D:\Media\Commercials\Any Channel\Block Start', role: BlockStart }
      - { path: 'D:\Media\Commercials\Any Channel\Block End', role: BlockEnd }
      - { path: 'D:\Media\Commercials\Any Channel\Filler', role: Filler }
    promos:
      - { type: UpNext, path: 'D:\Media\Commercials\Any Channel\Up Next', per_show: true, times: true }
channels:
  - id: toons
    ad_breaks: [Any channel, Kids channel]
```

See [Diagnosing ad breaks](schedule-performance.md#diagnosing-ad-breaks) when padding remains despite available clips.
