# Bullseye documentation site

The public documentation, built with [Docusaurus](https://docusaurus.io/) 3. The pages are the Markdown files in `docs/docs/`; `sidebars.ts` puts them in order and `docusaurus.config.ts` holds the site settings.

The site is docs-only: the documentation is the site root and there is no blog. It loads nothing from another origin: no analytics, no external fonts or scripts, no hosted search.

## Run and build

Node 24. All commands run in `docs/`.

| Command             | What it does                                                               |
| ------------------- | -------------------------------------------------------------------------- |
| `npm ci`            | Install the pinned dependencies (CI adds `--ignore-scripts`)                |
| `npm start`         | Dev server on port 3000; it reloads a page when its file changes           |
| `npm run build`     | Build the static site into `build/`. A broken link or anchor fails it      |
| `npm run serve`     | Serve `build/` locally, to look at what the build made                     |
| `npm run typecheck` | Type-check `docusaurus.config.ts` and `sidebars.ts`                        |
| `npm run clear`     | Remove the build cache (`.docusaurus/`), when the dev server shows old text |

The `docs.yml` workflow runs `npm ci --ignore-scripts` and `npm run build` for every pull request that touches `docs/`. `docs-deploy.yml` publishes it on a push to main that touches `docs/`, or by hand, and is skipped while the repository is private. Its address is GitHub Pages under the repository, https://homosanians.github.io/bullseye/ (`url` and `baseUrl` in `docusaurus.config.ts`).

## Writing pages

- Every statement about behaviour comes from the code or from the product specification. Where something is planned and not built, the page says "planned".
- Nothing from `internal/` is copied here as it stands: product facts only.
- Cameras are named by vendor and model class. Never an address, a user name, a password or a serial number.
- `.md` files are read as plain Markdown, not MDX, so braces and angle brackets in prose are ordinary text.
- A new page is added to `sidebars.ts` by its path under `docs/docs/`, without the extension.
- Dependencies are pinned to exact versions (`.npmrc` sets `save-exact`), and `package-lock.json` is committed.
