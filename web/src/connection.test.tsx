import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, isUnreachable, type Fetch } from './api/client';
import { ConnectionContext, createConnection, type Connection } from './api/connection';
import { ApiContext } from './api/context';
import { createMockControlPlane } from './api/mock';
import { App } from './App';
import { SessionGate } from './screens/SessionGate';
import { stubViewportWidth } from './test/viewport';

/*
 * While the box restarts (a deploy, an update), the app says so once, calmly, and tries again on
 * its own: a bar at the top, the data a screen holds kept, a centred state where it holds none,
 * and no red text. A real error (a 4xx, a refused action) is shown as before.
 */

let connection: Connection | null = null;

beforeEach(() => {
  window.location.hash = '#/devices';
});

afterEach(() => {
  connection?.dispose();
  connection = null;
  vi.unstubAllGlobals();
});

/** The app over the mock, where `down` makes every request fail as a box that is not there does. */
function renderApp(options: {
  down: () => boolean;
  reply?: (path: string) => Response | undefined;
  version?: string;
  readVersion?: () => Promise<string | null>;
  reload?: () => void;
}) {
  const box = createMockControlPlane();
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    const path = input.replace(/^api\/v1\//, '');
    calls.push(`${init?.method ?? 'GET'} ${path}`);
    if (options.down()) return Promise.reject(new TypeError('Failed to fetch'));
    const answer = options.reply?.(path);
    return answer === undefined ? box.fetch(input, init) : Promise.resolve(answer);
  };
  const made = createConnection({
    probe: () =>
      api.getReady().then(
        () => true,
        (error: unknown) => !isUnreachable(error),
      ),
    ...(options.version === undefined ? {} : { version: options.version }),
    ...(options.readVersion === undefined ? {} : { readVersion: options.readVersion }),
    ...(options.reload === undefined ? {} : { reload: options.reload }),
  });
  connection = made;
  const api = createApiClient({ fetch, onReachability: made.report });
  render(
    <ConnectionContext value={made}>
      <ApiContext value={api}>
        <App />
      </ApiContext>
    </ConnectionContext>,
  );
  return { connection: made, calls };
}

test('going offline shows the calm bar and a centred state, with no red text', async () => {
  renderApp({ down: () => true });

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(
    screen.getByText('Bullseye is starting or the network is down. Trying again on its own.'),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Try now' })).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(document.body).not.toHaveTextContent('could not be reached');
  // The top bar's health says what is going on, not "unknown".
  expect(await screen.findByRole('button', { name: 'System health: Reconnecting' })).toBeVisible();
});

/** The live regions whose words say the connection is being sought again. */
const reconnectingSaid = () =>
  [...document.querySelectorAll('[role="status"], [aria-live]')].filter((region) =>
    region.textContent.includes('Reconnecting to Bullseye'),
  );

test('on a desktop the top bar says it alone: its health reads Reconnecting and there is no pill', async () => {
  stubViewportWidth(1440);
  renderApp({ down: () => true });

  const health = await screen.findByRole('button', { name: 'System health: Reconnecting' });
  expect(health).toHaveTextContent('Reconnecting');
  expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
});

test('on a phone, where the top bar has only its icon, the pill says it', async () => {
  stubViewportWidth(390);
  renderApp({ down: () => true });

  expect(await screen.findByRole('button', { name: 'System health: Reconnecting' })).toBeVisible();
  expect(screen.getByTestId('connection-bar')).toHaveTextContent('Reconnecting to Bullseye…');
});

test('at the phone breakpoint one of the two shows: the pill at 599 px, the top bar from 600 px', async () => {
  stubViewportWidth(599);
  renderApp({ down: () => true });
  expect(await screen.findByTestId('connection-bar')).toBeInTheDocument();
  cleanup();
  connection?.dispose();

  stubViewportWidth(600);
  renderApp({ down: () => true });
  expect(await screen.findByRole('button', { name: 'System health: Reconnecting' })).toBeVisible();
  expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
});

test.each([1440, 390])(
  'at %i px losing Bullseye is said once and getting it back is said',
  async (width) => {
    stubViewportWidth(width);
    let down = false;
    const { connection: made } = renderApp({ down: () => down });
    // The health has been read (the Devices list is a table on a desktop, rows on a phone).
    expect(
      await screen.findByRole('button', { name: /^System health: (?!unknown)/ }),
    ).toBeInTheDocument();
    const announcer = screen.getByTestId('connection-announcer');
    // Nothing is said while all is well.
    expect(announcer.textContent).toBe('');

    down = true;
    act(() => {
      made.report('unreachable');
    });
    expect(announcer).toHaveTextContent('Reconnecting to Bullseye…');
    expect(reconnectingSaid()).toEqual([announcer]);

    down = false;
    await act(async () => {
      made.retryNow();
      await Promise.resolve();
    });
    await waitFor(() => {
      expect(announcer).toHaveTextContent('Connected to Bullseye again.');
    });
    expect(reconnectingSaid()).toEqual([]);
  },
);

test('when the box answers again, the screen reads its data again by itself', async () => {
  let down = true;
  const { connection: made } = renderApp({ down: () => down });
  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();

  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });

  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
  await waitFor(() => {
    expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
  });
});

test('a screen that holds data keeps it while the box is away, and reads it again after', async () => {
  let down = false;
  const { connection: made, calls } = renderApp({ down: () => down });
  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();

  down = true;
  act(() => {
    made.report('unreachable');
  });
  expect(screen.getByRole('button', { name: 'System health: Reconnecting' })).toBeVisible();
  expect(screen.getByRole('table', { name: 'Devices' })).toBeInTheDocument();
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();

  const before = calls.filter((call) => call === 'GET devices').length;
  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(calls.filter((call) => call === 'GET devices').length).toBeGreaterThan(before);
  });
  expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
});

test('Try now asks the box at once', async () => {
  const user = userEvent.setup();
  let down = true;
  renderApp({ down: () => down });
  const button = await screen.findByRole('button', { name: 'Try now' });

  down = false;
  await user.click(button);
  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();
});

test('a box that comes back updated offers a reload, and does not reload by itself', async () => {
  const user = userEvent.setup();
  const reload = vi.fn();
  let down = false;
  const { connection: made } = renderApp({
    down: () => down,
    version: './assets/index-old.js',
    readVersion: () => Promise.resolve('./assets/index-new.js'),
    reload,
  });
  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();

  down = true;
  act(() => {
    made.report('unreachable');
  });
  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });

  await waitFor(() => {
    expect(screen.getByTestId('connection-bar')).toHaveTextContent(
      'Bullseye was updated. Reload to get the new version.',
    );
  });
  const bar = screen.getByTestId('connection-bar');
  expect(reload).not.toHaveBeenCalled();
  await user.click(within(bar).getByRole('button', { name: 'Reload' }));
  expect(reload).toHaveBeenCalledTimes(1);
});

test('at 1440 px a single camera starts under the update strip: --shell-top counts the strip while it shows', async () => {
  window.location.hash = '#/live/gate';
  stubViewportWidth(1440);
  let down = false;
  const { connection: made } = renderApp({
    down: () => down,
    version: './assets/index-old.js',
    readVersion: () => Promise.resolve('./assets/index-new.js'),
  });
  await screen.findByRole('button', { name: /^System health/ });
  expect(document.querySelector('[data-shell-notice]')).toBeNull();

  down = true;
  act(() => {
    made.report('unreachable');
  });
  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.getByTestId('connection-bar')).toHaveTextContent('Bullseye was updated.');
  });
  // The shell's strip marks itself, and that mark moves --shell-top down by the strip's height,
  // the offset every fixed layer under the top bar (the staged picture, its list, a side panel)
  // starts from. jsdom has no layout, so the chain is read from the style sheets.
  const bar = screen.getByTestId('connection-bar');
  expect(bar).toHaveAttribute('data-shell-notice');
  const css = (path: string) => readFileSync(join(import.meta.dirname, path), 'utf8');
  expect(css('styles/tokens.css')).toMatch(
    /--shell-top: calc\([^;]*var\(--size-topbar\) \+ var\(--shell-notice\)\);/,
  );
  expect(css('components/ConnectionBar.module.css')).toMatch(
    /:root:has\(\[data-shell-notice\]\) \{\s*--shell-notice: var\(--size-control\);/,
  );
  expect(css('components/ConnectionBar.module.css')).toMatch(
    /\.bar \{[^}]*height: var\(--size-control\);/,
  );
  expect(css('screens/screens.module.css')).toMatch(/\.tileStaged \{[^}]*top: var\(--shell-top\);/);
});

test('on a phone the update is one short line in a row of its own above the screen, said once in full', async () => {
  stubViewportWidth(390);
  const reload = vi.fn();
  let down = false;
  const { connection: made } = renderApp({
    down: () => down,
    version: './assets/index-old.js',
    readVersion: () => Promise.resolve('./assets/index-new.js'),
    reload,
  });
  await screen.findByRole('button', { name: /^System health/ });

  down = true;
  act(() => {
    made.report('unreachable');
  });
  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });

  await waitFor(() => {
    expect(screen.getByTestId('connection-bar')).toHaveTextContent(/^Bullseye updatedReload$/);
  });
  const bar = screen.getByTestId('connection-bar');
  // In the shell's flow before the screen, never inside it or over it.
  const main = screen.getByRole('main');
  expect(main.contains(bar)).toBe(false);
  expect(bar.compareDocumentPosition(main) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  // The bar is no live region; the announcer says the whole sentence, once.
  expect(bar.closest('[role="status"]')).toBeNull();
  expect(screen.getByTestId('connection-announcer')).toHaveTextContent(
    'Bullseye was updated. Reload to get the new version.',
  );
  await userEvent.setup().click(within(bar).getByRole('button', { name: 'Reload' }));
  expect(reload).toHaveBeenCalledTimes(1);
});

test('the Events list goes through the same state: centred, no "Search failed" in red', async () => {
  window.location.hash = '#/events';
  let down = true;
  const { connection: made } = renderApp({ down: () => down });

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByText(/Search failed/)).not.toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();

  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
  });
});

test('a reload while the box restarts waits calmly at the sign-in gate, and goes on when it answers', async () => {
  let down = true;
  const box = createMockControlPlane();
  const fetch: Fetch = (input, init) =>
    down ? Promise.reject(new TypeError('Failed to fetch')) : box.fetch(input, init);
  const made = createConnection({
    probe: () =>
      api.getReady().then(
        () => true,
        (error: unknown) => !isUnreachable(error),
      ),
  });
  connection = made;
  const api = createApiClient({ fetch, onReachability: made.report });
  render(
    <ConnectionContext value={made}>
      <ApiContext value={api}>
        <SessionGate>{(session) => <p>Signed in as {session.userName}</p>}</SessionGate>
      </ApiContext>
    </ConnectionContext>,
  );

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();

  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  expect(await screen.findByText(/Signed in as/)).toBeInTheDocument();
});

test('a 4xx is a real error: shown as before, not as the box being away', async () => {
  renderApp({
    down: () => false,
    reply: (path) =>
      path === 'devices'
        ? Response.json({ title: 'Not allowed', status: 403 }, { status: 403 })
        : undefined,
  });

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('The devices could not be loaded');
  expect(alert).toHaveTextContent('Not allowed');
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
  expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
});

test("a 504 on one heavy request, with the light probe answering, stays that request's own error", async () => {
  const { connection: made } = renderApp({
    down: () => false,
    reply: (path) =>
      path === 'devices' ? new Response('Gateway timeout', { status: 504 }) : undefined,
  });

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('The devices could not be loaded');
  await waitFor(() => {
    expect(made.getState().reachable).toBe(true);
  });
  expect(screen.queryByTestId('connection-bar')).not.toBeInTheDocument();
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
});

test('recovery reads a failed screen again once, not in a storm', async () => {
  let down = true;
  const { connection: made, calls } = renderApp({ down: () => down });
  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  const before = calls.filter((call) => call === 'GET devices').length;

  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();
  // Give any second ask the time to go out.
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });
  expect(calls.filter((call) => call === 'GET devices').length - before).toBe(1);
});

/** The sign-in gate alone over `fetch`, with the app's connection. */
function renderGateOnly(fetch: Fetch) {
  const made = createConnection({
    probe: () =>
      api.getReady().then(
        () => true,
        (error: unknown) => !isUnreachable(error),
      ),
  });
  connection = made;
  const api = createApiClient({ fetch, onReachability: made.report });
  render(
    <ConnectionContext value={made}>
      <ApiContext value={api}>
        <SessionGate>{(session) => <p>Signed in as {session.userName}</p>}</SessionGate>
      </ApiContext>
    </ConnectionContext>,
  );
  return made;
}

test('a gateway 502 at startup, with the probe failing too, is the calm state, and the app opens when the box answers', async () => {
  let down = true;
  const box = createMockControlPlane();
  const made = renderGateOnly((input, init) =>
    down ? Promise.resolve(new Response('Bad gateway', { status: 502 })) : box.fetch(input, init),
  );

  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(made.getState().reachable).toBe(false);

  down = false;
  await act(async () => {
    made.retryNow();
    await Promise.resolve();
  });
  expect(await screen.findByText(/Signed in as/)).toBeInTheDocument();
});

test('a real answer at startup is a plain ErrorBlock: a human title, the status muted under it', async () => {
  const box = createMockControlPlane();
  renderGateOnly((input, init) =>
    input.endsWith('/session') || input.endsWith('session')
      ? Promise.resolve(new Response(null, { status: 404 }))
      : box.fetch(input, init),
  );

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('Bullseye could not be opened');
  expect(alert).toHaveTextContent('Bullseye answered 404.');
  expect(alert).not.toHaveTextContent('The server answered 404');
  expect(within(alert).getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  expect(screen.queryByText("Can't reach Bullseye")).not.toBeInTheDocument();
});
