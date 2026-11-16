# Import channels

Import ErsatzTV or Tunarr schedules from a database copy. The source application can remain running.

## Run the import

1. Open the Web UI on the scheduler's computer.
2. Select **Channels → New channel → Import from ErsatzTV or Tunarr**.
3. Choose the source database or its data folder.
4. Review the detected channels and unmatched programmes.
5. Select the channels to import. For ErsatzTV, leave **Keep watermarks and graphics elements as overlays** ticked to bring them too (needs the [Overlays](overlays.md) plugin).
6. Complete the import.
7. Review imported programming and save any remaining unsaved changes.

The importer backs up the schedule before saving. If the editor already has unsaved changes, imported channels remain staged with those changes.

## Locate the database

| Source | File | Common locations |
| --- | --- | --- |
| **ErsatzTV legacy** | `ersatztv.sqlite3` | `%LOCALAPPDATA%\ersatztv`, `~/.local/share/ersatztv`, Docker mount for `/root/.local/share/ersatztv` |
| **Tunarr** | `db.db`, with `channel-lineups` beside it | `%APPDATA%\tunarr`, `~/.local/share/tunarr`, Docker mount for `/config/tunarr` |

The import reads legacy ErsatzTV databases; [ErsatzTV Next](ersatztv.md) is the playback engine for the resulting channels.

## Review the translation

| Source configuration | Imported result |
| --- | --- |
| ErsatzTV fixed-start items | Blocks ending at the next fixed start |
| ErsatzTV untimed items | Base rotation |
| ErsatzTV alternate schedules and block templates | Blocks with matching days and times |
| ErsatzTV collections and multi-collections | Shared collections |
| ErsatzTV fallback filler | Channel filler |
| Tunarr time slots | Timed blocks |
| Tunarr random slots | Weighted base rotation |
| Tunarr plain programme list | Show and movie rotation |
| Tunarr custom shows | Shared collections |
| Tunarr filler lists | Channel filler |
| Channel icons | Channel logos |
| ErsatzTV watermarks and graphics elements (optional) | The channel's own overlays |

### Watermarks and graphics elements

With **Keep watermarks and graphics elements as overlays** ticked, each channel brings over its own watermark, its playout deco's watermarks and graphics elements (a deco that overrides or disables the channel's is respected), and those set on its schedule items and block items. Pictures and videos are copied into the scheduler's `assets/overlays` folder. To bring them into a channel that already exists, use **From ErsatzTV** on its [Overlays](overlays.md#import-from-ersatztv) tab.

| ErsatzTV | Overlay |
| --- | --- |
| Watermark (permanent) | File overlay, a screen bug shown throughout, breaks included |
| Watermark (intermittent) | Every few minutes by the clock, for its duration |
| Watermark showing the channel logo | File overlay showing the ErsatzTV channel's logo |
| Location, size, margins, opacity, "place within source content" | Anchor, width, margins, opacity, **Keep inside the picture** |
| Image element | File overlay; `location_x`/`location_y` become top-left margins |
| Motion element | File overlay with its video; `loop` loops, `hold` and `disappear` hold the last frame |
| Text element | Design with one text layer: its base style's font, size, weight, colour and halo (as an outline) |

- Template values become text tokens: `MediaItem_ShowTitle` → `{title}`, `MediaItem_Title` → `{episode}` (or `{title}` when the template doesn't use the show title), `MediaItem_ShowYear`/`MediaItem_ReleaseDate` → `{year}`. Others, and `{{ if … }}` conditions, are dropped and noted.
- Graphics set on only some schedule items or blocks show on the whole channel; move them to a block's overlays if needed.
- Not brought over: subtitle and script elements, opacity expressions, ErsatzTV's built-in resource watermarks, and image elements whose file is a template value.
- ErsatzTV in Docker: graphics elements are read from `templates/graphics-elements` beside the database, and watermark pictures from `cache/artwork/watermarks`, so copy those folders along with the database.

Matching uses media IDs, file paths, then show/season/episode or movie title/year. A channel number already in use moves to the next free number.

## Resolve unsupported items

- Recreate **ErsatzTV sequential or scripted schedules** manually
- Rebuild **smart collections and searches** with scheduler queries
- Recreate **ErsatzTV playlists, music, and other-video programming** with supported sources
- Replace **Tunarr redirects** with explicit programming
- Review **More** for unmatched media and import notes
- Configure **commercials and promos** in the imported channel
