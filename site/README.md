# SchedularrTV website

The static site builds from `site/` and the app's Markdown guides in `docs/`. It uses the latest stable GitHub release for direct downloads. A missing archive fails the build so the previous deployment stays available.

## Preview

From `site/`, using Node.js 22 and Python 3:

```sh
npm ci --ignore-scripts
npm run build
python -m http.server 8000 --bind 127.0.0.1 --directory dist
```

Open <http://127.0.0.1:8000/>. Rebuild after edits. The build needs access to the GitHub API. Only the rotating showcase requires JavaScript.

The website and app share `src/SchedularrTV.Service/wwwroot/mark.svg`. Keep its `tv` and `guide` paths in the 64×64 view box for the tray. After edits, run `python brand/generate.py` from the repository root to refresh the monochrome SVG and native icons.

The WebP screenshots and silent WebM clips come from a personal installation. Check new captures for private paths and provider details. Third-party media and trademarks in the examples are not covered by the project's MIT license.

## Publish

Set **Settings → Pages → Build and deployment → Source** to **GitHub Actions**. After the workflow is on `main`, run **Actions → GitHub Pages → Run workflow** or let a successful push build deploy it. The workflow refreshes the site after main and version-tag builds, including releases created by Actions.

The default project URL is <https://carsonkompon.github.io/SchedularrTV/>. Only `site/dist/` is uploaded.
