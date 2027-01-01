// The open font is bundled with the app: a box without internet access must render the same.
import '@fontsource/lato/400.css';
import '@fontsource/lato/700.css';
import './styles/tokens.css';
import './styles/base.css';

import { StrictMode, Suspense } from 'react';
import { createRoot } from 'react-dom/client';
import { I18nextProvider } from 'react-i18next';
import { chooseLocale } from './i18n/locale';
import { CATALOG_WAIT_MS, startI18n } from './i18n/startI18n';
import { createApiClient, createShareClient, isUnreachable, type Fetch } from './api/client';
import { ConnectionContext, createConnection, pageVersionIn } from './api/connection';
import { ApiContext, ShareClientContext } from './api/context';
import type { BoxEventModel, ModuleInfo } from './api/types';
import { BoxTimeProvider } from './time/boxTime';
import { browserZone } from './screens/zoneClock';
import { sessionLost } from './api/sessionLost';
import { App } from './App';
import { Root } from './Root';
import { applyThemeChoice, readThemeChoice, watchThemeColor } from './theme';
import { guardPagePinch } from './pinchGuard';
import { listenForNotificationClicks } from './push/pushSetup';
import { SessionGate } from './screens/SessionGate';
import { StillLoader, StillLoaderContext } from './search/stills';
import { KeyframeSourceProvider } from './video/KeyframeSourceProvider';
import { FetchBytesContext, LiveSocketContext } from './video/context';
import type { WebSocketLike } from './video/liveStream';
import { RecordingsUnavailable, type FetchBytes } from './video/recordedPlayer';

// The stored theme applies before the first paint of the app, so a dark choice never flashes light.
applyThemeChoice(readThemeChoice(), false);
watchThemeColor();
// The installed app's frame does not zoom under a pinch (pinchGuard.ts); every page, public ones too.
guardPagePinch();

async function start() {
  // A control plane exists now, and a production build talks to it. Builds made with
  // VITE_API_MOCK=1 (development and e2e) still answer the API in memory, so the app can be
  // worked on without a box; in any other build the mock is not part of the bundle.
  let mockFetch: Fetch | undefined;
  // The same goes for live video: the mocked box has a socket of its own, and no tile opens a real one.
  let mockSocket: ((url: string) => WebSocketLike) | undefined;
  // And for recordings: the mocked box lists segments but has no files to play.
  let mockFetchBytes: FetchBytes | undefined;
  // And for stills: the mocked box draws them in memory, so no request leaves for a box that is not there.
  let stillLoader: StillLoader | null = null;
  if (import.meta.env.VITE_API_MOCK === '1') {
    const { mockStillFetch } = await import('./search/mockStills');
    // ?stillDelay=<ms> makes each still slow, to see the skeletons and which are asked first
    // (`window.__stillLog`, the stills in the order they were asked).
    const stillDelay = Number(new URLSearchParams(window.location.search).get('stillDelay') ?? 0);
    const stillLog: string[] = [];
    (window as unknown as { __stillLog: string[] }).__stillLog = stillLog;
    stillLoader = new StillLoader({
      fetch: async (url, signal) => {
        stillLog.push(url);
        if (stillDelay > 0) await new Promise((resolve) => setTimeout(resolve, stillDelay));
        return mockStillFetch(url, signal);
      },
    });
    // A test of the fixed days starts the demo box on them (?retention=days): the default is the automatic retention.
    const fixedDays = new URLSearchParams(window.location.search).get('retention') === 'days';
    // ?as=live signs the demo box in as a live-only user who sees one camera.
    // Up to 120 cameras: a box of a hundred and more, for the storage page's per-camera list.
    const cameraCount = Math.min(
      120,
      Number(new URLSearchParams(window.location.search).get('cameras') ?? 0) || 0,
    );
    // ?as=view signs it in as a View only user on every camera, who may not move a PTZ camera.
    const asWho = new URLSearchParams(window.location.search).get('as');
    const signedInAs = asWho === 'live' || asWho === 'view' ? asWho : null;
    // ?features=<id>:<level>,… gives the signed-in user those feature levels (?as=view&features=faces:view).
    const features = Object.fromEntries(
      (new URLSearchParams(window.location.search).get('features') ?? '')
        .split(',')
        .map((pair) => pair.split(':'))
        .filter(
          (pair): pair is [string, 'none' | 'view' | 'manage'] =>
            pair.length === 2 &&
            pair[0] !== '' &&
            (pair[1] === 'none' || pair[1] === 'view' || pair[1] === 'manage'),
        ),
    );
    // ?events=<n> fills the demo's 30 days with n events (up to 100 000), to try a busy box.
    const eventCount = Math.min(
      100_000,
      Number(new URLSearchParams(window.location.search).get('events') ?? 0) || 0,
    );
    // ?modules=<id>,<id> starts with those modules on (below); the demo has their models.
    const startOn = (new URLSearchParams(window.location.search).get('modules') ?? '')
      .split(',')
      .filter((id) => id !== '');
    // ?updates=<state> starts Settings › System › Updates and the update notice in that state (mockUpdates.ts).
    const { isUpdatesDemoState } = await import('./api/mockUpdates');
    const updatesState = new URLSearchParams(window.location.search).get('updates');
    const { createMockControlPlane, sampleSettingsOf } = await import('./api/mock');
    const box = createMockControlPlane(Date.now(), {
      ...(startOn.length > 0 ? { modelsFor: startOn } : {}),
      ...(fixedDays ? { retentionStrategy: 'days' as const } : {}),
      ...(signedInAs !== null ? { as: signedInAs } : {}),
      ...(Object.keys(features).length > 0 ? { features } : {}),
      // ?cameras=<n> gives the demo box n cameras: more than its 10 for a grid taller than the
      // screen, fewer for a small grid.
      ...(cameraCount > 0 ? { cameras: cameraCount } : {}),
      ...(eventCount > 0 ? { events: eventCount } : {}),
      // ?reindexRuns=<n> starts with n re-analysis runs (up to 200), to try their Load more.
      ...(Number(new URLSearchParams(window.location.search).get('reindexRuns')) > 0
        ? {
            reindexRuns: Math.min(
              200,
              Number(new URLSearchParams(window.location.search).get('reindexRuns')),
            ),
          }
        : {}),
      // ?growing=1 has the segment being written grow with the clock, as a recording camera's does.
      ...(new URLSearchParams(window.location.search).get('growing') === '1'
        ? { growing: true }
        : {}),
      ...(isUpdatesDemoState(updatesState) ? { updates: updatesState } : {}),
      // ?varied=1 adds three cameras with long names, long models and other resolutions.
      ...(new URLSearchParams(window.location.search).get('varied') === '1'
        ? { varied: true }
        : {}),
      // ?modeFilters=1 starts with filters that check the mode, which Settings › Modes lists.
      ...(new URLSearchParams(window.location.search).get('modeFilters') === '1'
        ? { modeFilters: true }
        : {}),
      // ?samples=1 saves the sample settings of the modules it starts with (their mockSamples.ts).
      ...(new URLSearchParams(window.location.search).get('samples') === '1'
        ? { settings: sampleSettingsOf(startOn) }
        : {}),
      // ?retention=demo: events kept in a share and Gate's regular high quality capped at 12 h.
      ...(new URLSearchParams(window.location.search).get('retention') === 'demo'
        ? { retentionDemo: true }
        : {}),
      // ?justAdded=<camera id>: that camera was added twenty minutes ago, its retention the early estimate.
      ...(new URLSearchParams(window.location.search).get('justAdded')
        ? { justAdded: new URLSearchParams(window.location.search).get('justAdded') ?? '' }
        : {}),
      // ?detection=off starts with detection off on every camera: its screens are not drawn.
      ...(new URLSearchParams(window.location.search).get('detection') === 'off'
        ? { detection: false }
        : {}),
      // ?tokens=demo starts with an access token of each kind; ?tokenUsed=<ms> has a new one used after that long.
      // ?tokens=team adds a second administrator with tokens of their own.
      ...(new URLSearchParams(window.location.search).get('tokens') === 'demo'
        ? { accessTokens: 'demo' as const }
        : {}),
      ...(new URLSearchParams(window.location.search).get('tokens') === 'team'
        ? { accessTokens: 'team' as const }
        : {}),
      ...(new URLSearchParams(window.location.search).has('tokenUsed')
        ? {
            accessTokenUsedAfterMs: Number(
              new URLSearchParams(window.location.search).get('tokenUsed'),
            ),
          }
        : {}),
      // ?tokenRefused=<ms>: its program asks for the mode after that long, which most tokens may not see.
      ...(new URLSearchParams(window.location.search).has('tokenRefused')
        ? {
            accessTokenRefusedAfterMs: Number(
              new URLSearchParams(window.location.search).get('tokenRefused'),
            ),
          }
        : {}),
      // The demo box starts with times the way this browser shows them (its zone, a 12-hour clock,
      // month first); the Time page changes them, and the settings and the drawn times agree.
      timeDefaults: { zone: browserZone(), clockFormat: '12h', dateFormat: 'mdy' },
    });
    // ?mustChange=1 has the signed-in user change their password first, to see that screen.
    if (new URLSearchParams(window.location.search).get('mustChange') === '1') {
      box.requirePasswordChange(
        signedInAs === 'live' ? 'ben' : signedInAs === 'view' ? 'ann' : 'you',
      );
    }
    // The demo box has one camera whose login cannot be opened, as after a key file was replaced,
    // so the Devices screen and the health indicator show that case. ?reconnecting=<camera id>
    // has that camera reconnecting instead, the one problem, to see its name in the top bar
    // (?varied=1&reconnecting=front-garden: a long one).
    const reconnecting = new URLSearchParams(window.location.search).get('reconnecting');
    if (reconnecting) box.raiseCameraAlert(reconnecting, 'camera-reconnecting', 'Reconnecting.');
    else box.raiseCameraAlert('workshop', 'camera-needs-login');
    // ?autotrack=on starts with autotrack on for every camera (and detection), so Live offers Follow on the PTZ cameras.
    if (new URLSearchParams(window.location.search).get('autotrack') === 'on') {
      await box.fetch('api/v1/settings', {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ values: { 'autotrack.enabled': true, 'detection.enabled': true } }),
      });
    }
    // ?modules=<id>,<id> starts with those modules on, each by the switch the box lists for it, so
    // their screens show the demo's data (?modules=plates lists the demo's plate reads). The ids
    // come from the address: core code names no module.
    if (startOn.length > 0) {
      const listed = (await (await box.fetch('api/v1/modules')).json()) as ModuleInfo[];
      const values = Object.fromEntries(
        listed
          .filter((module) => startOn.includes(module.id) && module.switch !== '')
          .map((module) => [module.switch, true]),
      );
      await box.fetch('api/v1/settings', {
        method: 'PATCH',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ values }),
      });
    }
    // ?coverageDelay=<ms> makes the demo box slow to say what is recorded, to see the time
    // scroller's skeleton.
    // ?writeDelay=<ms> makes it slow to answer a change, to see a busy Save (README rule 23).
    // ?footageDelay=<ms> makes it slow to list a recording's footage, to see the player's busy
    // play button over the last frame (README rule 24).
    const query = new URLSearchParams(window.location.search);
    const delay = Number(query.get('coverageDelay') ?? 0);
    const writeDelay = Number(query.get('writeDelay') ?? 0);
    const footageDelay = Number(query.get('footageDelay') ?? 0);
    mockFetch =
      delay > 0 || writeDelay > 0 || footageDelay > 0
        ? async (input, init) => {
            const wait = input.includes('/coverage')
              ? delay
              : input.includes('/segments')
                ? footageDelay
                : (init?.method ?? 'GET') !== 'GET'
                  ? writeDelay
                  : 0;
            if (wait > 0) await new Promise((resolve) => setTimeout(resolve, wait));
            return box.fetch(input, init);
          }
        : box.fetch;
    // The PTZ requests in the order they were sent, for a browser test to read (`window.__ptzLog`): the mocked
    // box answers in memory, so nothing else shows that a move or a Stop was sent.
    const sent: string[] = [];
    (window as unknown as { __ptzLog: string[] }).__ptzLog = sent;
    const answering = mockFetch;
    mockFetch = (input, init) => {
      const at = input.indexOf('/ptz/');
      if (at >= 0) {
        const body = typeof init?.body === 'string' ? ` ${init.body}` : '';
        sent.push(`${init?.method ?? 'GET'} ${input.slice(at + 5)}${body}`);
      }
      return answering(input, init);
    };
    // The segment listings in the order asked, and how many were open at once (`window.__segmentLog`),
    // for a browser test of the scroller's preview seeks. ?segmentDelay=<ms> makes the listings slow.
    const segmentDelay = Number(
      new URLSearchParams(window.location.search).get('segmentDelay') ?? 0,
    );
    const segmentLog = { asked: [] as string[], open: 0, mostOpen: 0 };
    (window as unknown as { __segmentLog: typeof segmentLog }).__segmentLog = segmentLog;
    const listing = mockFetch;
    mockFetch = async (input, init) => {
      if (!input.includes('/segments')) return listing(input, init);
      segmentLog.asked.push(input);
      segmentLog.open += 1;
      segmentLog.mostOpen = Math.max(segmentLog.mostOpen, segmentLog.open);
      try {
        if (segmentDelay > 0) await new Promise((resolve) => setTimeout(resolve, segmentDelay));
        return await listing(input, init);
      } finally {
        segmentLog.open -= 1;
      }
    };
    // ?eventsDelay=<ms> makes the event lists and searches slow, to see their skeletons.
    const eventsDelay = Number(new URLSearchParams(window.location.search).get('eventsDelay') ?? 0);
    // ?eventsLog=1 keeps each such request, how long it took and how many rows came back
    // (`window.__eventsLog`), to tell waiting from drawing on a busy box.
    const eventsLogged = new URLSearchParams(window.location.search).get('eventsLog') === '1';
    const eventsLog: { url: string; ms: number; rows: number }[] = [];
    (window as unknown as { __eventsLog: typeof eventsLog }).__eventsLog = eventsLog;
    const eventsAnswering = mockFetch;
    mockFetch = async (input, init) => {
      if (!/\/(events|search\/events|logs\/audit)(\?|$)/.test(input)) {
        return eventsAnswering(input, init);
      }
      const startMs = performance.now();
      if (eventsDelay > 0) await new Promise((resolve) => setTimeout(resolve, eventsDelay));
      const answer = await eventsAnswering(input, init);
      if (!eventsLogged) return answer;
      const body: unknown = await answer
        .clone()
        .json()
        .catch(() => null);
      const items = (body as { items?: unknown[] } | null)?.items;
      eventsLog.push({
        url: input,
        ms: Math.round(performance.now() - startMs),
        rows: Array.isArray(items) ? items.length : 0,
      });
      return answer;
    };
    // ?coverageFail=<n> makes the first n coverage calls answer 503, for a browser test of the retry.
    let coverageFailures = Number(
      new URLSearchParams(window.location.search).get('coverageFail') ?? 0,
    );
    const covering = mockFetch;
    mockFetch = (input, init) => {
      if (coverageFailures > 0 && input.includes('/coverage')) {
        coverageFailures -= 1;
        return Promise.resolve(
          new Response(JSON.stringify({ type: 'urn:bullseye:problem:media-down', title: 'Down' }), {
            status: 503,
            headers: { 'content-type': 'application/problem+json' },
          }),
        );
      }
      return covering(input, init);
    };
    // The coverage calls in the order asked (`window.__coverageLog`), for a browser test to count
    // how often the time scroller asks while it is scrolled.
    const coverageLog: string[] = [];
    (window as unknown as { __coverageLog: string[] }).__coverageLog = coverageLog;
    const counting = mockFetch;
    mockFetch = (input, init) => {
      if (input.includes('/coverage')) coverageLog.push(input);
      return counting(input, init);
    };
    // A browser test takes the mocked box away and back (`window.__mockDown(true)`, then `false`):
    // every call then fails as one to a box that is not there, to see the connection's states.
    let down = false;
    (window as unknown as { __mockDown: (value: boolean) => void }).__mockDown = (value) => {
      down = value;
    };
    const reaching = mockFetch;
    mockFetch = (input, init) =>
      down ? Promise.reject(new TypeError('Failed to fetch')) : reaching(input, init);
    // A browser test holds the answers to what the page sends (`window.__holdSaves(true)`), and lets them
    // go (`false`), to see a form while it saves.
    let held: (() => void)[] | null = null;
    (window as unknown as { __holdSaves: (hold: boolean) => void }).__holdSaves = (hold) => {
      const waiting = held ?? [];
      held = hold ? waiting : null;
      if (!hold) for (const answer of waiting) answer();
    };
    const sending = mockFetch;
    mockFetch = (input, init) =>
      held === null || (init?.method ?? 'GET') === 'GET'
        ? sending(input, init)
        : new Promise((resolve, reject) => {
            held?.push(() => {
              sending(input, init).then(resolve, reject);
            });
          });
    const mockLive = await import('./video/mockLive');
    mockSocket = mockLive.createMockLiveSocket;
    // A browser test says an event to the open log screen as the server's events socket would (`window.__emitBoxEvent`).
    (window as unknown as { __emitBoxEvent: (event: unknown) => void }).__emitBoxEvent =
      mockLive.emitMockBoxEvent;
    // A browser test ends a camera's follow as the box would for a reason of its own (`window.__mockFollowEnd('yard',
    // 'lost')`, or `'taken_over', 'Usera'`), and says another viewer's follow on the events socket (`window.__emitAutotrack`).
    const mockFollow = await import('./api/mockFollow');
    Object.assign(window, {
      __mockFollowEnd: mockFollow.endMockFollow,
      __emitAutotrack: mockFollow.emitMockAutotrack,
      // A camera a follow left where it was: its filter's rule waits for it to come back (`window.__mockWaitForReturn('yard')`).
      __mockWaitForReturn: mockFollow.mockWaitForReturn,
    });
    // A request of another page, which this one is not told of (`window.__askElsewhere('GET', 'filters')`).
    (
      window as unknown as { __askElsewhere: (...of: [string, string, unknown?]) => unknown }
    ).__askElsewhere = async (method, path, body) =>
      (await box.fetch(`/api/v1/${path}`, { method, body: JSON.stringify(body) })).json();
    // A browser test has a camera say an event as the server's ingest takes it (`window.__cameraSays`): kept and
    // said on the socket, unless its kind is switched off for the camera in the settings.
    (window as unknown as { __cameraSays: (event: BoxEventModel) => boolean }).__cameraSays = (
      event,
    ) => {
      if (!box.cameraSays(event)) return false;
      mockLive.emitMockBoxEvent(event);
      return true;
    };
    // ?recordings=wait keeps every recording on its way (it never answers), to see a player
    // while it waits for its first picture (a hover preview's video over its still).
    const recordingsWait = new URLSearchParams(window.location.search).get('recordings') === 'wait';
    mockFetchBytes = () =>
      recordingsWait
        ? new Promise(() => undefined)
        : Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'));
  }

  // The UI text: the browser's language, or English. ?lang=<tag> picks another in a
  // development or mock build, ?lang=qps-ploc the pseudo-locale. English is bundled, so the app
  // never waits on the catalog: it waits at most CATALOG_WAIT_MS for the language, so a quick
  // answer draws in it at once, and a slow or failed one draws English and switches when it comes.
  const { i18n, switched } = startI18n({
    fetch: mockFetch ?? ((input, init) => fetch(input, init)),
    locale: chooseLocale({
      search: window.location.search,
      languages: navigator.languages,
      allowQuery: import.meta.env.DEV || import.meta.env.VITE_API_MOCK === '1',
    }),
  });
  await Promise.race([switched, new Promise((resolve) => setTimeout(resolve, CATALOG_WAIT_MS))]);

  const root = document.getElementById('root');
  if (!root) throw new Error('index.html has no #root element');
  // The public share page's client: the mocked box answers it too, in a build that has one.
  const shareFetch = mockFetch;
  const shareClientOf = (token: string) => createShareClient(token, { fetch: shareFetch });

  // Whether the box answers (api/connection.ts): every call of the app's client reports to it, and
  // while it does not answer it asks the box again by itself. The version is the module script this
  // page loaded: a box that comes back serving another one was updated.
  const connection = createConnection({
    probe: () =>
      api.getReady().then(
        () => true,
        (error: unknown) => !isUnreachable(error),
      ),
    version: document.querySelector('script[type="module"][src]')?.getAttribute('src') ?? null,
    readVersion: async () => {
      const page = await fetch(window.location.pathname, { cache: 'no-store' });
      return page.ok ? pageVersionIn(await page.text()) : null;
    },
  });
  const api = createApiClient({
    fetch: mockFetch,
    onSessionLost: () => {
      sessionLost.raise();
    },
    onReachability: connection.report,
  });

  createRoot(root).render(
    <StrictMode>
      <I18nextProvider i18n={i18n}>
        {/* A namespace a screen asks for later loads while nothing is drawn in its place. */}
        <Suspense fallback={null}>
          <ConnectionContext value={connection}>
            <ApiContext value={api}>
              <LiveSocketContext value={mockSocket}>
                <FetchBytesContext value={mockFetchBytes}>
                  <StillLoaderContext value={stillLoader}>
                    <ShareClientContext value={shareClientOf}>
                      <Root>
                        <SessionGate>
                          {(session, signOut) => (
                            // Trick play's keyframes are the session's: another user starts anew.
                            // The mocked box has none to decode: its stills stand in.
                            <KeyframeSourceProvider
                              key={session.userName ?? ''}
                              off={stillLoader !== null}
                            >
                              <BoxTimeProvider>
                                <App session={session} onSignOut={signOut} />
                              </BoxTimeProvider>
                            </KeyframeSourceProvider>
                          )}
                        </SessionGate>
                      </Root>
                    </ShareClientContext>
                  </StillLoaderContext>
                </FetchBytesContext>
              </LiveSocketContext>
            </ApiContext>
          </ConnectionContext>
        </Suspense>
      </I18nextProvider>
    </StrictMode>,
  );
}

listenForNotificationClicks();
void start();
