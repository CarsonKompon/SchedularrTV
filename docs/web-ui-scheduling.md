# Schedule blocks and anchors

**Blocks** reserve programming windows; **anchors** pin programmes to clock times. Configure both under a channel's **Schedule** tab.

## Add a programming window

1. Open **Schedule** and add a block.
2. Set **Name**, **Starts**, and **Ends**.
3. Choose **Recurrence** and any required days.
4. Select **Add a pool** under **What plays**.
5. Choose a collection, query, or picked titles.
6. Review **Day at a glance** and select **Save changes**.

An end time earlier than the start crosses midnight, such as **21:00–03:00**. A blank **Ends** creates an anchor slot instead of a window.

## Pin a show to a fixed start

1. Select **Add anchor** under **Channel anchors** or **Anchors inside this block**.
2. Set **Name**, **Time**, and **Episodes back to back**.
3. Choose days, or leave them empty for every day the scope is active.
4. Configure **What plays**.
5. Select **Save changes**.

A channel anchor applies independently of a block; a block anchor applies within its active block. Base rotation fills unclaimed time.

## Themed programming

Use a theme to replace a channel's lineup with a dedicated selection of shows and movies. To narrow the usual lineup to special episodes instead, use **Holidays**.

1. Open a channel's **Schedule → Themed programming → Add theme**.
2. Name the theme and choose **One day**, **Week**, **Calendar month**, **Number of days** or **Date range**. For **Week**, pick **The week of** a date to cover the Sunday through Saturday containing it, or choose a numbered or last week of a month. Numbered weeks start on the corresponding Sunday. For seven days starting on any weekday, use **Number of days** and enter `7`. Date ranges include both selected dates.
3. **Repeat** defaults to **Every year**. Choose **Once** for a one-time event. Dates use the channel's time zone.
4. Under **What plays during this theme**, choose picked shows and movies, a collection, a package show or a search rule. The eye beside a query previews the matching media.
5. To keep fixed-time shows and wheels, tick **Keep fixed-time anchors and wheel shows**. Select **Done**, then **Save changes**.

Themes run from local midnight through the end of the final day. Regular blocks, rotation and holiday rules resume afterward. Archive Follow takes priority. Use the arrows to order overlapping themes: the first enabled theme with playable media wins. A theme with no matches produces a warning and falls through to the next theme or normal lineup.

The guide keeps each title and lists the theme as an XMLTV category. See [YAML examples](yaml.md#themed-programming).

## Create a wheel show

1. In **Schedule**, select **Add wheel show** under **Channel anchors** or **Anchors inside this block**.
2. Set the time and days. For a weekly wheel, select one weekday.
3. In each program, choose **Picked titles** and pick one series, or use a collection or search rule. Use **Add program**, **Move up** and **Move down** to set the running order.
4. Optionally set **Umbrella title in the guide**. For example, viewers could see *Mystery Night* with *Columbo: Murder by the Book* beneath it. Leave it blank to list each series under its own name.
5. Save changes.

Each airing takes one turn. With three shows on Sundays, the first returns on the fourth Sunday with its next episode. **Episodes back to back** sets how many episodes to take from that turn's program. A program with no available media is skipped. See the [YAML example](yaml.md#wheel-shows).

## Build a package or wrapper show

Open **Library → TV shows → Package shows** and select **New package show**. A **segment** is a featured short or show that can also air on its own. An **interlude** is an extra clip, such as a host introducing the next cartoon, that only makes sense inside the episode.

### Easy mode

1. **Choose shows.** Name the package and select shows from the library. The arrows change the rotation order. Each source episode becomes one segment.
2. **Episode format.** Choose how to group the segments, set the number of episodes per season and optionally pick an opening and closing clip.
   - **Segment count** takes a fixed number per episode. With three shows and three segments, the first episode plays A1, B1, C1; the next plays A2, B2, C2. When a show runs out the others continue.
   - **Episode length** aims for a runtime in minutes, including the opening and closing clips. For example, a 22-minute episode could contain three 7-minute cartoons and a minute of wrapper clips. If the next segment is too long, a shorter one from another series can take its turn. The generator can go over when that gets closer. It never cuts a segment or skips ahead within a series. A long segment can get an episode to itself.
3. **Review.** Expand an episode to see its segments and their runtimes. Use **Back** to adjust the settings or **Create package show** to keep the lineup. The last episode may be shorter when the library runs out.

To rebuild from the current library, open the show and choose **Regenerate with wizard**. Selecting **Replace episodes** on the review screen replaces the existing episodes, including any manual cuts. Saving or rescanning alone does not regenerate them.

### Advanced mode

1. To start from scratch, choose **Advanced mode**, name the show and select **Create package show**. The first episode of season 1 opens automatically.
2. Optionally choose an opening clip and closing credits. Use the episode override for a different opening or credit reel on a particular episode.
3. Choose the first segment's source from the library. Leave both positions blank for a whole file, or set **Start** and **End** measured from the beginning of the file. For three seven-minute cartoons, set the first end to `7m`, choose **Continue file as next segment**, set the second end to `14m` and continue once more. Give each cut its own title.
4. Choose whether to keep, shorten, replace or skip the original intro. For example, for a segment beginning at `7m` with a 30-second intro, enter `450s` as the intro end. To shorten it to five seconds, select **Keep a shorter opening** and enter `5s` under **Keep first**.
5. To collect the original credits at the end, enter where each segment's credits begin. Those tails play together in segment order before the wrapper's closing clip. Use **Add interlude** for host clips, bumpers or skits between features, and move them into position.
6. Check the episode runtime and **Playback order**, then add more episodes or seasons. Save changes.

### Put the package on air

Open the package, choose a collection under **Use this show** and select **Add to collection**, or create a new collection there. In **Collections → Picked titles** you can also select **Package show**, add it alongside other shows and choose specific seasons or episodes. Select the collection in your channel's rotation or block and save changes.

In a channel, block, collection or wheel, choose **Package show → Complete episodes** to air a single guide listing with a season and episode number. **Individual segments** plays only the features, each with its own intro edits and credits. For ad-free gap filling, open the channel's **Breaks** tab, **Add a shorts pool**, choose **Package show → Individual segments**, and set the chance to **100%**. Only whole segments that fit are selected.

The files stay intact. An unavailable source or invalid range skips the affected episode with a schedule warning. Other usable segments can still play independently. See [Package show YAML](yaml.md#package-shows).

## Schedule a holiday or marathon

1. Add a block with its start and end times.
2. Set **Recurrence → A specific date**.
3. Choose **Repeat** and enter **Date**.
4. Select themed programming, optionally using a selector's **Advanced → Filter**.
5. Set **Priority** if another dated block competes for the time.
6. Select **Save changes**.

| **Repeat** | Date format | Example |
| --- | --- | --- |
| **Every year** | `MM-DD` | `12-25` |
| **Every month** | `DD` | `15` |
| **Once** | `yyyy-MM-dd` | `2026-12-25` |

For a weekly marathon, use **Recurrence → Certain days** instead. A show-specific pool keeps the marathon within one title; **Order** determines episode order.

## Play holiday episodes for a season

**Holidays**, at the bottom of **Schedule**, change *which episodes* play on certain days of the year without changing *which shows* play. A block (or the base rotation outside blocks) keeps its shows, but plays only their episodes that match the holiday's query: Christmas episodes in Christmas week, Halloween episodes through October.

1. Select **Add a holiday**.
2. Under **Days**, choose either:
    - **The same days every year**, with **From** and **To** as `MM-DD` (`05-01` to `05-05`). A **To** before **From** runs into the new year (`12-26` to `01-02`).
    - **The week of a day**, with a date as `MM-DD` (`12-25`). This is always the whole Sunday-to-Saturday week holding that day that year, whatever day of the week it falls on.
    - **A weekday of a month**, such as the 4th Thursday of November (Thanksgiving) or the last Monday of May (Memorial Day).
    - **Days from Easter**: Easter Sunday plus or minus a number of days (`-2` Good Friday, `-47` Mardi Gras, `49` Pentecost), Western or Orthodox.

    For the last two, choose what it **Covers**: a number of days from that day (Thanksgiving to Sunday is 4), **The long weekend holding it** (Friday to Monday, such as the 2nd Monday of October for Canadian Thanksgiving), or **The whole week holding it** (Sunday to Saturday). These dates are worked out for each year, with no internet lookup.
3. Optionally add **Weeks before** and **Weeks after**. The editor shows this year's and next year's days.
4. Enter **Holiday episodes**, a [query](scheduling.md#query-language) that picks them out, such as `plot:'christmas' OR plot:'xmas'`. For global and channel holidays, `plot:`, `plot CONTAINS` and `plot MATCHES` search titles, descriptions and tags. For example, `plot:'christmas'` also finds movies tagged `Christmas` or `Christmas Classics`. Use `description:` for the description alone or `tag:'Christmas'` for an exact tag.
5. Tick **Search the whole library** to look for holiday episodes everywhere instead of only in what the block plays.
6. Set **Minimum shows** and **Fill in from**, described below.
7. Select **Save changes**.

**Minimum shows** is how many different shows the holiday needs. With fewer, each show that has holiday episodes still gets its share of the slots (one show of a minimum of three plays a third of them, spread evenly). The rest come from **Fill in from**: a collection, or by default the usual episodes of what the block plays. The same happens when a holiday episode can't fit before the next block or anchor.

Notes:

- Holiday episodes play in their own order (shuffled unless set otherwise), so each show's usual run picks up where it left off once the holiday ends.
- Days are in the channel's time zone, and a programme counts by when it starts.
- When holidays overlap, the first one in the list applies; use **Move up** and **Move down** to order them.
- Anchors and Archive Follow slots aren't changed.
- **On** turns a holiday off without deleting it.

### Share holidays between channels

- **Copy from**, next to **Add a holiday**: pick another channel in the window that opens and select **Copy** to bring in all of its holidays. A holiday with the same name as one already on this channel replaces it. The copies are separate, so editing one doesn't change the other channel.
- **Global holidays**, under **Channel defaults**, apply to every channel, after each channel's own holidays: a channel holiday on the same days wins. They're edited the same way, and can be copied from a channel too. Untick **Also use the global holidays** on a channel's **Schedule** tab to leave them off that channel.

## Override the channel inside a block

| Control | Use |
| --- | --- |
| **Programme start interval / Maximum total break time per slot** | Change grid spacing and the combined limit for mid-rolls and the end break |
| **Fill a slot with more episodes of the same show** | Enable or disable stacking for this block |
| **Commercial brand tags** | Change the block's advertising brands |
| **Match seasonal / holiday commercial tags** | Apply seasonal commercial matching |
| **Block-specific interstitials and mid-rolls** | Replace inherited break settings |
| Plugin sections or **Settings for** in plugin tabs | Give the block its own promos, graphics, or credit treatment |

Unset overrides inherit from the channel. For interstitials and mid-rolls, select **Inherit from channel** to remove the override; stacking also offers an explicit inheritance choice.

See [Breaks and promos](web-ui-breaks.md) for break controls and the relevant plugin guide for its inheritance rules.

## Resolve overlaps

**Archive Follow** slots take precedence, followed by themed programming, block anchors, channel anchors, block windows, base rotation, and gap packing. A theme can keep anchors. Overlapping windows use priorities; lower-priority windows are clipped.

Check **Day at a glance** for configured timing and **Dashboard → Guide** for the published result. See [Layer precedence](scheduling.md#layer-precedence) for default priorities.

## Follow historical programming

Enable **Archive Follow**, then map archive labels under the channel's **Follow** tab. Mark a block **Follow Only** when it should supply mapped settings without running as ordinary programming.

Use **Archive schedules** to inspect or edit historical days. See [Archive Follow](archive-follow.md) for date selection, missing-media fallbacks, and episode assignments.
