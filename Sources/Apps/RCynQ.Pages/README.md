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
- The language is chosen like in the application: the one the visitor picked before (kept in `localStorage`),
  otherwise the first language of the browser the page speaks, otherwise English.
- The documentation links in the footer lead to the documents in the chosen language by the `docs` table of
  `assets/languages.js`.
- The "Benefits of RCynQ" section stays three cards by three: a new feature takes the place of a card or joins one, and carries
  the "New!" mark (`<span class="new" data-t="why.new">`) until the next features replace it.
- A new language: one more entry in `list` of `assets/languages.js`, its flag in `assets/flags/<code>.svg` (3:2), one
  more table in `assets/site.js`.

## Look at it locally

Any static server in this folder, for example `npx http-server . -p 8765`, then <http://127.0.0.1:8765/>. Opening
`index.html` as a file does not work: the security policy of the page allows only its own site.
