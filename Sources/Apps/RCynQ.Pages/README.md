# RCynQ.Pages

The project page: <https://rcynq.github.io/>. Plain static files with no build step: `.github/workflows/pages.yml`
copies this folder to `RCynQ/rcynq.github.io` on every change in the `main` branch, and GitHub Pages of that
repository publishes it. The name is told as **R**emote **C**ode s**YN**chronization, **Q**uick, and the page is built
around the main idea of RCynQ: code reaches a remote machine without a commit, directly or through Relays.

| File | What for |
|---|---|
| `index.html`, `assets/site.css`, `assets/site.js` | The page: what RCynQ is, how the chain Workstation → Relay → Origin works, why Relays, what it is good at, the first steps and the downloads. |
| `assets/languages.js`, `assets/flags/*.svg` | The languages of the page (English, German, Spanish, French, Portuguese, Russian), the language picker with flags and the links to the documentation in the chosen language. |
| `assets/rcynq.svg` | The logo, the same as `Sources/Apps/RCynQ.UI/Assets/rcynq.svg`. |
| `assets/og.png` | The picture of a shared link (Open Graph, 1200×630): drawn, with no screenshot or person in it. |
| `updates.json` | The latest release. The "Download" buttons read it; without it they lead to the releases page. |

## First publication

1. The public repository `RCynQ/rcynq.github.io`, created with **Add a README file** ticked, so that it has a `main`
   branch. In its **Settings → Pages** keep **Deploy from a branch**, `main`, `/ (root)`.
2. Make a key pair for it: `ssh-keygen -t ed25519 -C "rcynq pages" -f site-deploy-key`, and press Enter twice at the
   passphrase prompts (the workflow cannot type one).
3. In `RCynQ/rcynq.github.io`: **Settings → Deploy keys → Add deploy key**, the content of `site-deploy-key.pub`,
   **Allow write access** ticked. The key writes to this one repository only.
4. In `RCynQ/RCynQ`: **Settings → Secrets and variables → Actions → New repository secret** named `SITE_DEPLOY_KEY`,
   the content of `site-deploy-key`. Delete both key files afterwards; a new pair replaces a lost one.
5. In `RCynQ/RCynQ`: **Settings → Pages** stays unpublished: the page lives in `RCynQ/rcynq.github.io`.
6. Run the **Pages** workflow by hand on the **Actions** tab (later every change of this folder in `main` runs it).
7. A couple of minutes later the page opens at <https://rcynq.github.io/>.

## A new release

1. Run `Scripts/build-release.ps1`, create the GitHub release `X.Y.Z` with its packages and publish it.
2. Fill in `updates.json` (without it the buttons lead to the releases page):

   ```json
   {
     "windows": { "version": "X.Y.Z", "url": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-setup.exe",
                  "zip": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-win-x64.zip" },
     "linux":   { "version": "X.Y.Z", "url": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-linux-x64.tar.gz",
                  "deb": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-linux-x64.deb" },
     "macos":   { "version": "X.Y.Z", "url": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-osx-arm64.tar.gz",
                  "intel": "https://github.com/RCynQ/RCynQ/releases/download/X.Y.Z/RCynQ-X.Y.Z-osx-x64.tar.gz" }
   }
   ```
3. Commit. Only after the release is published: an early `updates.json` sends every visitor to a 404.

## Rules of the page

- Nothing is loaded from other servers but one thing: the page counts visits with Umami Cloud (no cookies), its
  script from `cloud.umami.is` and its reports to `gateway.umami.is`. Besides visits it counts the `download` event of
  the download links (`data-umami-event-package`: `windows`, `windows-zip`, `linux-deb`, `linux-archive`, `macos`,
  `macos-intel`; `data-umami-event-place`: `card` or `hero`, the button at the top, which `site.js` marks for the
  system of the visitor) and the `video` event of the "Video guides" links, which lead to the YouTube channel
  <https://www.youtube.com/@RCynQ> (`data-umami-event-place`: `header`, hidden on a phone, or `footer`). It counts
  only on `rcynq.github.io`, keeps the part of the address after `#` and `?` out of its reports and skips browsers
  that ask not to be tracked. The page pins what it may load with a `Content-Security-Policy`; there are no inline
  scripts or styles either.
- The English text is written right in the HTML (the page reads fine without scripts); the other languages (Deutsch,
  Español, Français, Português, Русский) are tables in `assets/site.js`. A table must have every `data-t` key the
  English page has. Without scripts the language picker is hidden.
- English is the main language of the site: the root page is English, and the language of every page is the one
  of its address (`/de/`, `/ru/`, …), whatever the browser says, as search engines expect. The picker changes the
  language in place: the texts change and the address quietly becomes the one of the language page
  (`history.replaceState`), so a copied link opens in the same language. The choice is kept in `localStorage`. A
  language page carries the English texts as data (`#page-english`) for switching back to English.
- Each language has a page of its own for search engines: `Scripts/Pages/build-pages.mjs` makes `<code>/index.html`
  from the tables when the page is published (the English page stays at the root), with the links between the
  languages (`hreflang`), the canonical address, `sitemap.xml` and `robots.txt`. The title and the description of a
  language page are its `page.title` and `page.description`; the English ones are the `<title>` and the description
  meta tag of the HTML.
- The description of the application for search engines and assistants is the JSON-LD block in the head
  (`SoftwareApplication`); the published pages get its description in their language, their address and the version
  of `updates.json`. It changes with what the application is: platforms, license, links.
- The questions and answers (`faq.<n>.q`, `faq.<n>.a`) and the comparison with the alternatives (`cmp.*`) are
  tables like the rest of the page. The published pages also carry the questions as a `FAQPage` for search
  engines and assistants, in the language of the page. A new question is one more `faq.<n>` pair in the HTML and in
  every table, numbered on from the last.
- The documentation links in the footer lead to the documents in the language of the page by the `docs` table of
  `assets/languages.js`.
- The "Benefits of RCynQ" section stays three cards by three: a new feature takes the place of a card or joins one, and carries
  the "New!" mark (`<span class="new" data-t="why.new">`) until the next features replace it.
- A new language: one more entry in `list` of `assets/languages.js`, its flag in `assets/flags/<code>.svg` (3:2), one
  more table in `assets/site.js`.

## Look at it locally

The language pages exist only once they are made, so build the site the way the workflow does and serve that:

```powershell
Remove-Item -Recurse -Force artifacts/pages -ErrorAction Ignore
Copy-Item -Recurse Sources/Apps/RCynQ.Pages artifacts/pages
node Scripts/Pages/build-pages.mjs Sources/Apps/RCynQ.Pages artifacts/pages https://rcynq.github.io/
npx http-server artifacts/pages -p 8765
```

then <http://127.0.0.1:8765/>. Serving this folder itself shows the English page, and a browser in another language
is sent to a page that is not there. Opening `index.html` as a file does not work: the security policy of the page
allows only its own site.
