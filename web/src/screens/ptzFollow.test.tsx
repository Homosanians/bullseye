import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { PERMISSIONS, type AutotrackChange, type Me, type PtzFollowMessage } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, type FakeSocket } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live, liveHref } from './Live';
import { forgetFollowWords } from './ptz/followWords';
import { FOLLOW_END_MS } from './ptz/useFollow';

/*
 * Follow on Live (1k Task 10, D12): the Follow toggle beside Click to move, a click that starts a follow, the bracket on the
 * target from the follow socket, Stop busy on its button, the Following badge from the events socket for every viewer, and
 * the end said once. The mocked box follows its person standing in the middle of Yard's picture (MOCK_FOLLOW_TARGET).
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  vi.stubGlobal('requestAnimationFrame', (run: FrameRequestCallback) => {
    run(0);
    return 0;
  });
  window.localStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
  forgetFollowWords();
});

vi.setConfig({ testTimeout: 15_000 });
const LATE = { timeout: 5000 };

/** A user who is no admin, holding `permissions`. */
function userWith(permissions: Me['permissions']): Me {
  return { ...ADMIN_ME, isAdmin: false, level: 'custom', permissions };
}

/** Yard shown large, autotrack and detection on, its offer with click to move; the sockets are the test's. */
async function renderYard(
  me: Me = ADMIN_ME,
  shape?: (client: ApiClient) => void,
  autotrack = true,
) {
  window.location.hash = liveHref('yard');
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: twoCameras(box.fetch) });
  await client.updateSettings({
    values: { 'autotrack.enabled': autotrack, 'detection.enabled': true },
  });
  const real = await client.getPtzCapabilities('yard');
  vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue({
    ...real,
    offer: { ...real.offer, move: true, center: true },
  });
  shape?.(client);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const sockets = fakeSockets();
  render(
    <AsAdmin me={me}>
      <ApiContext value={client}>
        <LiveSocketContext value={sockets.create}>
          <FetchBytesContext
            value={() => Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))}
          >
            <LiveRoute />
          </FetchBytesContext>
        </LiveSocketContext>
      </ApiContext>
    </AsAdmin>,
  );
  await screen.findByRole('heading', { level: 2 }, LATE);
  return { client, sockets };
}

/** Shows the PTZ controls (the bar's PTZ button) and waits for Follow. */
async function showPtz() {
  const button = await screen.findByRole('button', { name: 'PTZ', hidden: true }, LATE);
  if (button.closest('[data-tray][hidden]') !== null) {
    fireEvent.click(screen.getByRole('button', { name: 'More controls' }));
  }
  if (button.getAttribute('aria-pressed') !== 'true') fireEvent.click(button);
  return screen.findByRole('button', { name: 'Follow' }, LATE);
}

/** The picture, laid out 800 by 450 so a click has a point of it. */
function picture() {
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  return region;
}

async function socketOf(sockets: ReturnType<typeof fakeSockets>, ending: string) {
  let found: FakeSocket | undefined;
  await waitFor(() => {
    found = sockets.opened.filter((socket) => socket.url.endsWith(ending)).at(-1);
    expect(found).toBeDefined();
  }, LATE);
  const socket = found as FakeSocket;
  act(() => {
    socket.open();
  });
  return socket;
}

const say = (
  socket: FakeSocket,
  message: PtzFollowMessage | { type: 'autotrack'; autotrack: AutotrackChange },
) => {
  act(() => {
    socket.text(message);
  });
};

const boxMessage = (matched = true): PtzFollowMessage => ({
  type: 'box',
  trackId: 'track-1',
  label: 'person',
  box: { x: 0.42, y: 0.3, width: 0.16, height: 0.6 },
  matched,
  at: new Date().toISOString(),
});

/** Starts a follow of the person in the middle of the picture, and has the socket say its box. */
async function startFollow(sockets: ReturnType<typeof fakeSockets>, client: ApiClient) {
  const follow = vi.spyOn(client, 'followPtz');
  fireEvent.click(await showPtz());
  fireEvent.click(picture(), { clientX: 400, clientY: 225 });
  await waitFor(() => {
    expect(follow).toHaveBeenCalledWith('yard', 0.5, 0.5);
  });
  const socket = await socketOf(sockets, '/devices/yard/ptz/follow/stream');
  say(socket, boxMessage());
  return socket;
}

test('turning Follow on turns Click to move off, and Click to move turns Follow off', async () => {
  await renderYard();
  const follow = await showPtz();
  const move = screen.getByRole('button', { name: 'Click to move' });

  fireEvent.click(move);
  expect(move).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(follow);
  expect(follow).toHaveAttribute('aria-pressed', 'true');
  expect(move).toHaveAttribute('aria-pressed', 'false');

  fireEvent.click(move);
  expect(move).toHaveAttribute('aria-pressed', 'true');
  expect(follow).toHaveAttribute('aria-pressed', 'false');
});

test('Follow is not offered on a camera with autotrack off', async () => {
  await renderYard(ADMIN_ME, undefined, false);
  const ptz = await screen.findByRole('button', { name: 'PTZ', hidden: true }, LATE);
  fireEvent.click(ptz);
  await screen.findByRole('button', { name: 'Click to move' }, LATE);
  expect(screen.queryByRole('button', { name: 'Follow' })).toBeNull();
});

test('a click with Follow on starts a follow and shows the bracket on the target', async () => {
  const { client, sockets } = await renderYard();
  const center = vi.spyOn(client, 'centerPtz');
  await startFollow(sockets, client);

  expect(await screen.findByRole('img', { name: 'The person followed' })).toBeInTheDocument();
  expect(screen.getByTestId('follow-bracket')).toHaveAttribute('data-matched');
  // The click was the follow's: the camera was not centred on it, and the ring shows where it was.
  expect(center).not.toHaveBeenCalled();
  expect(screen.getByTestId('ptz-target')).toBeInTheDocument();
  expect(
    screen.getByRole('img', { name: 'This camera is following a person' }),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Stop' })).toBeInTheDocument();
});

test('a target not seen for a moment keeps its bracket, dashed', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  say(socket, boxMessage(false));
  expect(
    await screen.findByRole('img', { name: 'The person followed, not seen for a moment' }),
  ).toBeInTheDocument();
  expect(screen.getByTestId('follow-bracket')).not.toHaveAttribute('data-matched');
});

test('nothing there shows the plain reason and keeps Follow on', async () => {
  const { client } = await renderYard();
  const follow = await showPtz();
  fireEvent.click(follow);
  const start = vi.spyOn(client, 'followPtz');
  fireEvent.click(picture(), { clientX: 40, clientY: 40 });

  expect(await screen.findByText('Nothing to follow there')).toBeInTheDocument();
  expect(start).toHaveBeenCalledTimes(1);
  expect(follow).toHaveAttribute('aria-pressed', 'true');
  expect(screen.queryByTestId('follow-bracket')).toBeNull();
});

test('Stop shows busy on the button and ends the follow, with no line after it', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  let finish: () => void = () => undefined;
  const real = client.stopPtzFollow.bind(client);
  const stopSpy = vi.spyOn(client, 'stopPtzFollow').mockImplementation(
    (id) =>
      new Promise<void>((resolve) => {
        finish = () => {
          void real(id).then(resolve);
        };
      }),
  );

  const stop = screen.getByRole('button', { name: 'Stop' });
  fireEvent.click(stop);
  expect(stop).toHaveAttribute('aria-busy', 'true');
  // A second press while it is on its way sends nothing more.
  fireEvent.click(stop);
  expect(stopSpy).toHaveBeenCalledTimes(1);

  say(socket, { type: 'end', reason: 'stopped' });
  await act(async () => {
    finish();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Stop' })).toBeNull();
  });
  expect(screen.queryByTestId('follow-bracket')).toBeNull();
  expect(screen.queryByTestId('follow-badge')).toBeNull();
  // This person's own Stop is no news: no line says it.
  expect(screen.queryByText(/stopped following|was stopped/)).toBeNull();
});

test('another viewer sees the Following badge on the tile, and no Stop without the Ptz permission', async () => {
  const viewer = userWith(PERMISSIONS.filter((permission) => permission !== 'ptz'));
  const { sockets } = await renderYard(viewer);
  const events = await socketOf(sockets, '/events/stream');
  const change: AutotrackChange = {
    cameraId: 'yard',
    state: 'started',
    trackId: 'track-7',
    label: 'person',
    startedBy: 'filter',
    at: new Date().toISOString(),
  };

  say(events, { type: 'autotrack', autotrack: change });

  const badge = await screen.findByTestId('follow-badge');
  expect(within(badge).getByText('Following')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Stop' })).toBeNull();
  // The follow socket needs Ptz: it is not opened for this viewer.
  expect(sockets.opened.some((socket) => socket.url.includes('/ptz/follow/stream'))).toBe(false);

  say(events, {
    type: 'autotrack',
    autotrack: {
      ...change,
      state: 'ended',
      reason: 'lost',
      at: new Date(Date.now() + 1000).toISOString(),
    },
  });
  await waitFor(() => {
    expect(screen.queryByTestId('follow-badge')).toBeNull();
  });
});

test('a take-over shows who took control, once', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  const events = await socketOf(sockets, '/events/stream');
  vi.useFakeTimers({ shouldAdvanceTime: true });

  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'ended',
      trackId: 'track-1',
      label: 'person',
      startedBy: 'person',
      reason: 'taken_over',
      by: 'Anna',
      at: new Date().toISOString(),
    },
  });
  say(socket, { type: 'end', reason: 'taken_over' });

  expect(await screen.findByTestId('follow-end')).toHaveTextContent('Anna took control');
  // Read out once by the polite region, as well as shown.
  expect(
    screen.getAllByRole('status').some((region) => region.textContent === 'Anna took control'),
  ).toBe(true);
  expect(screen.queryByRole('button', { name: 'Stop' })).toBeNull();
  expect(screen.queryByTestId('follow-bracket')).toBeNull();

  act(() => {
    vi.advanceTimersByTime(FOLLOW_END_MS + 100);
  });
  expect(screen.queryByTestId('follow-end')).toBeNull();
});

test('a lost end says the camera is going back', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);

  say(socket, { type: 'end', reason: 'lost' });

  expect(await screen.findByTestId('follow-end')).toHaveTextContent('Lost the person; going back');
  expect(screen.queryByTestId('follow-badge')).toBeNull();
});

test('a follow already under way when the view opens shows at once', async () => {
  let read: unknown = null;
  await renderYard(ADMIN_ME, (c) => {
    read = vi.spyOn(c, 'getPtzFollow').mockResolvedValue({
      state: 'following',
      trackId: 'track-3',
      label: 'vehicle',
      startedBy: 'filter',
      userName: null,
      startedAt: new Date().toISOString(),
      box: { x: 0.1, y: 0.1, width: 0.2, height: 0.2 },
    });
  });
  expect(
    await screen.findByRole('img', { name: 'The vehicle followed' }, LATE),
  ).toBeInTheDocument();
  expect(read).toHaveBeenCalledWith('yard');
  expect(screen.getByRole('button', { name: 'Stop' })).toBeInTheDocument();
});

test('a rule taking the camera says so in plain words', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  const events = await socketOf(sockets, '/events/stream');

  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'ended',
      trackId: 'track-1',
      label: 'person',
      startedBy: 'person',
      reason: 'taken_over',
      by: 'a rule',
      at: new Date().toISOString(),
    },
  });
  say(socket, { type: 'end', reason: 'taken_over' });

  expect(await screen.findByTestId('follow-end')).toHaveTextContent('A rule took control');
});

test('this person taking the camera from their own follow says nothing more', async () => {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  const events = await socketOf(sockets, '/events/stream');

  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'ended',
      trackId: 'track-1',
      label: 'person',
      startedBy: 'person',
      reason: 'taken_over',
      by: ADMIN_ME.name,
      at: new Date().toISOString(),
    },
  });
  say(socket, { type: 'end', reason: 'taken_over' });

  await waitFor(() => {
    expect(screen.queryByTestId('follow-badge')).toBeNull();
  });
  expect(screen.queryByTestId('follow-end')).toBeNull();
});
