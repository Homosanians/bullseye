---
title: Web app
---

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
| `npm run build:size` | Fail if the first load or any later chunk of `dist/` is over its gzip budget |
| `npm run i18n:sync` | Write the typed English catalogs after a change to `locales/en/` |
| `npm run e2e:build` | Build the bundle with the mocked API and the gallery |
| `npm run e2e` | Browser tests with Playwright against that build |

The browser tests drive the Chrome installed on the machine. Set `PW_BUNDLED_BROWSER=1` to use Playwright's own Chromium instead, after installing it with `npx playwright install chromium`.

## Loading by screen

The first load is the shell, the sign-in and Live. Every other area is a file of its own, loaded the first time it is opened (`web/src/screens/areas.ts`). Live's camera settings panel, its replay panel and smart search's results also load only when they are first opened. While a screen's file is on its way, nothing shows for the first half second, and then skeleton lines appear. When the page is idle, the next places on the phone bar (Events, Recordings, Devices) are fetched in advance. `scripts/check-bundle-size.mjs` holds the gzip budgets that CI checks.

A screen's code can fail to come for two reasons. A tab may have been left open across an update: it still runs the old build, and the server no longer has that build's files. Or Bullseye may be out of reach: restarting during a deploy, or the phone off its Wi-Fi. The screen's error boundary tells them apart (`web/src/staleBuild.ts`):

1. It asks the server for `index.html`. The server sends that page `no-cache`, and the service worker caches nothing, so the answer is always fresh.
2. If the page names another entry script than the one running, a newer build is there, and the page reloads once. The try is remembered for the running build in the tab's session storage, so it never loops.
3. Otherwise the page does not reload by itself: Bullseye is out of reach, or it is the same build. The shell stays, and the screen says it could not be loaded and offers Reload. This also happens if a reload is asked for but does not happen, for example when a leave question is answered Stay.

A part of a screen that loads later (`lazyPart` in `web/src/screens/lazyPart.tsx`, such as the users and the access tokens in Settings) never reloads the page, because what is not saved beside it would be lost. It says in its own place that it could not be loaded and offers Try again. When the server has a newer build, it offers Reload instead.

Live's camera settings and replay panels have boundaries of their own, so a failed panel leaves the one-camera view in place.

## Addresses and the browser's history

The address after `#` is the router. `web/src/navigation.ts` is the one place that changes it: `navigate` takes a step or, with `replace`, puts an address in place of the one shown, and `replaceAddress` writes one without the shell hearing of it. The linter refuses `location.hash =`, `location.replace`, `pushState` and `replaceState` anywhere else.

A screen with unsaved changes registers a guard (`setNavigationGuard`), which is asked before the address changes. A link and `navigate` ask first, so a refusal leaves nothing behind. Back and Forward change the address before anyone can be asked. Each entry of the history therefore carries its place in `history.state`, and a refused Back is taken back by the same number of steps. When the person then discards the changes, the page takes the step that was refused. An entry without a place, such as an address typed by hand, is not counted: a refusal there puts the kept address onto that entry.

## Design tokens

The colours, sizes and spacing come from one file, `design-system/tokens.css`, at the top level of the repository.

1. `design-system/tokens.css` is the source.
2. `npm run tokens:sync` copies it to `web/src/styles/tokens.css`. That copy is never edited by hand.
3. A unit test fails when the two files differ. `npm run tokens:check` runs only that test.

So a change to the tokens is made in `design-system/`, followed by `npm run tokens:sync`, and both files go into the same commit.

## UI text and translations

Every word on screen comes from a catalog: `locales/<lang>/<ns>.json` at the top level of the repository, ICU MessageFormat in nested JSON. English (`locales/en/`) is the source and is written by hand; other languages come from translation. The control plane embeds the catalogs and serves them at `GET /api/v1/i18n/<lang>/<ns>.json` (no sign-in needed, an ETag for caching, English for a language it has no catalog for). The web app bundles English `core`, so it draws even when the catalog route fails; it waits up to a second for `core` in the browser's language, then draws in English and switches when the catalog arrives. Any other namespace loads when a screen first asks for it.

How to add text:

1. Add the message to `locales/en/core.json` (or the screen's or module's namespace) under a key named `<screen>.<thing>`. Write a whole sentence; put values in as ICU arguments and plurals as `{count, plural, one {# camera} other {# cameras}}`.
2. Run `npm run i18n:sync` in `web/`. It writes `web/src/i18n/generated/english.ts`, which types the keys and each message's arguments; a test fails when it is stale.
3. In the component: `const { t } = useTranslation('core');` then `t('screen.thing')`, or `t('screen.thing', { count })`. A key not in English, or a missing or wrongly typed argument, does not compile. Keys are always written out as literals, never built from pieces.
4. To see untranslated text and layouts that break on longer words, open the development build with `?lang=qps-ploc` (before the `#`): every catalog message shows accented, about a third longer and in brackets.

The tests check that every message is valid ICU, every other language matches English's arguments and plural forms, every key in code is in English, and no English key is unused. `web/src/i18n/untranslated-baseline.json` records the English literals screens still draw; the count may only go down. After moving a screen's text, lower it with `I18N_RATCHET_WRITE=1 npx vitest run src/i18n/untranslated.test.ts`.

The rules for writing the text itself are in `design-system/writing.md`.

## The live socket

The live picture is one WebSocket per stream. Binary messages are fragmented MP4: an init segment first, then one fragment per frame. Text messages are JSON objects with a `type`:

| `type` | Fields | Meaning |
| --- | --- | --- |
| `init` | `codec`, `width`, `height`, `startMs`, and optionally the burst and clock fields | The first message. `startMs` is where time zero of the stream's media timeline is on the server's clock, in Unix milliseconds. |
| `clock` | `cameraOffsetMs` | How far the camera's own clock is from the server's, for this connection. Sent when it becomes known or moves. |
| `alive` | none | Sent about once a second while the camera sends no frame, so the browser can tell a quiet camera from a dead connection. |
| `shift` | `startMs` | The camera's timeline was set from the clock again (its timestamps jumped). The server keeps the stream's media time continuous and says where time zero is now: frames after the message are at `startMs` plus their media time, frames before it keep the zero they had. |

A client ignores a text message whose `type` it does not know, and a field it does not know. That is how this socket is versioned: a new message type or field never breaks an older page.

`web/README.md` in the repository has more detail: the layout of the source, the API client and the build flags.
