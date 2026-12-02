# Bullseye documentation site

The public documentation, built with [Starlight](https://starlight.astro.build/) on [Astro](https://astro.build/). The pages are the Markdown files in `src/content/docs/`; `astro.config.mjs` holds the site settings and the sidebar, which puts the pages in order.

The site loads nothing from another origin: no analytics, no external fonts or scripts, no hosted search. Search is Pagefind, whose index the build writes into the site.

## Run and build

Node 24. All commands run in `docs/`.

| Command           | What it does                                                                     |
| ----------------- | -------------------------------------------------------------------------------- |
| `npm ci`          | Install the pinned dependencies (CI adds `--ignore-scripts`)                      |
| `npm start`       | Dev server on port 4321; it reloads a page when its file changes. No search here  |
| `npm run build`   | Build the static site into `dist/`, with the search index. A broken link or anchor fails it |
| `npm run preview` | Serve `dist/` locally, to look at what the build made, search included            |

The `docs.yml` workflow runs `npm ci --ignore-scripts` and `npm run build` for every pull request that touches `docs/`. `docs-deploy.yml` publishes it on a push to main that touches `docs/`, or by hand, and is skipped while the repository is private. Its address is GitHub Pages under the repository, https://homosanians.github.io/bullseye/ (`site` and `base` in `astro.config.mjs`).

## Writing pages

- Every statement about behaviour comes from the code or from the product specification. Where something is planned and not built, the page says "planned".
- Working notes are never copied here as they stand: product facts only.
- Cameras are named by vendor and model class. Never an address, a user name, a password or a serial number.
- A page's address is its path under `src/content/docs/` without the extension: `recording/gapcheck.md` is `/bullseye/recording/gapcheck/`, and `recording/index.md` is `/bullseye/recording/`. Renaming a file changes its address, so add a redirect (`redirects` in `astro.config.mjs`) when you do.
- Link to another page by its file, as `[Models](./models.md#the-face-models)`. `src/plugins/remark-md-links.mjs` turns that into the page's address; a link to a missing file or heading fails the build.
- `.md` files are plain Markdown. Use `.mdx` only for a page that needs a component.
- A note is `:::note[Title]` ... `:::`; the other kinds are `tip`, `caution` and `danger`.
- A new page is added to the sidebar in `astro.config.mjs` by its path, without the extension (`configuration` for `configuration/index.md`).
- Dependencies are pinned to exact versions (`.npmrc` sets `save-exact`), and `package-lock.json` is committed.

## Translations

English is the root locale: its pages are at the top of `src/content/docs/` and their addresses have no language prefix. Every other language is a folder named by its code, configured under `locales` in `astro.config.mjs`. Russian (`ru`) is configured and has no pages yet, so `/bullseye/ru/...` shows each English page with a notice that it is not translated.

To translate a page, copy it to the same path under the language folder, `src/content/docs/ru/faces.md` for `faces.md`, and translate the title and the text. Keep the file name and the headings' meaning: the address comes from the file name, and links point at headings. Links to other pages stay as file links (`./models.md`); they go to the page in the reader's language, translated or not. A sidebar group's label is translated with `translations: { ru: '...' }` beside its `label`. When the English page changes, its translation is out of date until someone updates it.

Translating through Weblate, for the app's own text (see `locales/` and the Web app page) and for the documentation, is planned; nothing is set up yet. Until then, a translation comes as a pull request.
