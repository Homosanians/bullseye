# Bullseye web UI

The first slices of the web UI: the app shell, the live grid, the Devices table and the camera adoption modal. Vite, React and strict TypeScript; plain CSS modules on the design tokens; no component library and no CSS framework.

The app asks who is signed in before it shows anything: a new box gets the first-run screen that makes the admin account with the one-time setup code the box prints to its log, a box with an account gets the sign-in screen, and a lost session (any 401 `session-required`) returns to it, keeping the address. The top bar holds the health indicator (a quiet dot, amber with the reason when something needs attention, details on a click) and the account menu with Sign out. A production build talks to the control plane on its own origin with a session cookie that the page never reads. In development and in the e2e build the API is answered in memory by `src/api/mock.ts` so the app can be worked on without a box; the app makes no network request outside its own origin, and the font is bundled, so it renders the same on a box without internet access.

## Run, test, build

Node 24. All commands run in `web/`.

| Command               | What it does                                                                                       |
| --------------------- | -------------------------------------------------------------------------------------------------- |
| `npm ci`              | Install the pinned dependencies (CI adds `--ignore-scripts`; nothing here needs an install script) |
| `npm run dev`         | Dev server with the mocked API and the component gallery (see "Against a running box")             |
| `npm run lint`        | ESLint, then the Prettier check (`npm run format` fixes formatting)                                |
| `npm test`            | Unit and component tests (Vitest, Testing Library)                                                 |
| `npm run build`       | Type-check and build the production bundle into `dist/`, without the mock and the gallery          |
| `npm run build:check` | Fail if `dist/` contains the mock or the gallery                                                   |
| `npm run build:size`  | Fail if the first load or any later chunk of `dist/` is over its gzip budget                       |
| `npm run e2e:build`   | Type-check and build the bundle with the mocked API and the gallery                                |
| `npm run e2e`         | Playwright against that build, served by `vite preview` on port 4173                               |
| `npm run e2e:full`    | Playwright against a running box with CameraSim (`e2e-full/`); start it with `deploy/e2e.sh`       |

Playwright drives the Chrome installed on the machine. Set `PW_BUNDLED_BROWSER=1` to use Playwright's own Chromium instead (CI does for `npm run e2e`; install it with `npx playwright install chromium`). After a failure the report is in `playwright-report/`. `vite preview` uses port 4173 and Playwright reuses a server already there outside CI; when another one may be running, give yours its own port with `PW_PORT`, which always starts a fresh server and fails if the port is taken.

There are two end-to-end tests of the whole product, both started from the repository's root with the image to test, and both bringing their own CameraSim and box up and down again:

- `bash deploy/e2e.sh <image>` tests through the public API (`tests/Bullseye.Tests.E2E`), then checks the sign-in throttle and a clean stop of the box while a camera records.
- `bash deploy/e2e.sh <image> --browser` drives the web app in the installed Chrome instead (`npm run e2e:full`, after `npm ci --ignore-scripts` here): it adds a camera in the wizard, checks that its tile shows moving live video, plays the recording from a click on the timeline (and the main stream with High quality), and saves a setting. The browser trusts the box's own certificate by its public key's hash and no other. It prints three `MEASURED` times: the first live frame after the grid opens, the recording on the timeline after the camera was added, and playback after the click. CameraSim's `cam1` is H.264, which the installed Chrome decodes on every system; H.265 needs a Chrome with hardware decoding. Its report is in `playwright-report-full/`.

The simulated cameras accept one ONVIF login, `MOCK_ONVIF_USERNAME` and `MOCK_ONVIF_PASSWORD` in `src/api/mock.ts`. Any other login gets the refused-login answer. The mock starts signed in; the only account is `MOCK_ADMIN_USERNAME` and `MOCK_ADMIN_PASSWORD`. One simulated camera is on another subnet: discovery does not list it, "Add by address" finds it.

Two build flags, set in `.env.development` and `.env.e2e` and absent from a production build:

| Flag              | Effect                                                                                     |
| ----------------- | ------------------------------------------------------------------------------------------ |
| `VITE_API_MOCK=1` | The API is answered by `src/api/mock.ts`                                                   |
| `VITE_GALLERY=1`  | `#/gallery` shows every base component on one page; the e2e dimension check measures there |

## Layout

| Path               | Content                                                                                                                                                                                                                                                                                                   |
| ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `src/styles/`      | `tokens.css` (copied, see below) and `base.css`                                                                                                                                                                                                                                                           |
| `src/components/`  | The base components, each with its CSS module and tests                                                                                                                                                                                                                                                   |
| `src/api/`         | `types.ts`: the API shapes and the route map, the contract the control plane implements; `client.ts`: the typed client; `shapes.ts`: the runtime checks of what the server sends; `mock.ts`: the in-memory API                                                                                            |
| `src/screens/`     | `areas.ts`: the list of areas with their screens; Devices, the adoption modal, the placeholder, the component gallery                                                                                                                                                                                     |
| `src/video/`       | Live video without React: `liveStream.ts` (the socket and when to connect again), `mse.ts` (the media source player), `livePlayer.ts` (the two together), `handOver.ts` (one picture taking over from another), `liveGrid.ts` (the limit and the on-screen rule), `mockLive.ts` (the mocked box's socket) |
| `e2e/`             | Playwright tests, including the dimension check against the tokens                                                                                                                                                                                                                                        |
| `e2e-full/`        | The Playwright test against a running box (`npm run e2e:full`, see above)                                                                                                                                                                                                                                 |
| `public/licenses/` | The licenses of the bundled font (Lato, SIL OFL 1.1) and icons (Lucide, ISC); they ship in `dist/licenses/`                                                                                                                                                                                               |

Routes are hash routes, and asset and API paths are relative, so the build works under any base path. The first segment picks the area and the rest goes to the area's screen as `path` (`#/devices/gate` gives Devices the path `gate`). Adding a screen is one line in `src/screens/areas.ts`.

## The API client

- `ApiRoutes` in `types.ts` is the one list of JSON endpoints; `ROUTES` is the same list as a value. The client and the mock are both typed by it, so a mock answer that diverges from the types, or a route without a handler, does not compile. The three video endpoints are in `MEDIA_ROUTES`. The server's OpenAPI document is to be checked in as `src/api/openapi.json`, and `contract.test.ts` then fails when the two disagree.
- A 401 means the session ended: the client calls `onSessionLost` and the call still fails with its `ApiError`. A wrong password for this site is a 422 with `urn:bullseye:problem:sign-in-refused`. Every route but `GET session`, `POST session` and `POST setup` answers 401 `session-required` without a session, `DELETE session` included; the mock does the same after `signOut()`. A 429 keeps its `Retry-After` seconds on `ApiError.retryAfterSeconds`.
- A call fails in one of three ways: `ApiError` (the server answered with an error, with its problem details), `NetworkError` (no answer arrived) or `MalformedResponseError` (a 2xx that is not the promised shape). The screens word each differently.
- The UI branches on a problem's `type` URI, never on the status. A camera that refuses its login is a 422 with `urn:bullseye:problem:camera-login-refused`; 401 is left for the user's own session.
- Leaving the adoption modal after the login (Cancel, Escape, the backdrop, or the screen going away) sends `DELETE adoptions/{id}`. A closed tab sends nothing, so the server must also expire abandoned adoptions.

## Live view

The landing area is a grid with a tile per camera. A tile plays the sub stream, or the main stream when its switch says so, over a WebSocket of fragmented MP4 into Media Source Extensions. The socket is on the page's own origin and is authenticated by the session cookie.

- **What plays.** Only tiles on screen in a visible tab: a tile connects after 250 ms on screen and lets go 2 s after it left. At most 36 streams play at once on a page; the tiles beyond that are the last ones of the grid, say so, and start when a place comes free. The list of cameras is read again every 30 s and when the tab is shown again; tiles whose camera did not change play on.
- **The first picture is live.** The box starts every connection with the camera's last keyframe and what came after it, which can be a whole group of pictures (seconds) old. The description says how far that burst reaches (`backlogMs`), and the player moves the playhead to 0.5 s before its end before any frame is in: the browser decodes from the keyframe up to there without showing it, and the first picture is the live moment, never the old keyframe followed by a jump. If decoding that far left it behind, it catches up by playing a little faster. A camera opened on main shows its sub stream first (small, so decoded at once) and main takes over by the hand-over below.
- **The live edge.** A tile plays 0.5 s behind the newest frame. With more than 1 s buffered ahead it jumps to that point; after a stall it holds the picture until 0.5 s are buffered again. A camera whose frames are 0.4 s or longer (2 frames a second and slower) is not played but stepped: the video is paused and moved to the middle of each new frame, so every frame shows, one frame late, without a stall. It plays again when its frames are shorter than 0.3 s. It keeps 10 s behind the playhead and removes older video, only up to a keyframe.
- **Reconnecting.** Close code 4001 (the stream restarted) connects again at once and keeps the last picture until the next one is decoded; for 3 s after it "no stream yet" is expected, shows nothing and is asked again every 250 ms. 4002 (too slow) and a broken connection wait 0.5 s, doubling to 5 s. 4004 (no stream yet) waits 1 s, then 2 s each time, and says "Waiting for camera"; a camera the box has as offline is asked every 30 s. The waits start over after 5 s of playback. A playing stream without a frame for 3 s (or three of its frame intervals, if longer) says "No signal" and keeps its socket. A connection that delivers nothing for 35 s is made again (the server lets a stream be silent for up to 30 s).
- **What a tile says.** Its state is text beside the camera's name: Connecting…, Live, No signal, Reconnecting…, Waiting for camera, Offline (a camera the box has as offline; the tile still asks for its stream), Cannot play (with the codec, when this device cannot decode it; then no socket is opened and no place is taken), Signed out, Paused, Not playing.
- **The mock has no picture.** `src/video/mockLive.ts` speaks the socket's control flow only: one camera's stream is described and stays silent, the others answer "no stream yet". Playing real video is tested against the running stack.
- **One camera, large.** A click or Enter on a tile's picture opens `#/live/<camera id>`: the same tile over the grid, on the main stream, with the camera's name as a heading and "Back to all cameras". Escape, that button and the browser's Back return to the grid, with its scroll position and the focus on the tile. The address can be linked to and reloaded. The tiles under it let their streams go after 2 s.
- **Changing streams without a blank.** A tile's own sub/main switch and the one-camera view hand the picture over from one stream to the other (`src/video/handOver.ts`): the stream on screen plays on while the other one is decoded out of sight in the second video element, lined up by the server-clock time each connection's description gives (`startMs`), and the two change places when the one on screen reaches the decoded frame: no blank frame, no step back in time. A press, the focus or a resting pointer on a tile starts opening its main stream before the view is asked for. If the other stream cannot be had (a codec this device cannot play, no such stream, not there within 3 s), the picture stays where it was and a line beside the name says why.

The rules and their numbers are constants at the top of `src/video/mse.ts`, `liveStream.ts`, `liveGrid.ts`, `handOver.ts` and `livePlayer.ts`, each with its reason.

## One camera view: live and playback

`#/live/<camera id>` is the one screen for a camera, live and recorded (the old Recordings page is gone; `#/timeline[/<camera id>[?at=<ms>]]` redirects here, and the Recordings item of the rail opens the camera last watched, or the first, an hour ago, or at its newest recording if nothing was recorded in that hour). The address carries the mode: `#/live/<id>` is live and `#/live/<id>?at=<UTC ms>` is Playback from that moment. A reload restores the mode, and the browser's Back from a Playback entered in the view returns to live.

- **Picking a past time** (a click, a drag released, the arrow keys, a day from the calendar button) plays the recording from there with the same `RecordedPlayer` as ever (`src/video/recordedPlayer.ts`, driven by `src/screens/playback.ts`). The live stream is let go and its place with it; "Back to live" starts it again through the tile's own start ("Catching up…"), with the last recorded frame held until the live picture is there.
- **The marker follows the picture.** In Playback the scroller's marker and the time capsule show the picture's own time (the player reports it four times a second); while a pointer drags, the marker follows the pointer and the picture seeks on release. The tile says "Live" or "Playback · 12:42:16 PM", never both.
- **The track** (`src/screens/scrollerTrack.ts`) is one line 6 px wide: solid where both qualities are recorded, at 35 % where only low quality is, empty where nothing is. Lost footage is a short red tick with its reason in the hover tooltip, which also says the time and what exists there. A lane beside the track is kept for events (Phase 2).
- **The control bar in Playback:** play/pause, 10 s back and forward, the speed (1×, 2×, 4×; the player sets it again for every new source), the time, LQ/HQ for the recorded stream (a quality that does not exist at the playhead is disabled, with a tooltip) and full screen. A place is left for "Download a clip".
- **Keyboard:** the scroller is a slider (arrows step, Page Up and Page Down ten steps, Home or End live, + and − zoom); every button of the bar is in the Tab order.
- **The mock has no files.** The mocked box lists coverage and segments; fetching a file says "The demo has no recordings to play." Playing real recordings is tested against the running stack (`e2e-full`).

## How the tokens flow

1. `design-system/tokens.css`, at the top level of the repository, is the source. It holds the measured design values; the reasoning is in `design-system/README.md`.
2. `npm run tokens:sync` copies it to `src/styles/tokens.css`. That copy is never edited by hand, and Prettier skips it.
3. `src/styles/tokens.test.ts` fails when the two files differ, so a change to either one alone does not pass `npm test`. `npm run tokens:check` runs only that test. The pull-request workflow does not skip changes under `design-system/`, so its `npm test` step catches a change to either file.
4. Components use only the tokens. A length written as a literal is a layout width of one reference view, or a measured value that has no token (the toast's 360, 40 and 44 px, the top bar's 159 px site cell); each has a comment saying so.
5. `e2e/dimensions.spec.ts` measures the built app in the browser (rail, top bar, table rows, controls, card and modal) and compares it with the token values.

States the design system could only estimate (hover, pressed, focus, error, shadows) keep its estimates and are marked "Estimate" in the CSS.

## Against a running box

The dev server can pass `/api` (and its WebSockets) to a control plane on this machine: set `BULLSEYE_API_PROXY` to its address, for example `BULLSEYE_API_PROXY=http://127.0.0.1:8080`, and turn the mock off by running Vite with `VITE_API_MOCK=` empty in a `.env.development.local`. Only a local address is accepted. The proxy is a dev-server setting: it is off by default, is not part of `npm run build`, and the browser still talks to the dev server's own origin only.
