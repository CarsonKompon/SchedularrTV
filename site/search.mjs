// Use the public domain even when the build runs on a GitHub Actions host.
export const origin = 'https://schedularr.tv';
export const home = {
  title: 'SchedularrTV – Free IPTV Scheduler for Jellyfin & Local Media',
  description: 'Build 24/7 TV channels from Jellyfin or local files. Schedule shows, insert custom ads and bumpers, and generate Up Next promos for your home IPTV guide.'
};
export const directory = {
  title: 'SchedularrTV Documentation – Home IPTV Setup & Channel Guides',
  description: 'Set up SchedularrTV with ErsatzTV Next, connect an IPTV player, and learn how to schedule channels, commercial breaks, promos and on-screen graphics.'
};

// Short navigation labels come from the guides. Search titles can give more context.
const topics = {
  'web-ui': ['SchedularrTV Web Interface Guide', 'Find the dashboard, channel editor, library, ad break settings and playback controls in the SchedularrTV web interface.'],
  'local-ai': ['Write TV Promo Scripts with Local AI', 'Connect a local language model or AI server to write voice-over scripts and captions for scheduled TV promos.'],
  'background-music': ['Background Music for TV Promos and Guide Channels', 'Choose music from folders or your library for promo templates, news bulletins, web shows and TV guide channels.'],
  'radio': ['Create a Radio Channel with Album Art and Lyrics', 'Schedule internet radio or music from your library with cover art, lyrics and an audio visualizer on your home TV network.'],
  'news': ['Create a TV News Channel from RSS Feeds', 'Turn RSS or Atom feeds into scheduled TV bulletins with optional weather, sports, market updates and narration.'],
  'streamers': ['Schedule Twitch and YouTube Streams on IPTV', 'Combine live broadcasters, replays and chat on a TV channel and choose which stream takes priority when several are live.'],
  'web-channels': ['Turn a Web Page into a TV Channel', 'Schedule a live web page, retro weather display or clock alongside shows and movies on a custom IPTV channel.'],
  'plugin-development': ['Build a SchedularrTV Plugin', 'Start with the .NET sample plugin, define settings, add editor components and integrate new media sources or playout processors.'],
  'rest-api': ['SchedularrTV REST API Reference', 'Use the local HTTP API to inspect the channel lineup, read schedules and automate SchedularrTV from other tools.'],
  'home-iptv': ['Build a 24/7 IPTV Channel with Jellyfin or Local Files', 'Follow a home TV channel from a 24-minute episode to a 30-minute slot with custom commercials, an Up Next promo, an M3U playlist and an XMLTV guide.'],
  'web-ui-breaks': ['Custom TV Ads, Bumpers & Mid-Roll Breaks', 'Insert your own commercial clips, station IDs and seasonal ads into scheduled TV channels. Preview breaks and place mid-rolls at chapter markers or timed intervals.', 'coming-up'],
  'generated-promos': ['Create Custom TV Promos & Up Next Announcements', 'Make schedule-driven TV promos with show clips, artwork, airtimes, voice-overs and music. Preview reusable Up Next and Coming Up templates in SchedularrTV.', 'promo'],
  'web-ui-channels': ['Create IPTV Channels and Time-Shifted Feeds', 'Create a channel, choose a programming source, assign a logo and number, set the scheduling grid and test live playback with ErsatzTV Next.', 'channels'],
  'web-ui-scheduling': ['Schedule TV Blocks, Marathons & Holiday Specials', 'Plan a daily TV lineup with recurring programming blocks, fixed start times, themed days and holiday episodes from your library.', 'schedule'],
  'web-ui-collections': ['Organize Shows & Movies for Custom TV Channels', 'Build reusable collections, filter Jellyfin or local media by metadata, control episode order and add show intros and outros.'],
  'ersatztv': ['Connect ErsatzTV Next to an IPTV Player', 'Publish your SchedularrTV lineup to ErsatzTV Next, find the M3U playlist and XMLTV guide URLs, and test playback on your home network.'],
  'installation': ['Install SchedularrTV on Windows, macOS or Linux', 'Download and run the self-hosted IPTV scheduler, configure FFmpeg and ErsatzTV Next, and connect Jellyfin or local media folders.'],
  'local-library': ['Build TV Channels from Local Media Without Jellyfin', 'Scan local TV, movie and music folders, read NFO metadata and organize files for scheduled playback without a media server.'],
  'iptv': ['Add IPTV Feeds from M3U Playlists', 'Combine existing live streams and XMLTV listings with your custom channels in one guide using the IPTV passthrough plugin.', 'feeds'],
  'overlays': ['Custom TV Channel Logos, Overlays & Lower Thirds', 'Add channel logos, programme announcements, captions and animated graphics over video during ErsatzTV Next playback.', 'overlay'],
  'credit-squeeze': ['Show Promos Beside TV End Credits', 'Shrink end credits to make room for the next programme, a custom promo or commercials using the Credit squeeze plugin.', 'credit-squeeze'],
  'auto-chapters': ['Detect Ad Break Points with Auto Chapters', 'Find fades to black and silence in videos without chapters to place more natural mid-roll commercial breaks.'],
  'tv-guide': ['Create a Scrolling TV Guide Channel', 'Turn your published programme listings into a retro TV guide channel with a video panel, commercials and background music.'],
  'import': ['Import Channels from Tunarr or ErsatzTV', 'Move an existing TV lineup into SchedularrTV from a database copy and review the imported programming.'],
  'archive-follow': ['Recreate Historical TV Schedules with Archive Follow', 'Map archived schedules to shows in your media library and use normal channel programming when a match is missing.'],
  'scheduling': ['TV Scheduling Rules & Media Library Queries', 'Learn how SchedularrTV fills a programme grid, rotates episodes, selects media with queries and splits shows for mid-roll ads.', 'schedule']
};

export function guideMetadata(id, label, source) {
  if (Object.hasOwn(topics, id)) {
    const [title, description, image] = topics[id];
    return { title: `${title} | SchedularrTV`, description, image };
  }
  const intro = source.split(/\r?\n\s*\r?\n/)[1].replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
    .replace(/[*`]/g, '').replace(/\s+/g, ' ').trim();
  const description = intro.length <= 165 ? intro : intro.slice(0, 160).replace(/\s+\S*$/, '') + '…';
  return { title: `${label} | SchedularrTV`, description };
}

export const escape = text => text.replaceAll('&', '&amp;').replaceAll('"', '&quot;')
  .replaceAll('<', '&lt;').replaceAll('>', '&gt;');

export function metadata({ url, title, description, image = 'guide', label, markdown }, version, github) {
  const card = `${origin}/assets/${image}.webp`;
  const site = { '@id': `${origin}/#website` };
  const app = { '@id': `${origin}/#software` };
  const page = {
    '@type': markdown ? 'TechArticle' : label ? 'CollectionPage' : 'WebPage',
    url, name: title, description, image: card, inLanguage: 'en', isPartOf: site, about: app
  };
  const graph = [
    { ...site, '@type': 'WebSite', name: 'SchedularrTV', url: `${origin}/` },
    page
  ];
  if (!label) {
    page.mainEntity = app;
    graph.push({
      ...app, '@type': 'SoftwareApplication', name: 'SchedularrTV', url, description,
      applicationCategory: 'MultimediaApplication', operatingSystem: ['Windows', 'macOS', 'Linux'],
      softwareVersion: version, downloadUrl: `${origin}/#downloads`, sameAs: github,
      license: `${github}/blob/main/LICENSE`, screenshot: card,
      offers: { '@type': 'Offer', price: 0, priceCurrency: 'USD' },
      featureList: ['IPTV channel scheduling', 'Custom commercial breaks and bumpers', 'Generated TV promos', 'XMLTV programme guide']
    });
  } else {
    const crumbs = [['SchedularrTV', `${origin}/`], ['Documentation', `${origin}/docs/`]];
    if (markdown) {
      page.headline = label;
      crumbs.push([label, url]);
    }
    graph.push({
      '@type': 'BreadcrumbList',
      itemListElement: crumbs.map(([name, item], i) => ({ '@type': 'ListItem', position: i + 1, name, item }))
    });
  }
  const data = JSON.stringify({ '@context': 'https://schema.org', '@graph': graph }).replaceAll('<', '\\u003c');
  return [
    `<title>${escape(title)}</title>`,
    `<meta name="description" content="${escape(description)}">`,
    `<link rel="canonical" href="${url}">`,
    ...(markdown ? [`<link rel="alternate" type="text/markdown" href="${markdown}">`] : []),
    '<meta name="robots" content="max-image-preview:large">',
    '<meta property="og:site_name" content="SchedularrTV">',
    `<meta property="og:type" content="${markdown ? 'article' : 'website'}">`,
    `<meta property="og:url" content="${url}">`,
    `<meta property="og:title" content="${escape(title)}">`,
    `<meta property="og:description" content="${escape(description)}">`,
    `<meta property="og:image" content="${card}">`,
    '<meta name="twitter:card" content="summary_large_image">',
    `<script type="application/ld+json">${data}</script>`
  ].join('\n  ');
}
