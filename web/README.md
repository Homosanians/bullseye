# Bullseye web UI

The first slice of the web UI: the app shell, the Devices table and the camera adoption modal. Vite, React and strict TypeScript; plain CSS modules on the design tokens; no component library and no CSS framework.

No control plane exists yet. In development and in the e2e build the API is answered in memory by `src/api/mock.ts`; the app makes no network request outside its own origin, and the font is bundled, so it renders the same on a box without internet access.

## Run, test, build

Node 24. All commands run in `web/`.

| Command             | What it does                                                              |
| ------------------- | ------------------------------------------------------------------------- |
| `npm ci`            | Install the pinned dependencies                                           |
| `npm run dev`       | Dev server with the mocked API                                            |
| `npm run lint`      | ESLint, then the Prettier check (`npm run format` fixes formatting)       |
| `npm test`          | Unit and component tests (Vitest, Testing Library)                        |
| `npm run build`     | Type-check and build the production bundle into `dist/`, without the mock |
| `npm run e2e:build` | Type-check and build the bundle with the mocked API                       |
| `npm run e2e`       | Playwright against that build, served by `vite preview` on port 4173      |

Playwright drives the Chrome installed on the machine. Set `PW_BUNDLED_BROWSER=1` to use Playwright's own Chromium instead (CI does; install it with `npx playwright install chromium`). After a failure the report is in `playwright-report/`.

The simulated cameras accept one ONVIF login, `MOCK_ONVIF_USERNAME` and `MOCK_ONVIF_PASSWORD` in `src/api/mock.ts`. Any other login gets the wrong-password answer.

## Layout

| Path               | Content                                                                                                                             |
| ------------------ | ----------------------------------------------------------------------------------------------------------------------------------- |
| `src/styles/`      | `tokens.css` (copied, see below) and `base.css`                                                                                     |
| `src/components/`  | The base components, each with its CSS module and tests                                                                             |
| `src/api/`         | `types.ts`: the API shapes, a proposal for the control plane's OpenAPI; `client.ts`: the typed client; `mock.ts`: the in-memory API |
| `src/screens/`     | Devices, the adoption modal, the placeholder areas, and the component gallery                                                       |
| `e2e/`             | Playwright tests, including the dimension check against the tokens                                                                  |
| `public/licenses/` | The licenses of the bundled font (Lato, SIL OFL 1.1) and icons (Lucide, ISC); they ship in `dist/licenses/`                         |

Routes are hash routes (`#/devices`), and asset and API paths are relative, so the build works under any base path. `#/gallery` shows every base component on one page; it has no rail entry.

## How the tokens flow

1. `docs/design-system/tokens.css` is the source. It holds the measured design values; the reasoning is in `docs/design-system/README.md`.
2. `npm run tokens:sync` copies it to `src/styles/tokens.css`. That copy is never edited by hand, and Prettier skips it.
3. `src/styles/tokens.test.ts` fails when the two files differ, so a change to either one alone does not pass `npm test`.
4. Components use only the tokens. A length written as a literal is a layout width of one reference view, or a measured value that has no token (the toast's 360, 40 and 44 px, the top bar's 159 px site cell); each has a comment saying so.
5. `e2e/dimensions.spec.ts` measures the built app in the browser (rail, top bar, table rows, controls, card and modal) and compares it with the token values.

States the design system could only estimate (hover, pressed, focus, error, shadows) keep its estimates and are marked "Estimate" in the CSS.
