# Build a 24/7 IPTV channel at home

**SchedularrTV** is a free, open-source IPTV scheduler. It turns TV shows and movies from Jellyfin or local folders into a continuous lineup with commercial breaks, channel bumpers and custom promos. **ErsatzTV Next** streams that lineup to a live TV player. You supply the media.

Here's how to make a channel that starts a new episode every half hour, like a traditional TV station. Start with a few episodes around 24 minutes long, a folder of commercials and a short channel ID.

## What do I need?

| Component | What it does |
| --- | --- |
| [SchedularrTV](https://schedularr.tv/#downloads) | Builds the schedule and lets you preview channels in a browser on Windows, macOS or Linux. |
| [Jellyfin or local files](local-library.md) | Supplies the episodes and movies. You can use local folders alone. |
| [ErsatzTV Next](ersatztv.md) and FFmpeg | Play the scheduled files as live streams and serve the playlist and guide. |
| An IPTV player or Jellyfin Live TV | Displays the channel lineup and electronic programme guide (EPG) on your viewing device. |

## Create a channel from your library

1. Follow the [installation guide](installation.md). Open `http://localhost:5252` on the scheduler computer, connect Jellyfin or add your media folders, and check the paths to ErsatzTV Next, FFmpeg and FFprobe.
2. Open **Channels → New channel → Guided setup**. Choose a channel name and number. Pick the shows for your regular rotation. Use [collections](web-ui-collections.md) if you want to reuse a selection across channels.
3. Under **General → Scheduling grid**, set **Programme start interval** to `30m`. Leave **Maximum total break time per slot** blank for this example. Save and check the dashboard guide.
4. Use the channel's **Watch live** button to test playback. Once the rotation works, you can [schedule a Saturday morning block or pin a movie to 8 PM](web-ui-scheduling.md).

## How do I insert my own commercials?

Open **Programming → Ad breaks → New ad break**. Choose **Simple setup**. Add the commercial folder under ads and the station ID under bumpers. Choose whether the ID opens or closes the break. Preview the break, save it, then select it on the channel's **Ad breaks** tab and save changes.

An episode starting at 7:00 and running for 24 minutes leaves six minutes until 7:30. With mid-rolls off, the break starts at 7:24. To split the break, enable **Auto** mid-rolls and try a 12-minute segment with a two-minute maximum interruption. With one cut, two minutes go inside the episode and four minutes remain after it. Bumpers and promos use part of that time.

The [ad break guide](web-ui-breaks.md#simple-setup) covers clip length limits, seasonal commercials and previews. For natural cuts in videos without chapter markers, try [Auto Chapters](auto-chapters.md).

## How do I make an Up Next promo?

There are two ways to announce the 7:30 show:

- **Use a finished clip.** Enable **Promos** and assign a video to **Up Next** in your ad break. For a library of show-specific clips, use [promo folders](web-ui-breaks.md#set-up-promos) such as `Up Next/Top Cat/clip.mp4`.
- **Generate it from the schedule.** Install [Generated Promos](generated-promos.md), enable **Promos**, and open the channel's **Generated Promos** tab. Create an **Up Next** template with the matching show layer, title and artwork. Render a preview and save. The same template can announce a different show tomorrow.

For a banner that appears **over** the episode instead of taking time in a break, use [Overlays](overlays.md). To show the next programme beside the closing credits, use [Credit squeeze](credit-squeeze.md).

## How do I watch on another device?

Add the M3U playlist as the channel source and XMLTV as the guide source in your player. For example, if the computer running ErsatzTV Next has the address `192.168.1.50`, the default URLs are:

| Player setting | Example URL |
| --- | --- |
| M3U playlist | `http://192.168.1.50:8409/channels.m3u` |
| XMLTV guide | `http://192.168.1.50:8409/xmltv.xml` |

Replace the example address with your server's LAN address. Use `localhost` only on that server. If the guide appears but playback fails, [test the stream separately](troubleshooting.md).

## Can I add existing live channels too?

Yes. [IPTV passthrough](iptv.md) puts external M3U feeds beside your own channels in the same guide. Those feeds keep the provider's schedule. For custom ad breaks and promos, use a channel you schedule from your own media.
