import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import {
  PERMISSIONS,
  type AutotrackChange,
  type CameraFollowRule,
  type Me,
  type PtzFollowMessage,
  type PtzFollowState,
} from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, type FakeSocket } from '../video/fakes';
import { LivePlayer } from '../video/livePlayer';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live, liveHref } from './Live';
import { forgetFollowRule, forgetFollowRules, noteFollowRule } from './ptz/followRules';
import { forgetFollowWords } from './ptz/followWords';
import { FOLLOW_END_MS, TAKEN_OVER_WAIT_MS } from './ptz/useFollow';

/*
 * Follow on Live: the Follow toggle beside Click to move, a click that starts a follow, the bracket on the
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
  forgetFollowRules();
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
  return screen.findByRole('button', { name: 'Pick a target' }, LATE);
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
  expect(screen.queryByRole('button', { name: 'Pick a target' })).toBeNull();
});

test('Follow is not offered on a camera nothing turns, and Click to move says approximate where the box turns it in short turns', async () => {
  const offered = async (offer: {
    follow: boolean;
    center: boolean;
    centerApproximate: boolean;
  }) => {
    await renderYard(ADMIN_ME, (client) => {
      void client.getPtzCapabilities('yard').then((real) => {
        vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue({
          ...real,
          offer: { ...real.offer, move: true, ...offer },
        });
      });
    });
    const ptz = await screen.findByRole('button', { name: 'PTZ', hidden: true }, LATE);
    fireEvent.click(ptz);
  };

  await offered({ follow: true, center: true, centerApproximate: true });
  const approximate = await screen.findByRole(
    'button',
    { name: 'Click to move, approximate' },
    LATE,
  );
  expect(approximate.getAttribute('title')).toMatch(/approximate/);
  expect(await screen.findByRole('button', { name: 'Pick a target' }, LATE)).toBeTruthy();
  cleanup();

  await offered({ follow: false, center: false, centerApproximate: false });
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: /^Click to move/ })).toBeNull();
  });
  expect(screen.queryByRole('button', { name: 'Pick a target' })).toBeNull();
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

test('a follow moves the camera without low latency: only steering by hand turns it on', async () => {
  const lowLatency = vi.spyOn(LivePlayer.prototype, 'setLowLatency');
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  say(socket, boxMessage());
  await screen.findByRole('img', { name: 'The person followed' });

  // The player was told, and told only the ordinary cushion.
  await waitFor(() => {
    expect(lowLatency).toHaveBeenCalledWith(false);
  }, LATE);
  expect(lowLatency).not.toHaveBeenCalledWith(true);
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

test('a follow a filter started says its rule on the badge: Following (rule: Dune people)', async () => {
  const viewer = userWith(PERMISSIONS.filter((permission) => permission !== 'ptz'));
  const { sockets } = await renderYard(viewer);
  const events = await socketOf(sockets, '/events/stream');

  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'started',
      trackId: 'track-8',
      label: 'person',
      startedBy: 'filter',
      filterId: 'f-drive',
      filterName: 'Dune people',
      at: new Date().toISOString(),
    },
  });

  const badge = await screen.findByTestId('follow-badge');
  expect(within(badge).getByText('Following (rule: Dune people)')).toBeInTheDocument();
  // Its whole name is in the title, for a tile too small to show it all.
  expect(badge).toHaveAttribute(
    'title',
    'This camera is following a person, started by the filter Dune people',
  );
});

test('a follow the camera Everything started says so on the badge: Following everything', async () => {
  const viewer = userWith(PERMISSIONS.filter((permission) => permission !== 'ptz'));
  const { sockets } = await renderYard(viewer);
  const events = await socketOf(sockets, '/events/stream');

  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'started',
      trackId: 'track-9',
      label: 'vehicle',
      startedBy: 'everything',
      at: new Date().toISOString(),
    },
  });

  const badge = await screen.findByTestId('follow-badge');
  expect(within(badge).getByText('Following everything')).toBeInTheDocument();
  expect(badge).toHaveAttribute(
    'title',
    'This camera is following a vehicle, started by Follow automatically: Everything',
  );
});

/** The events socket's word of the follow's end, as the box sends it after the follow socket's end. */
function endedWord(reason: string, by?: string) {
  return {
    type: 'autotrack' as const,
    autotrack: {
      cameraId: 'yard',
      state: 'ended' as const,
      trackId: 'track-1',
      label: 'person',
      startedBy: 'person' as const,
      reason,
      ...(by === undefined ? {} : { by }),
      at: new Date().toISOString(),
    } as AutotrackChange,
  };
}

/** Every text the follow's polite region read out, in order (its empty states left out). */
function announcements(): () => string[] {
  const region = within(screen.getByTestId('follow-badge-group')).getByRole('status', {
    hidden: true,
  });
  const said: string[] = [];
  const observer = new MutationObserver(() => {
    const text = region.textContent;
    if (text !== '' && said.at(-1) !== text) said.push(text);
  });
  observer.observe(region, { childList: true, characterData: true, subtree: true });
  return () => said;
}

/** A follow under way on fake timers, its two sockets open, the follow's region listened to. */
async function followingOnFakeTimers() {
  const { client, sockets } = await renderYard();
  const socket = await startFollow(sockets, client);
  const events = await socketOf(sockets, '/events/stream');
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const said = announcements();
  return { client, sockets, socket, events, said };
}

const flush = async (ms = 0) => {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
};

test('a take-over waits for who took control, then says it once', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  // As the box sends them: the follow socket's end first, the events socket's word with the name after.
  say(socket, { type: 'end', reason: 'taken_over' });
  await flush(200);
  expect(screen.queryByTestId('follow-end')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Stop' })).toBeNull();
  expect(screen.queryByTestId('follow-bracket')).toBeNull();
  say(events, endedWord('taken_over', 'Usera'));
  await flush();

  expect(screen.getByTestId('follow-end')).toHaveTextContent('Usera took control');
  await flush(FOLLOW_END_MS + 100);
  expect(screen.queryByTestId('follow-end')).toBeNull();
  expect(said()).toEqual(['Usera took control']);
});

test('a name that comes in the same moment as the end is not missed', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  // Both sockets speak before the page draws again.
  act(() => {
    socket.text({ type: 'end', reason: 'taken_over' });
    events.text(endedWord('taken_over', 'Usera'));
  });
  await flush(100);

  expect(screen.getByTestId('follow-end')).toHaveTextContent('Usera took control');
  await flush(TAKEN_OVER_WAIT_MS + 100);
  expect(said()).toEqual(['Usera took control']);
});

test('another person’s Stop waits for their name, then says it once', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  say(socket, { type: 'end', reason: 'stopped' });
  await flush(300);
  expect(screen.queryByTestId('follow-end')).toBeNull();
  say(events, endedWord('stopped', 'Usera'));
  await flush();

  expect(screen.getByTestId('follow-end')).toHaveTextContent('Usera stopped following');
  await flush(FOLLOW_END_MS + 100);
  expect(said()).toEqual(['Usera stopped following']);
});

test('this person’s own Stop from another tab says nothing', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  say(socket, { type: 'end', reason: 'stopped' });
  await flush(300);
  say(events, endedWord('stopped', ADMIN_ME.name));
  await flush(FOLLOW_END_MS + 100);

  expect(screen.queryByTestId('follow-end')).toBeNull();
  expect(screen.queryByTestId('follow-badge')).toBeNull();
  expect(said()).toEqual([]);
});

test('this person taking the camera from their own follow says nothing more', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  say(socket, { type: 'end', reason: 'taken_over' });
  await flush(300);
  say(events, endedWord('taken_over', ADMIN_ME.name));
  await flush(FOLLOW_END_MS + 100);

  expect(screen.queryByTestId('follow-end')).toBeNull();
  expect(said()).toEqual([]);
});

test('a rule taking the camera says so in plain words', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  say(socket, { type: 'end', reason: 'taken_over' });
  await flush(300);
  say(events, endedWord('taken_over', 'a rule'));
  await flush();

  expect(screen.getByTestId('follow-end')).toHaveTextContent('A rule took control');
  expect(said()).toEqual(['A rule took control']);
});

test('a take-over whose name never comes is said without one, once, and a late name changes nothing', async () => {
  const { socket, events, said } = await followingOnFakeTimers();

  say(socket, { type: 'end', reason: 'taken_over' });
  await flush(TAKEN_OVER_WAIT_MS + 100);
  expect(screen.getByTestId('follow-end')).toHaveTextContent('Someone else took control');
  say(events, endedWord('taken_over', 'Usera'));
  await flush();

  expect(screen.getByTestId('follow-end')).toHaveTextContent('Someone else took control');
  expect(said()).toEqual(['Someone else took control']);
});

test('a Stop that found the follow over does not hide the end of the next one', async () => {
  const { client, socket, events } = await followingOnFakeTimers();
  // The box answers the Stop, but the follow had already ended: no end of its own comes for it.
  vi.spyOn(client, 'stopPtzFollow').mockResolvedValue(undefined);
  fireEvent.click(screen.getByRole('button', { name: 'Stop' }));
  await flush();

  // A filter starts the next follow; someone else stops it.
  say(socket, boxMessage());
  await flush();
  say(socket, { type: 'end', reason: 'stopped' });
  say(events, endedWord('stopped', 'Usera'));
  await flush();

  expect(screen.getByTestId('follow-end')).toHaveTextContent('Usera stopped following');
});

/** The open-time read held until the test answers it. */
function heldRead(c: ApiClient, held: { answer: (state: PtzFollowState) => void }) {
  vi.spyOn(c, 'getPtzFollow').mockImplementation(
    () =>
      new Promise<PtzFollowState>((resolve) => {
        held.answer = resolve;
      }),
  );
}

test('the follow read as the view opens is dropped when the socket said something since', async () => {
  const held: { answer: (state: PtzFollowState) => void } = { answer: () => undefined };
  const { sockets } = await renderYard(ADMIN_ME, (c) => {
    heldRead(c, held);
  });
  const socket = await socketOf(sockets, '/devices/yard/ptz/follow/stream');
  say(socket, boxMessage());
  expect(await screen.findByTestId('follow-bracket')).toBeInTheDocument();

  // The read was asked before the box: its idle answer is older than the socket's word.
  await act(async () => {
    held.answer({
      state: 'idle',
      trackId: null,
      label: null,
      startedBy: null,
      userName: null,
      startedAt: null,
      box: null,
    });
    await Promise.resolve();
  });
  expect(screen.getByTestId('follow-bracket')).toBeInTheDocument();
});

test('a follow read as the view opens is dropped when the socket said its end since', async () => {
  const held: { answer: (state: PtzFollowState) => void } = { answer: () => undefined };
  const { sockets } = await renderYard(ADMIN_ME, (c) => {
    heldRead(c, held);
  });
  const socket = await socketOf(sockets, '/devices/yard/ptz/follow/stream');
  say(socket, { type: 'end', reason: 'lost' });

  await act(async () => {
    held.answer({
      state: 'following',
      trackId: 'track-3',
      label: 'person',
      startedBy: 'filter',
      userName: null,
      startedAt: new Date().toISOString(),
      box: { x: 0.1, y: 0.1, width: 0.2, height: 0.2 },
    });
    await Promise.resolve();
  });
  expect(screen.queryByTestId('follow-bracket')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Stop' })).toBeNull();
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

/*
 * The pick toggle and the auto-follow status (the word "Follow" read as an autotrack switch that was always off).
 * The toggle is "Pick a target": a mode of a click, off whenever the page opens. The status stands in the badge's place at the
 * top right of the big tile, without opening PTZ: while nothing is followed, what the camera's Follow automatically is set to;
 * while a follow runs, the badge and Stop, and beside them only the target and who started it.
 */

/** The camera's Follow automatically as the box would answer it, for an admin's read. */
function ruleOf(choice: Partial<CameraFollowRule>): CameraFollowRule {
  return {
    filterId: null,
    filterName: null,
    ruleId: null,
    on: false,
    filters: [],
    covers: true,
    waitingForReturn: false,
    everything: false,
    ...choice,
  };
}

async function statusChip() {
  return screen.findByTestId('follow-status', undefined, LATE);
}

test('the pick toggle is "Pick a target", a mode of a click, not an autotrack switch', async () => {
  await renderYard();
  const pick = await showPtz();
  expect(pick).toHaveAttribute('aria-pressed', 'false');
  expect(pick.getAttribute('title')).toMatch(/^Pick a target: /);
  expect(pick.getAttribute('title')).toMatch(/Follow automatically/);
  expect(screen.queryByRole('switch')).toBeNull();
  fireEvent.click(pick);
  expect(pick).toHaveAttribute('aria-pressed', 'true');
});

test('an admin sees the camera Follow automatically without opening PTZ: off, everything, or the filter', async () => {
  const cases: [Partial<CameraFollowRule>, string][] = [
    [{}, 'Auto-follow: off'],
    [{ everything: true }, 'Auto-follow: everything'],
    [
      { filterId: 'f-drive', filterName: 'Dune people', on: true },
      'Auto-follow: Dune people',
    ],
    // A rule switched off, or one whose filter no longer covers the camera, starts nothing: off.
    [{ filterId: 'f-drive', filterName: 'Dune people', on: false }, 'Auto-follow: off'],
    [
      { filterId: 'f-drive', filterName: 'Dune people', on: true, covers: false },
      'Auto-follow: off',
    ],
  ];
  for (const [choice, words] of cases) {
    let read: MockInstance<ApiClient['getCameraFollowRule']> | undefined;
    await renderYard(ADMIN_ME, (client) => {
      read = vi.spyOn(client, 'getCameraFollowRule').mockResolvedValue(ruleOf(choice));
    });
    const chip = await statusChip();
    expect(chip).toHaveTextContent(words);
    // In the badge's place, on its backdrop, with no PTZ control shown.
    expect(within(screen.getByTestId('follow-badge-group')).getByTestId('follow-status')).toBe(
      chip,
    );
    expect(screen.queryByTestId('ptz-overlay')).toBeNull();
    expect(read).toHaveBeenCalledWith('yard');
    expect(read).toHaveBeenCalledTimes(1);
    cleanup();
    forgetFollowRules();
  }
});

test('a user who may not read the rule sees no guessed setting, and nothing is asked for it', async () => {
  const operator = userWith(['ptz', 'live']);
  let read: MockInstance<ApiClient['getCameraFollowRule']> | undefined;
  await renderYard(operator, (client) => {
    read = vi.spyOn(client, 'getCameraFollowRule');
  });
  await showPtz();
  expect(screen.queryByTestId('follow-status')).toBeNull();
  expect(screen.queryByText(/Auto-follow/)).toBeNull();
  expect(read).not.toHaveBeenCalled();
});

test('while a person follow runs: Following and Stop once, beside them only the target and who started it', async () => {
  const { client, sockets } = await renderYard(ADMIN_ME, (c) => {
    vi.spyOn(c, 'getCameraFollowRule').mockResolvedValue(ruleOf({ everything: true }));
  });
  await startFollow(sockets, client);
  const events = await socketOf(sockets, '/events/stream');
  say(events, {
    type: 'autotrack',
    autotrack: {
      cameraId: 'yard',
      state: 'started',
      trackId: 'track-1',
      label: 'person',
      startedBy: 'person',
      by: 'Usera',
      at: new Date().toISOString(),
    },
  });
  await waitFor(() => {
    expect(screen.getByTestId('follow-detail')).toHaveTextContent('Person, started by Usera');
  });
  const group = screen.getByTestId('follow-badge-group');
  expect(within(group).getAllByText(/Following/)).toHaveLength(1);
  expect(screen.getByTestId('follow-detail').textContent).not.toMatch(/Following/);
  // The setting is not said while a follow runs: the badge has the place.
  expect(screen.queryByTestId('follow-status')).toBeNull();
  expect(screen.getAllByRole('button', { name: 'Stop' })).toHaveLength(1);
});

test('an automatic follow names its origin on the badge only; beside it only the target', async () => {
  const { sockets } = await renderYard(ADMIN_ME, (c) => {
    vi.spyOn(c, 'getCameraFollowRule').mockResolvedValue(
      ruleOf({ filterId: 'f-drive', filterName: 'Dune people', on: true }),
    );
  });
  expect(await statusChip()).toHaveTextContent('Auto-follow: Dune people');
  await showPtz();
  const events = await socketOf(sockets, '/events/stream');
  for (const started of [
    { startedBy: 'everything' as const, badge: 'Following everything', origin: /everything/i },
    {
      startedBy: 'filter' as const,
      filterId: 'f-drive',
      filterName: 'Dune people',
      badge: 'Following (rule: Dune people)',
      origin: /Dune people/,
    },
  ]) {
    const { badge, origin, ...word } = started;
    say(events, {
      type: 'autotrack',
      autotrack: {
        cameraId: 'yard',
        state: 'started',
        trackId: `track-${word.startedBy}`,
        label: 'vehicle',
        at: new Date(Date.now() + 1000).toISOString(),
        ...word,
      },
    });
    await waitFor(() => {
      expect(within(screen.getByTestId('follow-badge')).getByText(badge)).toBeInTheDocument();
    });
    const detail = screen.getByTestId('follow-detail');
    expect(detail).toHaveTextContent(/^Vehicle$/);
    expect(detail.textContent).not.toMatch(origin);
  }
});

test('a change saved on the camera Autotrack card, opened beside the picture, shows at once', async () => {
  await renderYard(ADMIN_ME, (c) => {
    vi.spyOn(c, 'getCameraFollowRule').mockResolvedValue(ruleOf({}));
  });
  expect(await statusChip()).toHaveTextContent('Auto-follow: off');
  // The card writes what it saved to the page's store; Live reads nothing again.
  act(() => {
    noteFollowRule('yard', ruleOf({ everything: true }));
  });
  expect(screen.getByTestId('follow-status')).toHaveTextContent('Auto-follow: everything');
});

test('the rule is read again when the tab comes back into view, or when a filter forgot it', async () => {
  let answer = ruleOf({});
  let read: MockInstance<ApiClient['getCameraFollowRule']> | undefined;
  await renderYard(ADMIN_ME, (c) => {
    read = vi.spyOn(c, 'getCameraFollowRule').mockImplementation(() => Promise.resolve(answer));
  });
  expect(await statusChip()).toHaveTextContent('Auto-follow: off');
  expect(read).toHaveBeenCalledTimes(1);

  answer = ruleOf({ everything: true });
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  await waitFor(() => {
    expect(screen.getByTestId('follow-status')).toHaveTextContent('Auto-follow: everything');
  });
  expect(read).toHaveBeenCalledTimes(2);

  answer = ruleOf({ filterId: 'f-drive', filterName: 'Dune people', on: true });
  act(() => {
    forgetFollowRule('yard');
  });
  await waitFor(() => {
    expect(screen.getByTestId('follow-status')).toHaveTextContent('Auto-follow: Dune people');
  });
  expect(read).toHaveBeenCalledTimes(3);
});

/** The zones status of the stage bar, beside the time: never over the picture. */
async function zonesStatus() {
  const status = await screen.findByTestId('ptz-position-unknown', undefined, LATE);
  expect(status.closest('[role="toolbar"]')).toHaveAccessibleName('Controls of Yard');
  return status;
}

/** Nothing about zones over the picture: not under the camera's name, where it covered the camera's own clock. */
function expectNoZonesOnPicture() {
  const group = screen.queryByTestId('follow-badge-group');
  expect(group?.textContent ?? '').not.toMatch(/zones/i);
  expect(group?.querySelector('[data-stuck]') ?? null).toBeNull();
}

test("a camera whose position is unknown says when its zones resume in the bar beside the time, It's home, resume zones from there, nothing over the picture", async () => {
  let unknown = true;
  const { client } = await renderYard(ADMIN_ME, (shaped) => {
    // The capabilities renderYard set, read once before they are shaped.
    const shown = shaped.getPtzCapabilities('yard');
    vi.spyOn(shaped, 'getPtzCapabilities').mockImplementation(async () => ({
      ...(await shown),
      positionUnknown: unknown,
      zonesResumeInMs: unknown ? 83_000 : null,
    }));
  });
  const confirm = vi.spyOn(client, 'confirmPtzHome').mockImplementation(() => {
    unknown = false;
    return Promise.resolve({
      ok: true,
      verified: true,
      note: '',
      preset: null,
      position: null,
      superseded: false,
      method: null,
    });
  });

  const status = await zonesStatus();
  expect(status).toHaveTextContent(/^Zones resume in 1:2\d$/);
  expect(status).not.toHaveTextContent('·');
  expect(screen.queryByText(/Position unknown/)).toBeNull();
  expect(screen.queryByRole('button', { name: 'Camera is home' })).toBeNull();
  // The picture keeps the camera's name and the idle auto-follow chip: nothing about zones over it.
  expectNoZonesOnPicture();
  // The action is not on the bar itself: the status opens it.
  expect(screen.queryByRole('button', { name: "It's home, resume zones" })).toBeNull();

  fireEvent.click(status);
  const panel = await screen.findByRole('dialog', { name: /^Zones resume in/ });
  expect(panel).not.toHaveTextContent('…');
  fireEvent.click(within(panel).getByRole('button', { name: "It's home, resume zones" }));
  await waitFor(() => {
    expect(screen.queryByTestId('ptz-position-unknown')).toBeNull();
  }, LATE);
  expect(screen.queryByRole('dialog', { name: /Zones/ })).toBeNull();
  expect(confirm).toHaveBeenCalledWith('yard');
});

test('with nothing to count down the bar says Zones paused, with the same action', async () => {
  await renderYard(ADMIN_ME, (shaped) => {
    const shown = shaped.getPtzCapabilities('yard');
    vi.spyOn(shaped, 'getPtzCapabilities').mockImplementation(async () => ({
      ...(await shown),
      positionUnknown: true,
    }));
  });
  const status = await zonesStatus();
  expect(status).toHaveTextContent(/^Zones paused$/);
  expectNoZonesOnPicture();
  fireEvent.click(status);
  const panel = await screen.findByRole('dialog', { name: 'Zones paused' });
  expect(
    within(panel).getByRole('button', { name: "It's home, resume zones" }),
  ).toBeInTheDocument();
});

test("a user without the Ptz permission is not offered It's home, resume zones", async () => {
  await renderYard(userWith(['live']), (shaped) => {
    const shown = shaped.getPtzCapabilities('yard');
    vi.spyOn(shaped, 'getPtzCapabilities').mockImplementation(async () => ({
      ...(await shown),
      positionUnknown: true,
    }));
  });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });

  expect(screen.queryByRole('button', { name: "It's home, resume zones" })).toBeNull();
});

test('a camera with no way home offers no Pick a target, whatever its switches say', async () => {
  await renderYard(ADMIN_ME, (shaped) => {
    const shown = shaped.getPtzCapabilities('yard');
    vi.spyOn(shaped, 'getPtzCapabilities').mockImplementation(async () => ({
      ...(await shown),
      noWayHome: true,
    }));
  });
  const button = await screen.findByRole('button', { name: 'PTZ', hidden: true }, LATE);
  if (button.closest('[data-tray][hidden]') !== null) {
    fireEvent.click(screen.getByRole('button', { name: 'More controls' }));
  }
  fireEvent.click(button);
  await screen.findByRole('button', { name: 'Click to move', hidden: true }, LATE);

  expect(screen.queryByRole('button', { name: 'Pick a target' })).toBeNull();
});
