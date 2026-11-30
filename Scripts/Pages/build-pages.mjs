// Makes the published project page readable by search engines in every language: a page of its own for each language
// of the tables in assets/site.js (<language>/index.html, the English page stays at the root), the links between the
// languages (hreflang), the canonical address of each page, the description of the application for machines
// (JSON-LD) in each language, its questions and answers (FAQPage), sitemap.xml and robots.txt. A language page also carries the English texts as data, so
// the page can still switch languages in place.
//
//   node build-pages.mjs <the page folder> <the published folder> <the address of the site> [--disallow <path>]...
//
// The page folder is the source (Sources/Apps/<App>.Pages): only read. The published folder already holds its copy;
// its index.html gets the head of the English page, the language pages, sitemap.xml and robots.txt are written next
// to it. Plain Node, nothing to install: the workflow of the page runs it after the copy.
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { join } from 'node:path';
import vm from 'node:vm';

// The command line: two folders, the address and any number of paths robots.txt keeps out of search engines.
function parseArguments(args) {
  const positional = [];
  const disallow = [];
  for (let i = 0; i < args.length; i++) {
    if (args[i] === '--disallow') { disallow.push(args[++i]); } else { positional.push(args[i]); }
  }
  if (positional.length !== 3) {
    console.error('Usage: node build-pages.mjs <page folder> <published folder> <site address> [--disallow <path>]...');
    process.exit(2);
  }
  const site = positional[2].endsWith('/') ? positional[2] : positional[2] + '/';
  return { source: positional[0], target: positional[1], site, disallow };
}

// The object literal of `var texts = { … };` in site.js, read as JavaScript in a sandbox with nothing in it.
function readTexts(siteScript) {
  const start = siteScript.indexOf('var texts = {');
  if (start < 0) { throw new Error('site.js has no "var texts = {".'); }
  const open = siteScript.indexOf('{', start);
  let depth = 0;
  let quote = null;
  for (let i = open; i < siteScript.length; i++) {
    const c = siteScript[i];
    if (quote) {
      if (c === '\\') { i++; } else if (c === quote) { quote = null; }
      continue;
    }
    if (c === '\'' || c === '"' || c === '`') { quote = c; } else if (c === '{') { depth++; } else if (c === '}') {
      depth--;
      if (depth === 0) { return vm.runInNewContext('(' + siteScript.slice(open, i + 1) + ')', {}, { timeout: 1000 }); }
    }
  }
  throw new Error('The texts of site.js do not close.');
}

// Where an element that opens at `from` (its tag name `tag`) ends: the end of its opening tag and the start and the
// end of its closing tag, counting elements of the same name inside it.
function findElement(html, from, tag) {
  const openEnd = html.indexOf('>', from) + 1;
  const pattern = new RegExp('<(/?)' + tag + '(?=[\\s>/])', 'gi');
  pattern.lastIndex = openEnd;
  let depth = 1;
  let match;
  while ((match = pattern.exec(html)) !== null) {
    depth += match[1] ? -1 : 1;
    if (depth === 0) {
      return { openEnd, closeStart: match.index, closeEnd: html.indexOf('>', match.index) + 1 };
    }
  }
  throw new Error('<' + tag + '> at ' + from + ' does not close.');
}

// The page in another language: the inside of every element with data-t and the alt of every data-t-alt from the
// table; an element inside a translated one goes with it. Keys the table lacks keep their English and are reported.
function translate(html, table, language) {
  const missing = [];
  let result = '';
  let position = 0;
  const pattern = /<([a-zA-Z][a-zA-Z0-9]*)\b[^>]*\sdata-t="([^"]+)"[^>]*>/g;
  let match;
  while ((match = pattern.exec(html)) !== null) {
    if (match.index < position) { continue; }
    const element = findElement(html, match.index, match[1]);
    const key = match[2];
    result += html.slice(position, element.openEnd);
    if (Object.prototype.hasOwnProperty.call(table, key)) {
      result += table[key];
    } else {
      missing.push(key);
      result += html.slice(element.openEnd, element.closeStart);
    }
    position = element.closeStart;
    pattern.lastIndex = element.closeStart;
  }
  result += html.slice(position);

  result = result.replace(/<[^>]*\sdata-t-alt="([^"]+)"[^>]*>/g, (tag, key) => {
    if (!Object.prototype.hasOwnProperty.call(table, key)) { missing.push(key); return tag; }
    return tag.replace(/\salt="[^"]*"/, ' alt="' + escapeAttribute(table[key]) + '"');
  });

  if (missing.length) { console.warn('::warning::' + language + ': no text for ' + missing.join(', ') + '; English stays.'); }
  return result;
}

// The English table of the HTML: the inside of every element with data-t, the alt of every data-t-alt and the title.
// A language page carries it as data, so the page can switch to English in place.
function readEnglish(html) {
  const table = { 'page.title': (html.match(/<title>([^<]*)<\/title>/) || [])[1] };
  const pattern = /<([a-zA-Z][a-zA-Z0-9]*)\b[^>]*\sdata-t="([^"]+)"[^>]*>/g;
  let match;
  while ((match = pattern.exec(html)) !== null) {
    const element = findElement(html, match.index, match[1]);
    if (!Object.prototype.hasOwnProperty.call(table, match[2])) { table[match[2]] = html.slice(element.openEnd, element.closeStart); }
  }
  for (const tag of html.matchAll(/<[^>]*\sdata-t-alt="([^"]+)"[^>]*>/g)) {
    table[tag[1]] = (tag[0].match(/\salt="([^"]*)"/) || [])[1] || '';
  }
  return table;
}

// The English table as a data block: not a script that runs, so the security policy of the page lets it be; "<" is
// written as \u003c so no text in it can end the block.
function englishBlock(table, eol) {
  return '  <script type="application/json" id="page-english">' + JSON.stringify(table).replace(/</g, '\\u003c') + '</script>' + eol;
}

// The questions and answers of the page (faq.<n>.q and faq.<n>.a) as a FAQPage for search engines and assistants, in
// the language of the page; none on the page, no block.
function faqBlock(table, language, eol) {
  const items = [];
  for (let n = 1; table['faq.' + n + '.q'] !== undefined; n++) {
    items.push({
      '@type': 'Question',
      name: plain(table['faq.' + n + '.q']),
      acceptedAnswer: { '@type': 'Answer', text: plain(table['faq.' + n + '.a'] || '') }
    });
  }
  if (!items.length) { return ''; }
  const data = { '@context': 'https://schema.org', '@type': 'FAQPage', inLanguage: language, mainEntity: items };
  const body = JSON.stringify(data, null, 2).replace(/</g, '\\u003c').split('\n').map((line) => '  ' + line).join(eol);
  return '  <script type="application/ld+json">' + eol + body + eol + '  </script>' + eol;
}

// A text of a table without its markup, for the description of the page to machines.
function plain(html) {
  return String(html).replace(/<[^>]*>/g, '').replace(/&nbsp;/g, ' ').replace(/&amp;/g, '&').trim();
}

// A text in an attribute: the tables hold HTML, so only the quote and the angle brackets need care.
function escapeAttribute(text) {
  return String(text).replace(/<[^>]*>/g, '').replace(/&(?![a-zA-Z#0-9]+;)/g, '&amp;').replace(/"/g, '&quot;');
}

// A language page lies one folder deeper: every address of the site's own files (not https:, mailto:, # or /) gets
// "../" in front, and the language picker learns where the root is.
function moveDown(html) {
  return html
    .replace(/(\s(?:href|src)=")(?!https?:|mailto:|#|\/|data:)(\.\/)?([^"]*)"/g, (all, start, dot, rest) => start + '../' + rest + '"')
    .replace(/data-root=""/g, 'data-root="../"');
}

// The head of a page: its language, title, description, canonical address, the other languages, the description for
// machines in its language and the version of the latest release.
function writeHead(html, page, pages, site, table, version) {
  const description = table['page.description'];
  let head = html.replace(/<html lang="[^"]*"/, '<html lang="' + page.language + '"');
  // The English head is written by hand and stays as it is; the other languages get their title and description.
  if (page.language !== 'en' && table['page.title']) {
    head = head.replace(/<title>[^<]*<\/title>/, '<title>' + table['page.title'] + '</title>');
    head = head.replace(/(<meta property="og:title" content=")[^"]*"/, '$1' + escapeAttribute(table['page.title']) + '"');
  }
  if (page.language !== 'en' && description) {
    head = head.replace(/(<meta name="description" content=")[^"]*"/, '$1' + escapeAttribute(description) + '"');
    head = head.replace(/(<meta property="og:description" content=")[^"]*"/, '$1' + escapeAttribute(description) + '"');
  }

  head = head.replace(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/, (all, json) => {
    const data = JSON.parse(json);
    data.url = page.url;
    data.inLanguage = page.language;
    if (description) { data.description = description.replace(/<[^>]*>/g, ''); }
    if (version) { data.softwareVersion = version; }
    const eolJson = json.includes('\r\n') ? '\r\n' : '\n';
    const body = JSON.stringify(data, null, 2).split('\n').map((line) => '  ' + line).join(eolJson);
    return '<script type="application/ld+json">' + eolJson + body + eolJson + '  </script>';
  });

  const eol = html.includes('\r\n') ? '\r\n' : '\n';
  const links = ['  <link rel="canonical" href="' + page.url + '">', '  <meta property="og:url" content="' + page.url + '">'];
  pages.forEach((other) => links.push('  <link rel="alternate" hreflang="' + other.language + '" href="' + other.url + '">'));
  links.push('  <link rel="alternate" hreflang="x-default" href="' + site + '">');
  return head.replace(/\r?\n<\/head>/, eol + links.join(eol) + eol + '</head>');
}

// The latest version the page offers, from updates.json, if there is one.
function readVersion(folder) {
  const file = join(folder, 'updates.json');
  if (!existsSync(file)) { return null; }
  try {
    const release = JSON.parse(readFileSync(file, 'utf8'));
    const versions = Object.values(release).map((entry) => entry && entry.version).filter((v) => typeof v === 'string');
    return versions.length ? versions[0] : null;
  } catch (e) {
    return null;
  }
}

// sitemap.xml: every language page with the addresses of all the others.
function writeSitemap(pages) {
  const alternates = pages.map((p) => '    <xhtml:link rel="alternate" hreflang="' + p.language + '" href="' + p.url + '"/>').join('\n');
  const urls = pages.map((p) => '  <url>\n    <loc>' + p.url + '</loc>\n' + alternates + '\n  </url>').join('\n');
  return '<?xml version="1.0" encoding="UTF-8"?>\n'
    + '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">\n'
    + urls + '\n</urlset>\n';
}

const options = parseArguments(process.argv.slice(2));
const source = readFileSync(join(options.source, 'index.html'), 'utf8');
const texts = readTexts(readFileSync(join(options.source, 'assets', 'site.js'), 'utf8'));
const version = readVersion(options.source);

// English is what the HTML says; its description is the one of the meta tag.
const english = {
  'page.title': (source.match(/<title>([^<]*)<\/title>/) || [])[1],
  'page.description': (source.match(/<meta name="description" content="([^"]*)"/) || [])[1]
};
const englishTable = readEnglish(source);
const languages = ['en'].concat(Object.keys(texts));
const pages = languages.map((language) => ({
  language,
  url: options.site + (language === 'en' ? '' : language + '/')
}));

pages.forEach((page) => {
  let html;
  if (page.language === 'en') {
    html = writeHead(source, page, pages, options.site, english, version);
    html = html.replace(/<\/head>/, faqBlock(englishTable, 'en', html.includes('\r\n') ? '\r\n' : '\n') + '</head>');
    writeFileSync(join(options.target, 'index.html'), html);
  } else {
    const table = texts[page.language];
    const folder = page.language.charAt(0).toUpperCase() + page.language.slice(1);
    html = translate(source, table, page.language);
    html = html.replace(/\/blob\/main\/Docs\/En\//g, '/blob/main/Docs/' + folder + '/');
    html = writeHead(moveDown(html), page, pages, options.site, table, version);
    const eol = html.includes('\r\n') ? '\r\n' : '\n';
    html = html.replace(/<\/head>/, faqBlock(table, page.language, eol) + englishBlock(englishTable, eol) + '</head>');
    mkdirSync(join(options.target, page.language), { recursive: true });
    writeFileSync(join(options.target, page.language, 'index.html'), html);
  }
  console.log(page.url);
});

writeFileSync(join(options.target, 'sitemap.xml'), writeSitemap(pages));
const robots = ['User-agent: *'].concat(options.disallow.map((path) => 'Disallow: ' + path));
if (!options.disallow.length) { robots.push('Allow: /'); }
robots.push('', 'Sitemap: ' + options.site + 'sitemap.xml', '');
writeFileSync(join(options.target, 'robots.txt'), robots.join('\n'));
