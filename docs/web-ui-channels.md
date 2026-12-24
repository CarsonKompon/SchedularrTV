# Create and tune channels

**Channels** defines channel identity, fallback programming, and playback settings. Blocks, anchors, and breaks build on this foundation.

## Create a channel

1. Open **Channels → New channel → Guided setup**.
2. Choose programming, time slots, commercials, and an optional block.
3. Complete the wizard and review the channel editor.
4. Select **Save changes** if the unsaved-changes bar appears.
5. Check **Dashboard → Guide**.
6. Select the channel's play button on **Channels** to test video.

**Empty channel** opens a blank editor. Assign a unique **ID** and **Number**, a display **Name**, and optional group and logo.

## Disable a channel

In **General**, clear **Include channel in schedule and guide** and save. This removes the channel from the lineup, guide and always-on playback while keeping its settings. Its mirrors also go off air. Recheck the box and save to restore it.

For plugin channels such as IPTV and Streamers, clear **Include in schedule and guide** on the **Channels** tile and save. Disabled feeds stay on the page so you can re-enable them. The provider must still be enabled and offering the feed.

## Create a delayed feed

In the first step of **Guided setup**, give the feed its own name and number. Under **Programming source**, choose **Mirror** followed by the source channel. Set **Mirror delay** to `180` minutes for a West Coast feed, or `0` for a simulcast. You can change both in **General**. Mirrors repeat the source's programmes and breaks with their own branding and playback settings. Choose a scheduled channel as the source; mirrors cannot point to other mirrors.

Search by channel name or number, or look for the channel logo. Negative delays air the source earlier: with `-180`, the source's 8 PM show airs at 5 PM on the mirror. You can shift up to seven days in either direction.

The scheduler plans ahead for early feeds and keeps enough history for delayed feeds. When no earlier schedule is available, such as after a restart, it plans the missing hours from the source's programming rules.

## Refresh the guide

Select **Dashboard → Guide → Refresh schedule** to rebuild and publish from saved settings. The current slot continues playing. The button shows a spinner and is disabled while a build is running.

## Renumber channels

Select **Channels → Renumber** to change every channel's number in one list. Type new numbers directly, or use **Number in list order from … counting by …** to renumber the whole lineup in one step (numbers held by plugin channels are skipped). Duplicate numbers are flagged before you can apply. Select **Apply**, then **Save changes**. Plugin channels are shown for reference; change their numbers on the plugin's page.

## Set fallback programming

1. Open **General → Default programming**.
2. Select **Choose what plays** if none exists.
3. Choose **Collection**, **Search rule (advanced)**, or **Picked titles** under **Source**.
4. Set **Order** and **How titles take turns**.
5. Select **Save changes**.

Base rotation fills time outside blocks and anchors. See [Collections and media selection](web-ui-collections.md) for ordering, filters, and version preferences.

## Align programme starts

Open **General → Scheduling grid**.

| Control | Effect |
| --- | --- |
| **Programme start interval** | Round programme endings to an interval such as `30m`; the remainder becomes break time |
| **Maximum total break time per slot** | Cap the combined time for mid-rolls and the break after the programme. Leave blank to use the full grid gap. |
| **Fill a slot with more episodes of the same show** | Add whole episodes before filling the remaining time |
| **Grid anchor** | Measure boundaries from a chosen date and time instead of local midnight |
| **Match seasonal commercial tags** | Select commercials matching configured seasons, dates, and holidays |

A blank grid gives back-to-back rotation programming without grid-created breaks. Use [Breaks and promos](web-ui-breaks.md) to fill gaps and [Blocks and anchors](web-ui-scheduling.md) to reserve fixed times.

## Copy another channel's settings

1. Open the destination channel.
2. Select **Copy settings** and choose the source.
3. Select **Copy settings**.
4. Review the copied programming and select **Save changes**.

Copying replaces scheduling settings while retaining the destination's identity, logo, and playback history. Collection references remain shared; other copied scheduling settings are independent.

## Set encoding and continuous playback

| Location | Action |
| --- | --- |
| **Playback → Encoding** | Override hardware, picture size, or bitrate for this channel |
| **App settings → Video encoding → ErsatzTV channels** | Set defaults inherited by channels |
| **Playback → Play around the clock (24/7)** | Keep encoding continuously for faster tuning |
| Watched-status choice under **Playback** | Decide whether continuous playback triggers watched-only features |

Continuous playback consumes encoding resources without viewers. Inspect **Performance** after enabling it; see [ErsatzTV integration](ersatztv.md#keep-a-channel-running) for keepalive and viewer-count behavior.

## Add advanced channel features

| Tab | Use |
| --- | --- |
| **Stats** | Inspect viewers and adjust show frequency through [viewer-aware scheduling](stats.md) |
| **Follow** | Match historical dates, blocks, and episodes with [Archive Follow](archive-follow.md) |
| **Generated Promos** | Design [rendered announcements](generated-promos.md) |
| **Overlays** | Add [logos and timed graphics](overlays.md) |
| **Credit Squeeze** | Add [end-credit panels](credit-squeeze.md) |

Plugin tabs require their plugins to be enabled. Complete external channels from **IPTV** and **Streamers** use their plugin editors instead of this channel editor.

For resets and recovery, see [Settings and maintenance](web-ui-maintenance.md).
