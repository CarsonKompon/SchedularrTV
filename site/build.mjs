import { copyFileSync, cpSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { Marked } from 'marked';
import GithubSlugger from 'github-slugger';
import { directory, escape, guideMetadata, home, metadata, origin } from './search.mjs';

const repo = 'CarsonKompon/SchedularrTV';
const github = `https://github.com/${repo}`;
const response = await fetch(`https://api.github.com/repos/${repo}/releases/latest`, {
  headers: process.env.GITHUB_TOKEN ? { Authorization: `Bearer ${process.env.GITHUB_TOKEN}` } : {},
  signal: AbortSignal.timeout(20000)
});
if (!response.ok) throw new Error(`Latest release lookup failed: ${response.status}`);
const release = await response.json();
const version = release.tag_name;
if (!/^v[\d.]+$/.test(version)) throw new Error(`Unexpected stable release tag: ${version}`);

function download(suffix) {
  const name = `SchedularrTV-${version}-${suffix}`;
  const asset = release.assets.find(a => a.name === name);
  if (!asset) throw new Error(`Missing release asset: ${name}`);
  return asset.browser_download_url;
}

rmSync('dist', { recursive: true, force: true });
mkdirSync('dist/docs', { recursive: true });
cpSync('assets', 'dist/assets', { recursive: true });
copyFileSync('../src/SchedularrTV.Service/wwwroot/mark.svg', 'dist/assets/mark.svg');
copyFileSync('../brand/mark-mono.svg', 'dist/assets/mark-mono.svg');
const font = 'node_modules/@fontsource-variable/inter';
copyFileSync(`${font}/files/inter-latin-wght-normal.woff2`, 'dist/assets/inter.woff2');
copyFileSync(`${font}/LICENSE`, 'dist/assets/inter-LICENSE.txt');

const read = file => readFileSync(file, 'utf8');
const shell = read('layout.html');
const pages = [];
function page(file, info, body) {
  const root = file.startsWith('docs/') ? '../' : './';
  const url = `${origin}/${file.replace(/(^|\/)index\.html$/, '$1')}`;
  pages.push(url);
  const html = shell.replaceAll('{{root}}', root)
    .replace('{{metadata}}', () => metadata({ ...info, url }, version, github))
    .replace('{{body}}', () => body);
  writeFileSync(`dist/${file}`, html);
}

const homepage = read('index.html').replaceAll('{{version}}', version)
  .replaceAll('{{release}}', release.html_url)
  .replace(/\{\{asset:([a-z0-9.-]+)\}\}/g, (_, suffix) => download(suffix));
page('index.html', home, homepage);

// Render the same guides shipped with the app. Preserve GitHub-style section links.
const groups = {
  'Getting started': ['home-iptv', 'installation', 'web-ui', 'local-library', 'ersatztv', 'import', 'troubleshooting'],
  'Programming': ['web-ui-channels', 'web-ui-collections', 'web-ui-scheduling', 'web-ui-breaks', 'video-encoding', 'stats', 'web-ui-maintenance'],
  'Plugins': ['plugins', 'generated-promos', 'overlays', 'credit-squeeze', 'auto-chapters', 'archive-follow', 'local-ai', 'radio', 'background-music', 'news', 'tv-guide', 'streamers', 'iptv', 'web-channels', 'weatherstar'],
  'Reference': ['configuration', 'yaml', 'scheduling', 'rest-api', 'schedule-performance', 'plugin-development', 'development']
};
const guides = new Map();
for (const file of readdirSync('../docs').filter(f => f.endsWith('.md'))) {
  const source = read(`../docs/${file}`);
  const id = file.slice(0, -3);
  const title = source.match(/^# (.+)/m)[1].trim();
  if (!Object.values(groups).flat().includes(id)) groups.Reference.push(id);
  const slugger = new GithubSlugger();
  const markdown = new Marked({
    renderer: {
      heading({ depth, tokens }) {
        const text = this.parser.parseInline(tokens);
        const slug = slugger.slug(text.replace(/<[^>]+>/g, ''));
        return `<h${depth} id="${slug}">${text}</h${depth}>\n`;
      }
    },
    walkTokens(token) {
      if (token.type !== 'link') return;
      if (token.href.startsWith('../')) token.href = `${github}/tree/main/${token.href.slice(3)}`;
      else token.href = token.href.replace(/^([\w-]+)\.md(?=#|$)/, '$1.html');
    }
  });
  const info = { ...guideMetadata(id, title, source), label: title, markdown: `${origin}/docs/${id}.md` };
  // Keep sibling .md links usable in the plain-text edition too.
  writeFileSync(`dist/docs/${file}`, source.replaceAll('](../', `](${github}/tree/main/`));
  guides.set(id, { title, html: markdown.parse(source), info });
}

function guideList(active) {
  return Object.entries(groups).map(([heading, ids]) => `
    <section><h2>${heading}</h2>${ids.map(id =>
      `<a href="${id}.html"${active === id ? ' aria-current="page"' : ''}>${guides.get(id).title}</a>`
    ).join('')}</section>`).join('');
}
page('docs/index.html', { ...directory, label: 'Documentation' },
  `<main class="wrap directory"><h1>SchedularrTV documentation</h1><div class="guide-list">${guideList()}</div></main>`);
for (const [id, guide] of guides) {
  page(`docs/${id}.html`, guide.info, `
    <main class="wrap reader">
      <nav class="guide-list" aria-label="Guides">${guideList(id)}</nav>
      <article><a href="./">← All guides</a>${guide.html}
        <a href="${id}.md">Read as Markdown</a> · <a href="${github}/blob/main/docs/${id}.md">View source on GitHub ↗</a>
      </article>
    </main>`);
}

writeFileSync('dist/robots.txt', `User-agent: *\nAllow: /\n\nSitemap: ${origin}/sitemap.xml\n`);
writeFileSync('dist/sitemap.xml', `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${pages.map(url => `  <url><loc>${escape(url)}</loc></url>`).join('\n')}
</urlset>
`);
const sections = Object.entries(groups).map(([heading, ids]) => {
  const links = ids.map(id => {
    const { label, markdown, description } = guides.get(id).info;
    return `- [${label}](${markdown}): ${description}`;
  });
  return `## ${heading}\n\n${links.join('\n')}`;
});
writeFileSync('dist/llms.txt', `# SchedularrTV

> SchedularrTV is a free, open-source IPTV scheduler for building home TV channels from Jellyfin or local media. It schedules shows, custom commercials, bumpers and promos. ErsatzTV Next streams the channels to IPTV players via an M3U playlist and XMLTV guide.

SchedularrTV runs on Windows, macOS and Linux. Playback requires ErsatzTV Next and FFmpeg. Jellyfin is optional. The IPTV passthrough plugin carries existing feeds with their original schedules.

## Project

- [Official site and downloads](${origin}/#downloads): Latest stable release ${version}.
- [Documentation](${origin}/docs/): Browsable HTML guides.
- [Source code](${github}): MIT license, issues and release history.

${sections.join('\n\n')}
`);
console.log(`Built ${version} with ${guides.size} guides in site/dist`);
