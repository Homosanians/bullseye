# Bullseye web UI

The first slice of the web UI: the app shell, the Devices table and the camera adoption modal. Vite, React and strict TypeScript; plain CSS modules on the design tokens; no component library and no CSS framework.

The app asks who is signed in before it shows anything: a new box gets the first-run screen that makes the admin account, a box with an account gets the sign-in screen, and a lost session (any 401 `session-required`) returns to it, keeping the address. The top bar holds the health indicator (a quiet dot, amber with the reason when something needs attention, details on a click) and the account menu with Sign out. A production build talks to the control plane on its own origin with a session cookie that the page never reads. In development and in the e2e build the API is answered in memory by `src/api/mock.ts` so the app can be worked on without a box; the app makes no network request outside its own origin, and the font is bundled, so it renders the same on a box without internet access.

## Run, test, build

Node 24. All commands run in `web/`.

| Command               | What it does                                                                                                                                                   |
| --------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `npm ci`              | Install the pinned dependencies (CI adds `--ignore-scripts`; nothing here needs an install script)                                                             |
| `npm run dev`         | Dev server with the mocked API and the component gallery (to use a running box, remove `VITE_API_MOCK` and add a Vite proxy for `/api`; neither is set up yet) |
| `npm run lint`        | ESLint, then the Prettier check (`npm run format` fixes formatting)                                                                                            |
| `npm test`            | Unit and component tests (Vitest, Testing Library)                                                                                                             |
| `npm run build`       | Type-check and build the production bundle into `dist/`, without the mock and the gallery                                                                      |
| `npm run build:check` | Fail if `dist/` contains the mock or the gallery                                                                                                               |
| `npm run e2e:build`   | Type-check and build the bundle with the mocked API and the gallery                                                                                            |
| `npm run e2e`         | Playwright against that build, served by `vite preview` on port 4173                                                                                           |

Playwright drives the Chrome installed on the machine. Set `PW_BUNDLED_BROWSER=1` to use Playwright's own Chromium instead (CI does; install it with `npx playwright install chromium`). After a failure the report is in `playwright-report/`.

The simulated cameras accept one ONVIF login, `MOCK_ONVIF_USERNAME` and `MOCK_ONVIF_PASSWORD` in `src/api/mock.ts`. Any other login gets the refused-login answer. The mock starts signed in; the only account is `MOCK_ADMIN_USERNAME` and `MOCK_ADMIN_PASSWORD`. One simulated camera is on another subnet: discovery does not list it, "Add by address" finds it.

Two build flags, set in `.env.development` and `.env.e2e` and absent from a production build:

| Flag              | Effect                                                                                     |
| ----------------- | ------------------------------------------------------------------------------------------ |
| `VITE_API_MOCK=1` | The API is answered by `src/api/mock.ts`                                                   |
| `VITE_GALLERY=1`  | `#/gallery` shows every base component on one page; the e2e dimension check measures there |

## Layout

| Path               | Content                                                                                                                                                                                                        |
| ------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `src/styles/`      | `tokens.css` (copied, see below) and `base.css`                                                                                                                                                                |
| `src/components/`  | The base components, each with its CSS module and tests                                                                                                                                                        |
| `src/api/`         | `types.ts`: the API shapes and the route map, the contract the control plane implements; `client.ts`: the typed client; `shapes.ts`: the runtime checks of what the server sends; `mock.ts`: the in-memory API |
| `src/screens/`     | `areas.ts`: the list of areas with their screens; Devices, the adoption modal, the placeholder, the component gallery                                                                                          |
| `e2e/`             | Playwright tests, including the dimension check against the tokens                                                                                                                                             |
| `public/licenses/` | The licenses of the bundled font (Lato, SIL OFL 1.1) and icons (Lucide, ISC); they ship in `dist/licenses/`                                                                                                    |

Routes are hash routes, and asset and API paths are relative, so the build works under any base path. The first segment picks the area and the rest goes to the area's screen as `path` (`#/devices/gate` gives Devices the path `gate`). Adding a screen is one line in `src/screens/areas.ts`.

## The API client

- `ApiRoutes` in `types.ts` is the one list of JSON endpoints; `ROUTES` is the same list as a value. The client and the mock are both typed by it, so a mock answer that diverges from the types, or a route without a handler, does not compile. The three video endpoints are in `MEDIA_ROUTES`. The server's OpenAPI document is to be checked in as `src/api/openapi.json`, and `contract.test.ts` then fails when the two disagree.
- A 401 means the session ended: the client calls `onSessionLost` and the call still fails with its `ApiError`. A wrong password for this site is a 422 with `urn:bullseye:problem:sign-in-refused`. Every route but `GET session`, `POST session` and `POST setup` answers 401 `session-required` without a session, `DELETE session` included; the mock does the same after `signOut()`. A 429 keeps its `Retry-After` seconds on `ApiError.retryAfterSeconds`.
- A call fails in one of three ways: `ApiError` (the server answered with an error, with its problem details), `NetworkError` (no answer arrived) or `MalformedResponseError` (a 2xx that is not the promised shape). The screens word each differently.
- The UI branches on a problem's `type` URI, never on the status. A camera that refuses its login is a 422 with `urn:bullseye:problem:camera-login-refused`; 401 is left for the user's own session.
- Leaving the adoption modal after the login (Cancel, Escape, the backdrop, or the screen going away) sends `DELETE adoptions/{id}`. A closed tab sends nothing, so the server must also expire abandoned adoptions.

## How the tokens flow

1. `design-system/tokens.css`, at the top level of the repository, is the source. It holds the measured design values; the reasoning is in `design-system/README.md`.
2. `npm run tokens:sync` copies it to `src/styles/tokens.css`. That copy is never edited by hand, and Prettier skips it.
3. `src/styles/tokens.test.ts` fails when the two files differ, so a change to either one alone does not pass `npm test`. `npm run tokens:check` runs only that test. The pull-request workflow does not skip changes under `design-system/`, so its `npm test` step catches a change to either file.
4. Components use only the tokens. A length written as a literal is a layout width of one reference view, or a measured value that has no token (the toast's 360, 40 and 44 px, the top bar's 159 px site cell); each has a comment saying so.
5. `e2e/dimensions.spec.ts` measures the built app in the browser (rail, top bar, table rows, controls, card and modal) and compares it with the token values.

States the design system could only estimate (hover, pressed, focus, error, shadows) keep its estimates and are marked "Estimate" in the CSS.
