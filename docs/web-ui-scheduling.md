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

## Create a wheel show

1. In **Schedule**, select **Add wheel show** under **Channel anchors** or **Anchors inside this block**.
2. Set the time and days. For a weekly wheel, select one weekday.
3. In each program, choose **Picked titles** and pick one series, or use a collection or search rule. Use **Add program**, **Move up** and **Move down** to set the running order.
4. Optionally set **Umbrella title in the guide**. For example, viewers could see *Mystery Night* with *Columbo: Murder by the Book* beneath it. Leave it blank to list each series under its own name.
5. Save changes.

Each airing takes one turn. With three shows on Sundays, the first returns on the fourth Sunday with its next episode. **Episodes back to back** sets how many episodes to take from that turn's program. A program with no available media is skipped. See the [YAML example](yaml.md#wheel-shows).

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
4. Enter **Holiday episodes**, a [query](scheduling.md#query-language) that picks them out, such as `plot:'christmas' OR plot:'xmas'`. `plot:` finds the words anywhere in an episode's description.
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
| **Pad programmes to / Longest break** | Change grid spacing and break cap |
| **Fill a slot with more episodes of the same show** | Enable or disable stacking for this block |
| **Commercial brand tags** | Change the block's advertising brands |
| **Match seasonal / holiday commercial tags** | Apply seasonal commercial matching |
| **Block-specific interstitials and mid-rolls** | Replace inherited break settings |
| Plugin sections or **Settings for** in plugin tabs | Give the block its own promos, graphics, or credit treatment |

Unset overrides inherit from the channel. For interstitials and mid-rolls, select **Inherit from channel** to remove the override; stacking also offers an explicit inheritance choice.

See [Breaks and promos](web-ui-breaks.md) for break controls and the relevant plugin guide for its inheritance rules.

## Resolve overlaps

**Archive Follow** slots take precedence, followed by block anchors, channel anchors, block windows, base rotation, and gap packing. Overlapping windows use priorities; lower-priority windows are clipped.

Check **Day at a glance** for configured timing and **Dashboard → Guide** for the published result. See [Layer precedence](scheduling.md#layer-precedence) for default priorities.

## Follow historical programming

Enable **Archive Follow**, then map archive labels under the channel's **Follow** tab. Mark a block **Follow Only** when it should supply mapped settings without running as ordinary programming.

Use **Archive schedules** to inspect or edit historical days. See [Archive Follow](archive-follow.md) for date selection, missing-media fallbacks, and episode assignments.
