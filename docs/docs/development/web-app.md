---
title: Web app
---

# Web app

The web app is in `web/`. It is built with Vite and React in strict TypeScript, with plain CSS modules and no component library.

## What exists

- The app shell: the navigation rail, the top bar and the routes.
- The Devices table.
- The camera adoption dialog.
- Placeholders for the other areas: Live, Timeline, Search, Rules, Settings and Logs.

No server exists behind it yet. In development and in the browser-test build, the API is answered in memory by a mock inside the app, with simulated cameras. The production build contains neither the mock nor the component gallery, and so has nothing to talk to yet.

The app makes no network request outside its own origin. The font and the icons are bundled.

## Commands

Node 24. All commands run in `web/`.

| Command | What it does |
| --- | --- |
| `npm ci` | Install the pinned dependencies |
| `npm run dev` | Dev server with the mocked API and the component gallery |
| `npm run lint` | ESLint, then the Prettier check. `npm run format` fixes formatting. |
| `npm test` | Unit and component tests |
| `npm run build` | Type-check and build the production bundle into `dist/` |
| `npm run build:check` | Fail if `dist/` contains the mock or the gallery |
| `npm run e2e:build` | Build the bundle with the mocked API and the gallery |
| `npm run e2e` | Browser tests with Playwright against that build |

The browser tests drive the Chrome installed on the machine. Set `PW_BUNDLED_BROWSER=1` to use Playwright's own Chromium instead, after installing it with `npx playwright install chromium`.

## Design tokens

The colours, sizes and spacing come from one file, `design-system/tokens.css`, at the top level of the repository.

1. `design-system/tokens.css` is the source.
2. `npm run tokens:sync` copies it to `web/src/styles/tokens.css`. That copy is never edited by hand.
3. A unit test fails when the two files differ. `npm run tokens:check` runs only that test.

So a change to the tokens is made in `design-system/`, followed by `npm run tokens:sync`, and both files go into the same commit.

`web/README.md` in the repository has more detail: the layout of the source, the API client and the build flags.
