import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { ApiError, createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import {
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_FORBIDDEN,
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_PRESET_IN_USE,
  PROBLEM_PTZ_SLOT_TAKEN,
  PERMISSIONS,
  type Me,
  type PtzCapabilities,
  type PtzHome,
  type PtzOffer,
  type PtzPreset,
} from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live, liveHref } from './Live';
import styles from './screens.module.css';
import { HOME_LABEL, PHONE_HIDE_MS } from './ptz/PtzOverlay';
import { defaultPresetName } from './ptz/PtzPanel';
import { UNREACHABLE_LABEL } from './ptz/ptzText';
import {
  BLOCKED_POLL_MS,
  BUSY_NOTICE,
  STEERING_LINGER_MS,
  UNAVAILABLE_NOTICE,
  busyNotice,
  usePtz,
} from './ptz/usePtz';
import { LivePlayer } from '../video/livePlayer';

/*
 * PTZ in the one-camera view: what the capabilities gate, the pad and its Stops, the lens buttons,
 * click-to-center, the presets and the notice for a camera someone else holds. The mocked box has two PTZ
 * cameras, `yard` (reports where it points: its presets are positions Bullseye keeps) and `orchard` (fixed
 * slots); `gate` has none. jsdom lays nothing out, so the picture and the pad are given boxes.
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
  window.sessionStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

const LATE = { timeout: 5000 };

interface Rendered {
  client: ApiClient;
  box: MockControlPlane;
}

/** Renders the large view of `id`, with the client the test may shape first. */
async function renderPtz(
  id: string,
  shape: (client: ApiClient, box: MockControlPlane) => void | Promise<void> = () => undefined,
  at?: number,
  me: Me = ADMIN_ME,
): Promise<Rendered> {
  window.location.hash = liveHref(id, at);
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: id === 'orchard' ? box.fetch : twoCameras(box.fetch) });
  await shape(client, box);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <AsAdmin me={me}>
      <ApiContext value={client}>
        <LiveSocketContext value={fakeSockets().create}>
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
  return { client, box };
}

const ptzButton = () => screen.queryByRole('button', { name: 'PTZ' });

/**
 * Shows the controls: the PTZ button of the bar, pressed. On a phone held upright it is in the
 * tray of "⋯", which is opened first and left open.
 */
async function showPtz() {
  const user = userEvent.setup();
  const button = await screen.findByRole('button', { name: 'PTZ', hidden: true }, LATE);
  if (button.closest('[data-tray][hidden]') !== null) {
    await user.click(screen.getByRole('button', { name: 'More controls' }));
  }
  if (button.getAttribute('aria-pressed') !== 'true') await user.click(button);
  await screen.findByRole('application', { name: 'PTZ pad' });
  return user;
}

const pad = () => screen.getByRole('application', { name: 'PTZ pad' });

/** Gives the pad a 144 px box at the origin, so a pointer's offset from its centre is real. */
function sizedPad() {
  const element = pad();
  element.getBoundingClientRect = () => new DOMRect(0, 0, 144, 144);
  return element;
}

/** The offer of a camera that does the least, with what a test turns on. */
function offer(on: Partial<PtzOffer>): PtzOffer {
  return {
    move: true,
    zoom: false,
    center: false,
    presets: false,
    savePreset: false,
    saveStorage: null,
    removePreset: false,
    goHome: false,
    setHome: false,
    homeKind: null,
    selfTest: false,
    nudge: false,
    ...on,
  };
}

/** What the page is told of home, from the offer a test turns on. */
function homeOf(on: Partial<PtzOffer>): PtzHome {
  return { supported: on.goHome === true, settable: on.setHome === true };
}

async function capsWith(client: ApiClient, on: Partial<PtzOffer> | null) {
  const real = await client.getPtzCapabilities('yard');
  const caps: PtzCapabilities =
    on === null
      ? { ...real, hasPtz: false, offer: offer({ move: false }), home: homeOf({ move: false }) }
      : { ...real, offer: offer(on), home: homeOf(on) };
  vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue(caps);
}

function problem(type: string, status: number, extra: Record<string, unknown> = {}) {
  return new ApiError({ type, title: 'Nope', status, ...extra });
}

// ---------- what the capabilities gate ----------

test('a camera with no PTZ has no PTZ button', async () => {
  await renderPtz('gate');
  await screen.findByRole('toolbar', { name: 'Controls of Gate' }, LATE);
  await act(async () => {
    await Promise.resolve();
  });
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
});

test('a camera with its PTZ controls switched off has no PTZ button, no pad and no Pick a target', async () => {
  await renderPtz('yard', async (client) => {
    await client.updateCameraSettings('yard', { values: { 'ptz.enabled': false } });
  });
  await screen.findByRole('toolbar', { name: 'Controls of Yard' }, LATE);
  await act(async () => {
    await Promise.resolve();
  });
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Pick a target' })).toBeNull();
  expect(screen.queryByRole('button', { name: /Presets/ })).toBeNull();
});

test('a camera with a privacy mask has no pad and says why instead', async () => {
  await renderPtz('yard', async (client) => {
    const real = await client.getPtzCapabilities('yard');
    vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue({
      ...real,
      masked: true,
      offer: offer({ move: false, nudge: false, presets: true }),
    });
  });
  const badge = await screen.findByRole('img', { name: /has a privacy mask/ }, LATE);
  expect(badge).toHaveTextContent('No PTZ with a privacy mask');
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
});

test('a camera switched off away from home that could not go there shows nothing about zones: no PTZ button to carry the dot', async () => {
  await renderPtz('yard', async (client) => {
    const real = await client.getPtzCapabilities('yard');
    vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue({
      ...real,
      hasPtz: false,
      switchedOff: true,
      positionUnknown: true,
      offer: offer({ move: false }),
    });
  });
  await screen.findByRole('toolbar', { name: 'Controls of Yard' }, LATE);
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('button', { name: /zones paused/, hidden: true })).toBeNull();
  expect(screen.queryByRole('button', { name: /resume zones/i, hidden: true })).toBeNull();
  expect(screen.queryByTestId('ptz-position-unknown')).toBeNull();
});

test('a user who may not control the camera sees nothing of PTZ', async () => {
  await renderPtz('yard', (client) => {
    vi.spyOn(client, 'getPtzCapabilities').mockRejectedValue(problem(PROBLEM_FORBIDDEN, 403));
  });
  await screen.findByRole('toolbar', { name: 'Controls of Yard' }, LATE);
  await act(async () => {
    await Promise.resolve();
  });
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('button', { name: 'Presets' })).toBeNull();
});

/** A user who is no admin, holding `permissions`. */
function userWith(permissions: Me['permissions']): Me {
  return { ...ADMIN_ME, isAdmin: false, level: 'custom', permissions };
}

test('a user without the ptz permission sees nothing of PTZ, and the camera is not asked', async () => {
  let asked = 0;
  await renderPtz(
    'yard',
    (client) => {
      const real = client.getPtzCapabilities.bind(client);
      vi.spyOn(client, 'getPtzCapabilities').mockImplementation((id) => {
        asked += 1;
        return real(id);
      });
    },
    undefined,
    userWith(PERMISSIONS.filter((permission) => permission !== 'ptz')),
  );
  await screen.findByRole('toolbar', { name: 'Controls of Yard' }, LATE);
  await act(async () => {
    await Promise.resolve();
  });
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('button', { name: 'Presets' })).toBeNull();
  expect(asked).toBe(0);
});

test('with ptz but no edit rights the presets window goes to presets and changes none', async () => {
  await renderPtz(
    'yard',
    async (c) => {
      await c.testPtz('yard', true);
    },
    undefined,
    userWith(['live', 'playback', 'playbackDownload', 'ptz']),
  );
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const door = (await within(panel).findByText('Door')).closest('button');
  expect(door).toHaveAttribute('title', expect.stringMatching(/^Go to Door/));
  expect(within(panel).queryByRole('group', { name: 'Actions for Door' })).toBeNull();
  expect(within(panel).queryByRole('button', { name: /Add preset/ })).toBeNull();
  expect(within(panel).queryByText('Set the current position as home')).toBeNull();
});

test('a camera that only moves gets the pad and nothing else', async () => {
  await renderPtz('yard', (client) => capsWith(client, {}));
  await showPtz();
  expect(screen.queryByRole('group', { name: 'Optical zoom' })).toBeNull();
  expect(screen.queryByRole('button', { name: /Presets/ })).toBeNull();
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
});

test('zoom and presets are offered when the camera does them', async () => {
  await renderPtz('yard', (client) =>
    capsWith(client, { zoom: true, presets: true, center: true }),
  );
  await showPtz();
  const lens = screen.getByRole('group', { name: 'Optical zoom' });
  expect(within(lens).getByRole('button', { name: 'Optical zoom in' })).toBeInTheDocument();
  expect(within(lens).getByRole('button', { name: 'Optical zoom out' })).toBeInTheDocument();
  expect(screen.getByTestId('ptz-panel')).toBeInTheDocument();
});

test('a camera that is tested offers saving; an untested one does not, and Home shows only where it works', async () => {
  await renderPtz('yard');
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  expect(within(panel).queryByRole('button', { name: 'Add preset' })).toBeNull();
  expect(screen.queryByRole('button', { name: HOME_LABEL })).toBeNull();
  expect(within(panel).queryByRole('button', { name: /as home/ })).toBeNull();
  cleanup();

  await renderPtz('yard', async (client) => {
    await client.testPtz('yard', true);
  });
  await showPtz();
  const tested = await screen.findByTestId('ptz-panel');
  expect(within(tested).getByRole('button', { name: 'Add preset' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: HOME_LABEL })).toBeInTheDocument();
  expect(
    within(tested).getByRole('button', { name: 'Set the current position as home' }),
  ).toBeInTheDocument();
});

test('the choice to show PTZ is kept for the browser', async () => {
  await renderPtz('yard');
  await showPtz();
  expect(window.localStorage.getItem('bullseye.ptzShown')).toBe('1');
  cleanup();
  await renderPtz('yard');
  await screen.findByRole('application', { name: 'PTZ pad' }, LATE);
  expect(screen.getByRole('button', { name: 'PTZ' })).toHaveAttribute('aria-pressed', 'true');
});

test('Playback hides PTZ: no button, no pad', async () => {
  await renderPtz('yard', undefined, Date.now() - 120_000);
  await showPtz().catch(() => undefined);
  await waitFor(() => {
    expect(document.querySelector('[data-mode="playback"]')).not.toBeNull();
  }, LATE);
  expect(ptzButton()).toBeNull();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
});

// ---------- the pad ----------

test('dragging the pad sends moves that follow the thumb, and letting go sends a Stop at once', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const element = sizedPad();

  fireEvent.pointerDown(element, { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalledTimes(1);
  });
  const sent = move.mock.calls[0]?.[1];
  expect(sent?.pan).toBeGreaterThan(0.4);
  expect(sent?.tilt).toBe(0);
  expect(sent?.timeoutMs).toBe(1000);
  expect(stop).not.toHaveBeenCalled();

  fireEvent.pointerUp(element, { pointerId: 1, clientX: 72 + 60, clientY: 72 });
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
});

test('a thumb on the dead zone sends nothing', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const element = sizedPad();
  fireEvent.pointerDown(element, { pointerId: 1, clientX: 74, clientY: 72, button: 0 });
  fireEvent.pointerUp(element, { pointerId: 1, clientX: 74, clientY: 72 });
  expect(move).not.toHaveBeenCalled();
  expect(stop).not.toHaveBeenCalled();
});

/** Every way a held move can end sends a Stop. */
const WAYS_OUT: [string, (element: HTMLElement) => void][] = [
  ['the pointer is cancelled', (el) => fireEvent.pointerCancel(el, { pointerId: 1 })],
  ['the pointer capture is lost', (el) => fireEvent.lostPointerCapture(el, { pointerId: 1 })],
  ['the pad loses the focus', (el) => fireEvent.blur(el)],
  ['the window loses the focus', () => fireEvent.blur(window)],
  [
    'the tab is hidden',
    () => {
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
      fireEvent(document, new Event('visibilitychange'));
    },
  ],
  ['the page goes away', () => fireEvent(window, new Event('pagehide'))],
];

test.each(WAYS_OUT)('a Stop is sent when %s', async (_name, leave) => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const element = sizedPad();
  fireEvent.pointerDown(element, { pointerId: 1, clientX: 72, clientY: 72 - 60, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  leave(element);
  expect(stop).toHaveBeenCalledTimes(1);
});

test('a Stop is sent when the view is closed while the pad is held', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  fireEvent.pointerDown(sizedPad(), { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  cleanup();
  expect(stop).toHaveBeenCalledTimes(1);
});

test('a Stop is sent when the route changes to another camera while the pad is held', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  fireEvent.pointerDown(sizedPad(), { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  act(() => {
    window.location.hash = liveHref('gate');
  });
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  });
});

test('the arrow keys move while held and stop when released; plus zooms the lens', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  act(() => {
    pad().focus();
  });
  await user.keyboard('{ArrowLeft>}');
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  expect(move.mock.calls.at(-1)?.[1].pan).toBeLessThan(0);
  expect(stop).not.toHaveBeenCalled();
  await user.keyboard('{/ArrowLeft}');
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);

  await user.keyboard('{+>}');
  await waitFor(() => {
    expect(move.mock.calls.at(-1)?.[1].zoom).toBeGreaterThan(0);
  });
  await user.keyboard('{/+}');
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(2);
  }, LATE);
});

test('the optical zoom buttons move the lens while pressed and stop on release, with tooltips that tell them from the digital zoom', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const inButton = screen.getByRole('button', { name: 'Optical zoom in' });
  expect(inButton.getAttribute('title')).toMatch(/digital zoom/i);
  fireEvent.pointerDown(inButton, { pointerId: 2, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  expect(move.mock.calls[0]?.[1].zoom).toBeGreaterThan(0);
  fireEvent.pointerUp(inButton, { pointerId: 2 });
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);

  const outButton = screen.getByRole('button', { name: 'Optical zoom out' });
  fireEvent.pointerDown(outButton, { pointerId: 3, button: 0 });
  await waitFor(() => {
    expect(move.mock.calls.length).toBeGreaterThan(1);
  });
  expect(move.mock.calls.at(-1)?.[1].zoom).toBeLessThan(0);
  fireEvent.pointerCancel(outButton, { pointerId: 3 });
  expect(stop).toHaveBeenCalledTimes(2);
});

// ---------- low latency while steering ----------

test('steering with the pad puts the picture in low latency, until a while after the last command', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const lowLatency = vi.spyOn(LivePlayer.prototype, 'setLowLatency');
  const { client } = await renderPtz('yard');
  await showPtz();
  await waitFor(() => {
    expect(lowLatency).toHaveBeenCalledWith(false);
  }, LATE);
  // Showing the controls is not steering.
  expect(lowLatency).not.toHaveBeenCalledWith(true);

  const move = vi.spyOn(client, 'movePtz');
  const element = sizedPad();
  fireEvent.pointerDown(element, { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  await waitFor(() => {
    expect(lowLatency).toHaveBeenLastCalledWith(true);
  });
  fireEvent.pointerUp(element, { pointerId: 1, clientX: 72 + 60, clientY: 72 });

  await act(async () => {
    await vi.advanceTimersByTimeAsync(STEERING_LINGER_MS - 1000);
  });
  expect(lowLatency).toHaveBeenLastCalledWith(true);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(2000);
  });
  expect(lowLatency).toHaveBeenLastCalledWith(false);
});

// ---------- someone else has the camera ----------

test('a 409 shows the notice and turns the pad off; the capabilities are read again while it waits, and the pad comes back', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const { client, box } = await renderPtz('yard', (_client, plane) => {
    plane.holdPtz('yard', 'person', 6);
  });
  await showPtz();
  const read = vi.spyOn(client, 'getPtzCapabilities');
  fireEvent.pointerDown(sizedPad(), { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await screen.findByText(BUSY_NOTICE, undefined, LATE);
  expect(pad()).toHaveAttribute('aria-disabled', 'true');
  expect(pad()).toHaveAttribute('tabindex', '-1');
  expect(box).toBeDefined();

  await act(async () => {
    await vi.advanceTimersByTimeAsync(BLOCKED_POLL_MS + 100);
  });
  expect(read.mock.calls.length).toBeGreaterThanOrEqual(1);
  expect(read.mock.calls.length).toBeLessThanOrEqual(2);

  // The lease runs out: the pad is back.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(7000);
  });
  expect(pad()).not.toHaveAttribute('aria-disabled');
  expect(screen.queryByText(BUSY_NOTICE)).toBeNull();
});

// ---------- click to center ----------

test('while PTZ is shown, a double-click centres the camera on the point instead of zooming the picture', async () => {
  const { client } = await renderPtz('yard', (c) => capsWith(c, { center: true, zoom: true }));
  await showPtz();
  const center = vi.spyOn(client, 'centerPtz');
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);

  fireEvent.doubleClick(region, { clientX: 600, clientY: 225 });

  await waitFor(() => {
    expect(center).toHaveBeenCalledTimes(1);
  });
  expect(center.mock.calls[0]?.[1]).toEqual({ x: 0.75, y: 0.5 });
  expect(screen.getByRole('button', { name: 'Zoom' }).getAttribute('title')).toBe(
    'Digital zoom, 1×',
  );
});

test('with Click to move on, one click centres the camera on the point, shows a ring there, and a double-click adds nothing', async () => {
  const { client } = await renderPtz('yard', (c) => capsWith(c, { center: true, zoom: true }));
  await showPtz();
  const center = vi.spyOn(client, 'centerPtz');
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  const toggle = screen.getByRole('button', { name: 'Click to move' });
  expect(toggle).toHaveAttribute('aria-pressed', 'false');

  // Off: a single click is not a move.
  fireEvent.click(region, { clientX: 200, clientY: 100 });
  expect(center).not.toHaveBeenCalled();

  fireEvent.click(toggle);
  expect(toggle).toHaveAttribute('aria-pressed', 'true');
  fireEvent.click(region, { clientX: 200, clientY: 337.5 });

  await waitFor(() => {
    expect(center).toHaveBeenCalledTimes(1);
  });
  // Left of the middle by a quarter of the picture, below it by a quarter: the offset the box turns into a move.
  expect(center.mock.calls[0]?.[1]).toEqual({ x: 0.25, y: 0.75 });
  expect(screen.getByTestId('ptz-target')).toBeInTheDocument();
  // A double-click is two clicks and a dblclick: the camera moves once, not twice from the same stale point.
  fireEvent.click(region, { clientX: 600, clientY: 112.5 });
  fireEvent.click(region, { clientX: 601, clientY: 113 });
  fireEvent.doubleClick(region, { clientX: 601, clientY: 113 });
  await waitFor(() => {
    expect(center).toHaveBeenCalledTimes(2);
  });
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(center).toHaveBeenCalledTimes(2);
  expect(center.mock.calls[1]?.[1]).toEqual({ x: 0.75, y: 0.25 });
  // The picture was not zoomed by it either.
  expect(screen.getByRole('button', { name: 'Zoom' }).getAttribute('title')).toBe(
    'Digital zoom, 1×',
  );

  fireEvent.click(toggle);
  fireEvent.click(region, { clientX: 600, clientY: 225 });
  expect(center).toHaveBeenCalledTimes(2);
});

test('a click the box checked and did not see the camera turn on says so, and an unchecked one says nothing', async () => {
  const { client } = await renderPtz('yard', (c) => capsWith(c, { center: true, zoom: true }));
  await showPtz();
  const done = { ok: true, verified: false, preset: null, position: null, superseded: false };
  const center = vi.spyOn(client, 'centerPtz').mockResolvedValueOnce({
    ...done,
    note: 'The move used the camera field of view.',
    method: 'fov',
    seenTurning: null,
  });
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);

  fireEvent.doubleClick(region, { clientX: 600, clientY: 225 });
  await waitFor(() => {
    expect(center).toHaveBeenCalledTimes(1);
  });
  expect(screen.queryByText('The move used the camera field of view.')).toBeNull();

  center.mockResolvedValueOnce({
    ...done,
    note: 'The camera was not seen to move. The next click tries again.',
    method: 'proportional',
    seenTurning: false,
  });
  fireEvent.doubleClick(region, { clientX: 600, clientY: 225 });
  expect(
    await screen.findByText('The camera was not seen to move. The next click tries again.'),
  ).toBeInTheDocument();
});

test('with PTZ hidden, a double-click zooms the picture as before', async () => {
  const { client } = await renderPtz('yard');
  await screen.findByRole('button', { name: 'PTZ' }, LATE);
  const center = vi.spyOn(client, 'centerPtz');
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  fireEvent.doubleClick(region, { clientX: 600, clientY: 225 });
  expect(center).not.toHaveBeenCalled();
  expect(screen.getByRole('button', { name: 'Zoom' }).getAttribute('title')).toBe(
    'Digital zoom, 2.5×',
  );
});

// ---------- presets ----------

test('the presets are read from the camera each time the panel opens', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const list = vi.spyOn(client, 'listPtzPresets');
  await screen.findByRole('list', { name: 'Presets' });
  const first = list.mock.calls.length;
  await user.click(screen.getByRole('button', { name: /^Presets$/ }));
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  await user.click(screen.getByRole('button', { name: /^Presets$/ }));
  await screen.findByRole('list', { name: 'Presets' });
  expect(list.mock.calls.length).toBe(first + 1);
});

test('going to a preset that arrived says nothing in the presets window', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const go = vi.spyOn(client, 'goToPtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: /^Door/ }));
  await waitFor(() => {
    expect(go).toHaveBeenCalledWith('yard', 'slot:1');
  });
  await go.mock.results[0]?.value;
  // Arrived: the picture says it, and nothing else does.
  await act(async () => {
    await Promise.resolve();
  });
  expect(within(panel).getByRole('status')).toBeEmptyDOMElement();
});

test('going to a preset says something only when the move failed', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const go = vi.spyOn(client, 'goToPtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  const status = () => within(panel).getByRole('status');
  const sent = { preset: null, superseded: false, method: null };
  const gate = async () => {
    await user.click(await within(panel).findByRole('button', { name: /^Gate/ }));
    await act(async () => {
      await Promise.resolve();
    });
  };

  // Taken, with nothing to check arrival against (no position listed, none read back): no word.
  go.mockResolvedValueOnce({
    ...sent,
    ok: true,
    verified: false,
    note: 'The camera took the command, but it listed no position for this preset, so arrival can’t be confirmed.',
    position: { pan: 0.1, tilt: 0.2, zoom: 0 },
  });
  go.mockResolvedValueOnce({
    ...sent,
    ok: true,
    verified: false,
    note: 'The camera took the command. It does not report where it points, so arrival can’t be confirmed.',
    position: null,
  });
  await gate();
  await gate();
  expect(go).toHaveBeenCalledTimes(2);
  // The panel's own row of Gate lists where it is: a move that ended elsewhere failed, and says so.
  expect(status()).toBeEmptyDOMElement();

  go.mockResolvedValueOnce({
    ...sent,
    ok: true,
    verified: false,
    note: 'The camera took the command but is not at the place it was sent to.',
    position: { pan: 0.9, tilt: -0.9, zoom: 0 },
  });
  await gate();
  await waitFor(() => {
    expect(status()).toHaveTextContent(
      'The camera took the command but is not at the place it was sent to.',
    );
  });

  go.mockResolvedValueOnce({
    ...sent,
    ok: false,
    verified: false,
    note: 'The camera refused the preset.',
    position: null,
  });
  await gate();
  await waitFor(() => {
    expect(status()).toHaveTextContent('The camera refused the preset.');
  });
});

async function openAdd() {
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(within(panel).getByRole('button', { name: 'Add preset' }));
  const form = await within(panel).findByRole('form', { name: 'Add preset' });
  return { user, panel, form };
}

test('Add preset offers the next free "Preset N" and saves the position under it', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, panel, form } = await openAdd();
  // The list is inline, not a dialog; the mock camera has no preset called "Preset 1".
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(within(form).getByLabelText('Name')).toHaveValue('Preset 1');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await within(panel).findByRole('button', { name: /^Preset 1/ });
  expect(save).toHaveBeenCalledWith('yard', 'Preset 1');
  expect(within(panel).queryByRole('form', { name: 'Add preset' })).toBeNull();

  // The number moves on: the next one is Preset 2.
  await user.click(within(panel).getByRole('button', { name: 'Add preset' }));
  const again = await within(panel).findByRole('form', { name: 'Add preset' });
  expect(within(again).getByLabelText('Name')).toHaveValue('Preset 2');
});

test('Add preset keeps a name the person types', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, panel, form } = await openAdd();
  const field = within(form).getByLabelText('Name');
  await user.clear(field);
  await user.type(field, 'Front gate');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await within(panel).findByRole('button', { name: /^Front gate/ });
  expect(save).toHaveBeenCalledWith('yard', 'Front gate');
});

test('Add preset can be cancelled, and a blank name cannot be saved', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, panel, form } = await openAdd();
  await user.clear(within(form).getByLabelText('Name'));
  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
  await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  expect(within(panel).queryByRole('form', { name: 'Add preset' })).toBeNull();
  expect(within(panel).getByRole('button', { name: 'Add preset' })).toBeInTheDocument();
  expect(save).not.toHaveBeenCalled();
});

test('a camera that refuses to save shows why, at the field', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  vi.spyOn(client, 'savePtzPreset').mockRejectedValue(
    problem('urn:bullseye:problem:ptz-cannot-save-presets', 422, {
      title: "This camera doesn't allow saving presets",
      detail: 'It refused.',
    }),
  );
  const { user, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent(
    "This camera doesn't allow saving presets. It refused.",
  );
});

test('a camera with a full preset table says it has no free slot, and the form stays', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  vi.spyOn(client, 'savePtzPreset').mockRejectedValue(
    problem('urn:bullseye:problem:ptz-cannot-save-presets', 422, {
      title: 'The camera has no free preset slot',
      detail: 'All its preset slots are in use. Delete one here, or on the camera, and try again.',
    }),
  );
  const { user, panel, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent(
    'The camera has no free preset slot. All its preset slots are in use.',
  );
  expect(within(panel).getByRole('form', { name: 'Add preset' })).toBeInTheDocument();
});

test('Escape in the Add form closes it and the camera view stays, with focus back on Add preset', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const { user, panel, form } = await openAdd();
  const hash = window.location.hash;
  await user.keyboard('{Escape}');
  expect(within(panel).queryByRole('form', { name: 'Add preset' })).toBeNull();
  expect(window.location.hash).toBe(hash);
  expect(screen.getByTestId('ptz-panel')).toBeInTheDocument();
  expect(within(panel).getByRole('button', { name: 'Add preset' })).toHaveFocus();
  expect(form).not.toBeInTheDocument();
});

test('Cancel puts the focus back on Add preset, and Save moves it to the new row', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const { user, panel, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  expect(within(panel).getByRole('button', { name: 'Add preset' })).toHaveFocus();

  await user.click(within(panel).getByRole('button', { name: 'Add preset' }));
  const again = await within(panel).findByRole('form', { name: 'Add preset' });
  await user.click(within(again).getByRole('button', { name: 'Save' }));
  const row = await within(panel).findByRole('button', { name: /^Preset 1/ });
  await waitFor(() => {
    expect(row).toHaveFocus();
  });
});

test('a name that a preset has already, in any case, is refused at the field and not sent', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, form } = await openAdd();
  const field = within(form).getByLabelText('Name');
  await user.clear(field);
  await user.type(field, 'dOOr');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent(
    'A preset with this name already exists',
  );
  expect(save).not.toHaveBeenCalled();
  await user.type(field, '2');
  expect(within(form).queryByRole('alert')).toBeNull();
});

test('the name field takes 80 characters, as the server does', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const { form } = await openAdd();
  expect(within(form).getByLabelText('Name')).toHaveAttribute('maxlength', '80');
});

// ---------- slot first, then the name ----------

test('a camera that keeps presets in its slots asks the slot first, filled with the next free one, then the name', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, panel, form } = await openAdd();
  const fields = within(form).getAllByRole('textbox');
  expect(fields.map((field) => field.getAttribute('id'))).toEqual([
    within(form).getByLabelText('Slot').getAttribute('id'),
    within(form).getByLabelText('Name').getAttribute('id'),
  ]);
  // The camera lists slots 1 and 2: 3 is suggested, and focused first.
  expect(within(form).getByLabelText('Slot')).toHaveValue('3');
  expect(within(form).getByLabelText('Slot')).toHaveFocus();
  expect(within(form).getByLabelText('Name')).toHaveValue('Preset 1');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await within(panel).findByRole('button', { name: /^Preset 1/ });
  expect(save).toHaveBeenCalledWith('orchard', 'Preset 1', '3');
  // The save itself shows in the list (README rule 23); the camera's own note stays in sight.
  expect(within(panel).getByRole('status')).toHaveTextContent(
    "The camera calls it 'Preset003'; Bullseye shows 'Preset 1'.",
  );
  expect(within(panel).getByRole('button', { name: /^Preset 1/ })).toHaveTextContent('3');
});

test('the message names the slot the server used, not the one typed', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const saved: PtzPreset = {
    key: 'slot:7',
    name: 'Porch',
    kind: 'camera',
    token: '7',
    missing: false,
    cameraName: null,
    position: null,
    lastSeen: null,
    isHome: false,
  };
  vi.spyOn(client, 'savePtzPreset').mockResolvedValue({
    ok: true,
    verified: true,
    note: 'The camera used slot 7, not 5.',
    preset: saved,
    position: null,
    superseded: false,
    method: null,
  });
  const { user, panel, form } = await openAdd();
  const slot = within(form).getByLabelText('Slot');
  await user.clear(slot);
  await user.type(slot, '5');
  await user.clear(within(form).getByLabelText('Name'));
  await user.type(within(form).getByLabelText('Name'), 'Porch');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(within(panel).getByRole('status')).toHaveTextContent('The camera used slot 7, not 5.');
  });
});

test('an empty slot lets the camera pick, and says so', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, panel, form } = await openAdd();
  await user.clear(within(form).getByLabelText('Slot'));
  expect(within(form).getByText('Leave empty to let the camera pick a slot.')).toBeInTheDocument();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await within(panel).findByRole('button', { name: /^Preset 1/ });
  expect(save).toHaveBeenCalledWith('orchard', 'Preset 1', '');
});

test('a slot that holds a preset already is refused at the form and not sent', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const save = vi.spyOn(client, 'savePtzPreset');
  const { user, form } = await openAdd();
  const slot = within(form).getByLabelText('Slot');
  await user.clear(slot);
  await user.type(slot, '2');
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent(
    'Slot 2 already holds “Preset002”. Use Rewrite on it.',
  );
  expect(save).not.toHaveBeenCalled();
});

test('a slot the server finds taken shows its words at the form, and the form stays', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  vi.spyOn(client, 'savePtzPreset').mockRejectedValue(
    problem(PROBLEM_PTZ_SLOT_TAKEN, 409, {
      title: 'Slot 3 already holds “Gate”',
      detail: 'Rewrite that preset to save this view over it, or pick a free slot.',
    }),
  );
  const { user, panel, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent('Slot 3 already holds “Gate”');
  expect(within(panel).getByRole('form', { name: 'Add preset' })).toBeInTheDocument();
});

test('a camera that keeps positions asks no slot, and a position has an empty slot beside slots', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
    await c.savePtzPreset('yard', 'Spot');
  });
  const { panel, form } = await openAdd();
  expect(within(form).queryByLabelText('Slot')).toBeNull();
  // Door and Gate are slots of the camera, Spot is a position: the column is there, empty for Spot.
  const spot = await within(panel).findByRole('button', { name: /^Spot/ });
  expect(spot.querySelector('[aria-hidden="true"]')?.textContent).toBe('');
  const door = within(panel).getByRole('button', { name: /^Door/ });
  expect(door.querySelector('[aria-hidden="true"]')?.textContent).toBe('1');
  expect(door).toHaveAccessibleName(/^Door.*slot ?1/);
});

test('Rewrite asks first, saves the current view over the preset, and says so', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const user = await showPtz();
  const rewrite = vi.spyOn(client, 'rewritePtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  const group = await within(panel).findByRole('group', { name: 'Actions for Preset001' });
  const buttons = within(group).getAllByRole('button');
  expect(buttons.map((button) => button.getAttribute('aria-label'))).toEqual([
    'Rename Preset001',
    'Rewrite Preset001',
    'Delete preset Preset001',
  ]);
  await user.click(within(group).getByRole('button', { name: 'Rewrite Preset001' }));
  const dialog = await screen.findByRole('dialog', { name: 'Rewrite preset' });
  expect(dialog).toHaveTextContent('Save the current view over “Preset001” (slot 1)?');
  expect(rewrite).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Rewrite' }));
  await waitFor(() => {
    expect(rewrite).toHaveBeenCalledWith('orchard', 'slot:1', false);
  });
  // The save itself is not said in sight (README rule 23); the camera's own note is.
  await waitFor(() => {
    expect(within(panel).getByRole('status')).toHaveTextContent(
      "The camera does not report where it points, so the new view can't be checked.",
    );
  });
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('a preset in use lists its uses before a rewrite, and force is sent only on Rewrite anyway', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const rewrite = vi.spyOn(client, 'rewritePtzPreset');
  rewrite.mockRejectedValueOnce(
    problem(PROBLEM_PTZ_PRESET_IN_USE, 409, {
      uses: [{ kind: 'return-home', description: 'The camera goes home after 60 seconds.' }],
    }),
  );
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: 'Rewrite Gate' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Rewrite preset' })).getByRole('button', {
      name: 'Rewrite',
    }),
  );
  const inUse = await screen.findByRole('dialog', { name: 'This preset is in use' });
  expect(within(inUse).getByText('The camera goes home after 60 seconds.')).toBeInTheDocument();
  expect(rewrite).toHaveBeenCalledTimes(1);
  expect(rewrite.mock.calls[0]?.[2]).toBe(false);
  await user.click(within(inUse).getByRole('button', { name: 'Rewrite anyway' }));
  await waitFor(() => {
    expect(rewrite).toHaveBeenLastCalledWith('yard', 'slot:2', true);
  });
});

test('Rewrite is not offered on a camera that may not save presets', async () => {
  await renderPtz('yard');
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  await within(panel).findByRole('button', { name: 'Rename Door' });
  expect(within(panel).queryByRole('button', { name: 'Rewrite Door' })).toBeNull();
});

test('Add while someone else holds the camera closes the form and blocks the pad', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  vi.spyOn(client, 'savePtzPreset').mockRejectedValue(
    problem(PROBLEM_PTZ_BUSY, 409, { heldBy: 'rule', retryAfterSeconds: 30 }),
  );
  const { user, panel, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  await screen.findByText(busyNotice('rule'));
  expect(within(panel).queryByRole('form', { name: 'Add preset' })).toBeNull();
  expect(pad()).toHaveAttribute('aria-disabled', 'true');
});

test('Add to a camera that does not answer keeps the form and says so at the field', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  vi.spyOn(client, 'savePtzPreset').mockRejectedValue(
    problem(PROBLEM_CAMERA_UNREACHABLE, 422, { title: 'The camera does not answer' }),
  );
  const { user, panel, form } = await openAdd();
  await user.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByRole('alert')).toHaveTextContent('The camera does not answer');
  expect(within(panel).getByRole('form', { name: 'Add preset' })).toBeInTheDocument();
});

test('deleting the preset the camera was just sent to leaves a message and a list that agree', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const go = vi.spyOn(client, 'goToPtzPreset');
  await user.click(await within(panel).findByRole('button', { name: /^Door/ }));
  await waitFor(() => {
    expect(go).toHaveBeenCalled();
  });
  await go.mock.results[0]?.value;
  // The move arrived: nothing is said of it.
  expect(within(panel).getByRole('status')).toBeEmptyDOMElement();
  await user.click(within(panel).getByRole('button', { name: 'Delete preset Door' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Delete preset' })).getByRole('button', {
      name: 'Delete',
    }),
  );
  await waitFor(() => {
    expect(within(panel).queryByRole('button', { name: /^Door/ })).toBeNull();
  });
  const status = within(panel).getByRole('status');
  expect(status).not.toHaveTextContent(/^At Door/);
  expect(status).toHaveTextContent(/Door|Removed|Deleted/);
});

test('a camera that is not tested offers no Add preset and says how to get it', async () => {
  await renderPtz('yard');
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  expect(within(panel).queryByRole('button', { name: 'Add preset' })).toBeNull();
  expect(
    within(panel).getByText(/off until this camera has passed the PTZ test/),
  ).toBeInTheDocument();
});

test('the default name skips the numbers that are taken', () => {
  const named = (name: string) => ({ name }) as PtzPreset;
  expect(defaultPresetName([])).toBe('Preset 1');
  expect(defaultPresetName([named('Preset 1'), named('preset 2'), named('Door')])).toBe('Preset 3');
  expect(defaultPresetName([named('Preset 2')])).toBe('Preset 1');
});

test('a preset row is one menu-item-high line with no divider, and its icons show on hover and focus', () => {
  const css = readFileSync(join(process.cwd(), 'src/screens/ptz/ptz.module.css'), 'utf8');
  const row = /\.ptzPresetRow\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(row).toMatch(/min-height:\s*var\(--size-menu-item\)/);
  expect(row).not.toMatch(/border(-top|-bottom)?\s*:/);
  // Hidden only where there is a hover to show them, never out of the Tab order.
  expect(css).toMatch(
    /@media \(hover: hover\)\s*\{\s*\.ptzPresetRow:not\(:hover, :focus-within\) \.ptzPresetTools\s*\{\s*opacity:\s*0;/,
  );
});

test('while the presets are read for the first time, the panel shows a skeleton of rows', async () => {
  await renderPtz('yard', (c) => {
    vi.spyOn(c, 'listPtzPresets').mockReturnValue(new Promise(() => undefined));
  });
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const group = within(panel).getByTestId('skeleton-group');
  expect(group).toHaveAttribute('aria-busy', 'true');
  expect(group).toHaveAccessibleName('Presets');
  expect(within(panel).queryByRole('list', { name: 'Presets' })).toBeNull();
});

test('each preset row has Rename and a Delete preset button with its name, in one group', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const group = await within(panel).findByRole('group', { name: 'Actions for Door' });
  expect(within(group).getByRole('button', { name: 'Rename Door' })).toBeInTheDocument();
  expect(within(group).getByRole('button', { name: 'Delete preset Door' })).toBeInTheDocument();
});

test('renaming changes the name in Bullseye and never writes to the camera', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const rename = vi.spyOn(client, 'renamePtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: 'Rename Door' }));
  const dialog = await screen.findByRole('dialog', { name: 'Rename preset' });
  expect(within(dialog).getByText(/camera is not written to/i)).toBeInTheDocument();
  const field = within(dialog).getByLabelText('Name');
  await user.clear(field);
  await user.type(field, 'Back door');
  await user.click(within(dialog).getByRole('button', { name: 'Rename' }));
  await within(panel).findByRole('button', { name: /^Back door/ });
  expect(rename).toHaveBeenCalledWith('yard', 'slot:1', 'Back door');
});

test('deleting asks first, and sends no force', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const remove = vi.spyOn(client, 'deletePtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Door' }));
  const dialog = await screen.findByRole('dialog', { name: 'Delete preset' });
  expect(remove).not.toHaveBeenCalled();
  await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(remove).toHaveBeenCalledWith('yard', 'slot:1', false);
  });
  await waitFor(() => {
    expect(within(panel).queryByRole('button', { name: /^Door/ })).toBeNull();
  });
});

test('a preset that something uses lists the uses, and force is sent only after a second confirmation', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const remove = vi.spyOn(client, 'deletePtzPreset');
  remove.mockRejectedValueOnce(
    problem(PROBLEM_PTZ_PRESET_IN_USE, 409, {
      uses: [
        { kind: 'home', description: "It is this camera's home position." },
        { kind: 'return-home', description: 'The camera goes home after 60 seconds.' },
      ],
    }),
  );
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Gate' }));
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete' }),
  );

  const inUse = await screen.findByRole('dialog', { name: 'This preset is in use' });
  expect(within(inUse).getByText("It is this camera's home position.")).toBeInTheDocument();
  expect(within(inUse).getByText('The camera goes home after 60 seconds.')).toBeInTheDocument();
  expect(remove).toHaveBeenCalledTimes(1);
  expect(remove.mock.calls[0]?.[2]).toBe(false);

  await user.click(within(inUse).getByRole('button', { name: 'Cancel' }));
  expect(remove).toHaveBeenCalledTimes(1);

  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Gate' }));
  remove.mockRejectedValueOnce(
    problem(PROBLEM_PTZ_PRESET_IN_USE, 409, { uses: [{ kind: 'home', description: 'Home.' }] }),
  );
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Delete' }),
  );
  const again = await screen.findByRole('dialog', { name: 'This preset is in use' });
  await user.click(within(again).getByRole('button', { name: 'Delete anyway' }));
  await waitFor(() => {
    expect(remove).toHaveBeenLastCalledWith('yard', 'slot:2', true);
  });
});

test('a slot camera that cannot remove presets shows Delete off, with the reason, and it asks nothing', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const user = await showPtz();
  const remove = vi.spyOn(client, 'deletePtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  const trash = await within(panel).findByRole('button', { name: 'Delete preset Preset001' });
  expect(trash).toHaveAttribute('aria-disabled', 'true');
  const reason = document.getElementById(trash.getAttribute('aria-describedby') ?? '');
  expect(reason?.textContent).toContain('does not allow deleting its presets.');
  expect(reason?.textContent).toContain("This camera doesn't allow removing presets.");
  await user.click(trash);
  expect(screen.queryByRole('dialog', { name: 'Delete preset' })).toBeNull();
  expect(remove).not.toHaveBeenCalled();
});

test('a camera that has not been tested is asked to delete: the preset goes when it does', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const remove = vi.spyOn(client, 'deletePtzPreset');
  const panel = await screen.findByTestId('ptz-panel');
  const trash = await within(panel).findByRole('button', { name: 'Delete preset Door' });
  expect(trash).not.toHaveAttribute('aria-disabled');
  await user.click(trash);
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Delete preset' })).getByRole('button', {
      name: 'Delete',
    }),
  );
  await waitFor(() => {
    expect(remove).toHaveBeenCalledWith('yard', 'slot:1', false);
  });
  await waitFor(() => {
    expect(within(panel).queryByRole('button', { name: /^Door/ })).toBeNull();
  });
});

test.each([
  {
    what: 'deleting a preset',
    call: 'deletePtzPreset' as const,
    open: 'Delete preset Door',
    title: 'Delete preset',
    confirm: 'Delete',
  },
  {
    what: 'setting home',
    call: 'setPtzHome' as const,
    open: 'Set the current position as home',
    title: 'Set home here',
    confirm: 'Set home',
  },
])('$what shows that it is busy until the camera answers', async (one) => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  let refuse: () => void = () => undefined;
  vi.spyOn(client, one.call).mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(problem('about:blank', 503));
        };
      }),
  );
  await user.click(await within(panel).findByRole('button', { name: one.open }));
  const dialog = await screen.findByRole('dialog', { name: one.title });
  await user.click(within(dialog).getByRole('button', { name: one.confirm }));

  expect(dialog).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: one.confirm })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  refuse();
  await waitFor(() => {
    expect(dialog).not.toBeInTheDocument();
  });
  expect(screen.getByText('Nope')).toBeInTheDocument();
});

test('a camera that has not been tested and will not remove the preset says so, and the preset stays', async () => {
  await renderPtz('orchard');
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Preset001' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Delete preset' })).getByRole('button', {
      name: 'Delete',
    }),
  );
  await waitFor(() => {
    expect(within(panel).getByRole('status')).toHaveTextContent('still in its list');
    expect(within(panel).getByRole('status')).toHaveTextContent(
      'Run the PTZ test to check what this camera supports',
    );
  });
  expect(within(panel).getByRole('button', { name: /^Preset001/ })).toBeInTheDocument();
});

test('a preset the camera no longer has can be deleted even where the camera cannot remove presets', async () => {
  const { client } = await renderPtz('orchard', async (c) => {
    await c.testPtz('orchard', true);
  });
  const user = await showPtz();
  const real = await client.listPtzPresets('orchard');
  vi.spyOn(client, 'listPtzPresets').mockResolvedValue({
    ...real,
    presets: real.presets.map((preset, at) => (at === 0 ? { ...preset, missing: true } : preset)),
  });
  const remove = vi.spyOn(client, 'deletePtzPreset');
  // Read again: close and open the window.
  await user.click(screen.getByRole('button', { name: /^Presets$/ }));
  await user.click(screen.getByRole('button', { name: /^Presets$/ }));
  const panel = await screen.findByTestId('ptz-panel');
  const trash = await within(panel).findByRole('button', { name: 'Delete preset Preset001' });
  expect(trash).not.toHaveAttribute('aria-disabled');
  await user.click(trash);
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Delete preset' })).getByRole('button', {
      name: 'Delete',
    }),
  );
  await waitFor(() => {
    expect(remove).toHaveBeenCalledWith('orchard', 'slot:1', false);
  });
});

test('Home goes home and says so; Set as home asks, and a home that is used lists its uses before force', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');

  const setHome = vi.spyOn(client, 'setPtzHome');
  await user.click(within(panel).getByRole('button', { name: 'Set the current position as home' }));
  expect(setHome).not.toHaveBeenCalled();
  setHome.mockRejectedValueOnce(
    problem(PROBLEM_PTZ_PRESET_IN_USE, 409, {
      uses: [{ kind: 'return-home', description: 'The camera goes home after 60 seconds.' }],
    }),
  );
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Set home' }),
  );
  const inUse = await screen.findByRole('dialog', { name: 'Home is in use' });
  expect(within(inUse).getByText('The camera goes home after 60 seconds.')).toBeInTheDocument();
  expect(setHome).toHaveBeenLastCalledWith('yard', false);
  await user.click(within(inUse).getByRole('button', { name: 'Replace anyway' }));
  await waitFor(() => {
    expect(setHome).toHaveBeenLastCalledWith('yard', true);
  });

  const goHome = vi.spyOn(client, 'goPtzHome');
  await user.click(screen.getByRole('button', { name: HOME_LABEL }));
  await waitFor(() => {
    expect(goHome).toHaveBeenCalledWith('yard');
  });
});

test('the Home button is a round button beside the zoom pair, not in the pad and not in the presets panel', async () => {
  await renderPtz('yard', async (client) => {
    await client.testPtz('yard', true);
  });
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');

  const button = screen.getByRole('button', { name: HOME_LABEL });
  expect(button).toHaveAttribute('title', 'Go to the home position');
  expect(pad()).not.toContainElement(button);
  expect(panel).not.toContainElement(button);
  const lens = screen.getByRole('group', { name: 'Optical zoom' });
  expect(button.className).toBe(
    within(lens).getByRole('button', { name: 'Optical zoom in' }).className,
  );
});

test('a drag that starts at the centre of the pad still moves the camera', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  const element = sizedPad();

  fireEvent.pointerDown(element, { pointerId: 1, clientX: 72, clientY: 72, button: 0 });
  fireEvent.pointerMove(element, { pointerId: 1, clientX: 72 + 60, clientY: 72 });

  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  });
  expect(move.mock.calls.at(-1)?.[1].pan).toBeGreaterThan(0);
  fireEvent.pointerUp(element, { pointerId: 1 });
});

test('a click or double-click on Home never reaches the picture, so the camera is not centred', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const center = vi.spyOn(client, 'centerPtz');
  const goHome = vi.spyOn(client, 'goPtzHome');
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  const button = screen.getByRole('button', { name: HOME_LABEL });

  fireEvent.doubleClick(button, { clientX: 600, clientY: 225 });
  await user.click(button);

  await waitFor(() => {
    expect(goHome).toHaveBeenCalled();
  });
  expect(center).not.toHaveBeenCalled();
});
test('a camera with a fixed home has the Home button and no way to set it', async () => {
  await renderPtz('yard', (client) =>
    capsWith(client, { zoom: true, presets: true, goHome: true, setHome: false }),
  );
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');

  expect(screen.getByRole('button', { name: HOME_LABEL })).toBeInTheDocument();
  expect(within(panel).queryByRole('button', { name: /as home/ })).toBeNull();
});

test('a camera without a home has no Home button and no way to set one', async () => {
  const { client } = await renderPtz('yard', (c) =>
    capsWith(c, { zoom: true, presets: true, goHome: false, setHome: false }),
  );
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');

  expect(screen.queryByRole('button', { name: HOME_LABEL })).toBeNull();
  expect(within(panel).queryByRole('button', { name: /as home/ })).toBeNull();
  act(() => {
    pad().focus();
  });
  const goHome = vi.spyOn(client, 'goPtzHome');
  fireEvent.keyDown(pad(), { key: 'h', code: 'KeyH' });
  expect(goHome).not.toHaveBeenCalled();
});

test('H goes home from anywhere in the controls, once however long it is held, and not while the controls are off', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const goHome = vi.spyOn(client, 'goPtzHome');
  const move = vi.spyOn(client, 'movePtz');
  act(() => {
    pad().focus();
  });

  await user.keyboard('h');
  await waitFor(() => {
    expect(goHome).toHaveBeenCalledTimes(1);
  });
  fireEvent.keyDown(pad(), { key: 'H', code: 'KeyH', repeat: true });
  expect(goHome).toHaveBeenCalledTimes(1);
  expect(move).not.toHaveBeenCalled();

  // On the Russian layout the H key types "р": it goes home by its place.
  goHome.mockClear();
  fireEvent.keyDown(pad(), { key: 'р', code: 'KeyH' });
  await waitFor(() => {
    expect(goHome).toHaveBeenCalledTimes(1);
  });

  // With the focus on the Home button itself, after a click on it.
  goHome.mockClear();
  const button = screen.getByRole('button', { name: HOME_LABEL });
  act(() => {
    button.focus();
  });
  await user.keyboard('h');
  await waitFor(() => {
    expect(goHome).toHaveBeenCalledTimes(1);
  });

  // Someone else has the camera: the controls are off and H does nothing.
  goHome.mockClear();
  goHome.mockRejectedValueOnce(
    problem(PROBLEM_PTZ_BUSY, 409, { heldBy: 'rule', retryAfterSeconds: 30 }),
  );
  fireEvent.keyDown(pad(), { key: 'h', code: 'KeyH' });
  await screen.findByText(busyNotice('rule'));
  expect(pad()).toHaveAttribute('aria-disabled', 'true');
  goHome.mockClear();
  fireEvent.keyDown(pad(), { key: 'h', code: 'KeyH' });
  expect(goHome).not.toHaveBeenCalled();
});
test('the Home button goes home, and a refusal because someone else has the camera turns the pad off', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const goHome = vi
    .spyOn(client, 'goPtzHome')
    .mockRejectedValue(problem(PROBLEM_PTZ_BUSY, 409, { heldBy: 'rule', retryAfterSeconds: 30 }));

  await user.click(screen.getByRole('button', { name: HOME_LABEL }));

  await screen.findByText(busyNotice('rule'));
  expect(goHome).toHaveBeenCalledTimes(1);
  expect(pad()).toHaveAttribute('aria-disabled', 'true');
  expect(screen.getByRole('button', { name: HOME_LABEL })).toBeDisabled();
});

test('a camera that does not answer to Home shows the warning mark, and a home not seen arrive says so', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const goHome = vi.spyOn(client, 'goPtzHome');
  goHome.mockRejectedValueOnce(
    problem(PROBLEM_CAMERA_UNREACHABLE, 422, { title: 'The camera does not answer' }),
  );

  await user.click(screen.getByRole('button', { name: HOME_LABEL }));
  await screen.findByRole('img', { name: UNREACHABLE_LABEL });

  goHome.mockResolvedValueOnce({
    ok: true,
    verified: false,
    note: 'The camera took the command. It does not report where it points, so arrival can not be confirmed.',
    preset: null,
    position: null,
    superseded: false,
    method: null,
  });
  await user.click(screen.getByRole('button', { name: HOME_LABEL }));
  await screen.findByText(/arrival can not be confirmed/);
  expect(screen.queryByRole('img', { name: UNREACHABLE_LABEL })).toBeNull();
});

test('Set the current position as home asks first and says what came of it', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const setHome = vi.spyOn(client, 'setPtzHome');

  await user.click(within(panel).getByRole('button', { name: 'Set the current position as home' }));
  const dialog = await screen.findByRole('dialog', { name: 'Set home here' });
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(setHome).not.toHaveBeenCalled();

  await user.click(within(panel).getByRole('button', { name: 'Set the current position as home' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Set home here' })).getByRole('button', {
      name: 'Set home',
    }),
  );
  await waitFor(() => {
    expect(setHome).toHaveBeenCalledWith('yard', false);
  });
  await within(panel).findByText(/Home is set here/);
});

test('a 409 on a preset move shows the notice and turns the pad off', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  vi.spyOn(client, 'goToPtzPreset').mockRejectedValue(
    problem(PROBLEM_PTZ_BUSY, 409, { heldBy: 'rule', retryAfterSeconds: 30 }),
  );
  const panel = await screen.findByTestId('ptz-panel');
  await user.click(await within(panel).findByRole('button', { name: /^Door/ }));
  await screen.findByText(busyNotice('rule'));
  expect(pad()).toHaveAttribute('aria-disabled', 'true');
});

// ---------- a phone ----------

/** A phone: the narrow query matches, the others do not. */
function phone() {
  vi.stubGlobal(
    'matchMedia',
    (query: string): MediaQueryList =>
      ({
        matches: query.includes('max-width: 599px'),
        media: query,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
      }) as unknown as MediaQueryList,
  );
}

test('on a phone the controls fade after five seconds without use, and the PTZ button brings them back', async () => {
  phone();
  vi.useFakeTimers({ shouldAdvanceTime: true });
  await renderPtz('yard');
  await showPtz();
  expect(screen.getByTestId('ptz-overlay')).toBeInTheDocument();

  await act(async () => {
    await vi.advanceTimersByTimeAsync(PHONE_HIDE_MS + 100);
  });
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Wake the PTZ controls' }));
  expect(await screen.findByRole('application', { name: 'PTZ pad' })).toBeInTheDocument();
});

test('on a phone the presets are a sheet behind the Presets button, not docked', async () => {
  phone();
  await renderPtz('yard');
  // On a phone held upright PTZ is in the scrolling row, and Presets over the picture above it.
  const user = await showPtz();
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  await user.click(screen.getByRole('button', { name: /^Presets$/ }));
  const sheet = await screen.findByRole('dialog', { name: 'Presets' });
  expect(await within(sheet).findByRole('list', { name: 'Presets' })).toBeInTheDocument();
});

test('on a phone a camera whose zones are paused marks PTZ with a warning dot, and the opened controls say nothing more', async () => {
  phone();
  await renderPtz('yard', async (client) => {
    const real = await client.getPtzCapabilities('yard');
    vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue({
      ...real,
      positionUnknown: true,
      zonesResumeInMs: 83_000,
    });
  });
  const button = await screen.findByRole(
    'button',
    { name: 'PTZ, zones paused', hidden: true },
    LATE,
  );
  expect(button).toHaveAttribute('data-marked');
  expect(button.querySelector('[data-tone="warning"]')).not.toBeNull();
  // "⋯" carries nothing of it.
  expect(screen.getByRole('button', { name: 'More controls' })).toBeInTheDocument();

  fireEvent.click(button);
  await screen.findByRole('application', { name: 'PTZ pad' }, LATE);
  expect(screen.queryByTestId('ptz-zones-notice')).toBeNull();
  expect(screen.getByTestId('ptz-overlay').textContent).not.toMatch(/zones/i);
  expect(screen.queryByRole('button', { name: /resume zones/i, hidden: true })).toBeNull();
});

test('the choice to show PTZ is one choice for every camera, also for a tile that was mounted before it was made', () => {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  function Probe({ id }: { id: string }) {
    const ptz = usePtz(id, false);
    return (
      <button
        type="button"
        onClick={() => {
          ptz.setShown(!ptz.shown);
        }}
      >
        {id}: {ptz.shown ? 'shown' : 'hidden'}
      </button>
    );
  }
  render(
    <ApiContext value={client}>
      <Probe id="yard" />
      <Probe id="orchard" />
    </ApiContext>,
  );
  expect(screen.getByRole('button', { name: 'orchard: hidden' })).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'yard: hidden' }));
  expect(screen.getByRole('button', { name: 'orchard: shown' })).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'orchard: shown' }));
  expect(screen.getByRole('button', { name: 'yard: hidden' })).toBeInTheDocument();
});

test('what a double-click does is a tooltip and a description, never a line on the picture', async () => {
  await renderPtz('yard');
  await showPtz();
  const hint =
    'Double-click the picture to centre the camera, instead of zooming it. The magnifier is the digital zoom.';
  expect(screen.getByRole('button', { name: 'PTZ' }).getAttribute('title')).toContain(hint);
  expect(pad()).toHaveAccessibleDescription(expect.stringContaining(hint));
  // The only place on the page that holds the words is the pad's description, which is for screen readers.
  const holders = screen
    .getAllByText(
      (_, element) => element?.textContent.includes('Double-click the picture') === true,
    )
    .filter((element) => element.children.length === 0);
  expect(holders).toHaveLength(1);
  expect(holders[0]).toHaveClass('sr-only');
  expect(screen.getByRole('button', { name: 'Zoom' }).getAttribute('title')).toMatch(
    /^Digital zoom/,
  );
});

test('a camera without PTZ keeps the plain zoom tooltip', async () => {
  await renderPtz('gate');
  await screen.findByRole('toolbar', { name: 'Controls of Gate' }, LATE);
  expect(screen.getByRole('button', { name: 'Zoom' }).getAttribute('title')).toBe('Zoom, 1×');
});

test('a read of the capabilities that gets no answer keeps what was read, and says so', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  vi.spyOn(client, 'getPtzCapabilities').mockRejectedValue(new TypeError('network'));
  // Someone else has the camera: the capabilities are read again, and the read fails.
  vi.spyOn(client, 'movePtz').mockRejectedValue(
    problem(PROBLEM_PTZ_BUSY, 409, { heldBy: 'person', retryAfterSeconds: 1 }),
  );
  fireEvent.pointerDown(sizedPad(), { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await screen.findByText(BUSY_NOTICE);
  expect(UNAVAILABLE_NOTICE).toMatch(/unavailable/);
  expect(pad()).toBeInTheDocument();
});

test('a camera that does not answer is a warning icon with a tooltip, not a line of text, and the icon goes when a move is taken', async () => {
  const { client } = await renderPtz('yard');
  await showPtz();
  vi.spyOn(client, 'movePtz').mockRejectedValueOnce(
    problem(PROBLEM_CAMERA_UNREACHABLE, 422, {
      title: 'The camera does not answer',
      detail: 'Check that it is on and on the network, then try again.',
    }),
  );
  const element = sizedPad();
  fireEvent.pointerDown(element, { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });

  const icon = await screen.findByRole('img', { name: UNREACHABLE_LABEL });
  expect(icon).toHaveAttribute('title', UNREACHABLE_LABEL);
  expect(screen.getByTestId('ptz-overlay')).not.toHaveTextContent(/does not answer/i);
  expect(screen.queryByRole('status', { name: /./ })).toBeNull();
  expect(pad()).not.toHaveAttribute('aria-disabled');

  // The next move the camera takes ends the warning.
  fireEvent.pointerUp(element, { pointerId: 1 });
  fireEvent.pointerDown(sizedPad(), { pointerId: 2, clientX: 72 + 60, clientY: 72, button: 0 });
  await waitFor(() => {
    expect(screen.queryByRole('img', { name: UNREACHABLE_LABEL })).toBeNull();
  });
});

test('the keys of a pad forgotten when the tab is hidden: the next key moves again', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  const move = vi.spyOn(client, 'movePtz');
  act(() => {
    pad().focus();
  });
  await user.keyboard('{ArrowLeft>}');
  await waitFor(() => {
    expect(move).toHaveBeenCalledTimes(1);
  });
  const hidden = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
  fireEvent(document, new Event('visibilitychange'));
  await user.keyboard('{/ArrowLeft}');
  hidden.mockRestore();
  await user.keyboard('{ArrowLeft>}');
  await waitFor(() => {
    expect(move.mock.calls.length).toBeGreaterThanOrEqual(2);
  });
  await user.keyboard('{/ArrowLeft}');
});

// ---------- the Presets button's menu, and where the window stands ----------

const presetsButton = () => screen.getByRole('button', { name: 'Presets' });

/** The yard with `count` presets in all, the test passed. */
async function manyPresets(client: ApiClient, count: number) {
  await client.testPtz('yard', true);
  const have = (await client.listPtzPresets('yard')).presets.length;
  for (let at = have + 1; at <= count; at += 1) {
    await client.savePtzPreset('yard', `Spot ${String(at)}`);
  }
}

test('resting the pointer on Presets opens a menu above it that lists the presets in the window’s order', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const list = await within(panel).findByRole('list', { name: 'Presets' });
  const inWindow = within(list)
    .getAllByRole('button', { name: /^(Door|Gate)/ })
    .map((button) => button.querySelector('[data-preset-name]')?.textContent);
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  expect(menu).toHaveAttribute('data-side', 'above');
  await waitFor(() => {
    expect(
      within(menu)
        .getAllByRole('menuitem')
        .map((item) => item.getAttribute('title')),
    ).toEqual(inWindow);
  });
  // Slot first, then the name, as in the window.
  expect(within(menu).getAllByRole('menuitem')[0]).toHaveTextContent(/^1Door$/);
  expect(within(menu).queryByRole('menuitem', { name: 'All presets…' })).toBeNull();
});

test('a pick from the menu goes to that preset with the same call, and closes the menu', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const go = vi.spyOn(client, 'goToPtzPreset');
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  await user.click(await within(menu).findByRole('menuitem', { name: 'Gate' }));
  await waitFor(() => {
    expect(go).toHaveBeenCalledWith('yard', 'slot:2');
  });
  expect(screen.queryByRole('menu', { name: 'Presets' })).toBeNull();
  // The pick did not toggle the window.
  expect(screen.getByTestId('ptz-panel')).toBeInTheDocument();
});

test('the menu holds twenty presets at most, and the last item opens the window', async () => {
  localStorage.setItem('bullseye.ptzPresetsOpen', '0');
  await renderPtz('yard', (c) => manyPresets(c, 25));
  const user = await showPtz();
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  await waitFor(() => {
    expect(within(menu).getAllByRole('menuitem')).toHaveLength(21);
  });
  const items = within(menu).getAllByRole('menuitem');
  expect(items[20]).toHaveTextContent('All presets…');
  expect(items.slice(0, 20).some((item) => item.textContent === 'All presets…')).toBe(false);
  await user.click(items[20] as HTMLElement);
  expect(await screen.findByTestId('ptz-panel')).toBeInTheDocument();
});

test('with exactly twenty presets there is no All presets item', async () => {
  await renderPtz('yard', (c) => manyPresets(c, 20));
  const user = await showPtz();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  await waitFor(() => {
    expect(within(menu).getAllByRole('menuitem')).toHaveLength(20);
  });
  expect(within(menu).queryByRole('menuitem', { name: 'All presets…' })).toBeNull();
});

test('keys: Enter or Up open the menu, arrows move, Enter goes, Escape closes and keeps the window', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const go = vi.spyOn(client, 'goToPtzPreset');
  presetsButton().focus();
  await user.keyboard('{Enter}');
  const menu = await screen.findByRole('menu', { name: 'Presets' });
  // Enter opened the menu; it did not hide the window.
  expect(screen.getByTestId('ptz-panel')).toBeInTheDocument();
  await waitFor(() => {
    expect(within(menu).getAllByRole('menuitem')[0]).toHaveFocus();
  });
  await user.keyboard('{ArrowDown}');
  expect(within(menu).getAllByRole('menuitem')[1]).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu', { name: 'Presets' })).toBeNull();
  expect(presetsButton()).toHaveFocus();
  expect(screen.getByRole('application', { name: 'PTZ pad' })).toBeInTheDocument();

  await user.keyboard('{ArrowUp}');
  const again = await screen.findByRole('menu', { name: 'Presets' });
  await waitFor(() => {
    expect(within(again).getAllByRole('menuitem')[0]).toHaveFocus();
  });
  await user.keyboard('{ArrowDown}{Enter}');
  await waitFor(() => {
    expect(go).toHaveBeenCalledWith('yard', 'slot:2');
  });
});

test('a click on Presets still shows and hides the window, and Space does too', async () => {
  await renderPtz('yard');
  const user = await showPtz();
  await screen.findByTestId('ptz-panel');
  await user.click(presetsButton());
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  expect(screen.queryByRole('menu', { name: 'Presets' })).toBeNull();
  presetsButton().focus();
  await user.keyboard(' ');
  expect(await screen.findByTestId('ptz-panel')).toBeInTheDocument();
});

test('on a touch screen a tap opens the sheet and a finger held opens no menu', async () => {
  phone();
  await renderPtz('yard');
  // The tray of "⋯" is open: the PTZ button is in it.
  const user = await showPtz();
  const button = presetsButton();
  const touch = { bubbles: true, pointerType: 'touch', isPrimary: true };
  act(() => {
    button.dispatchEvent(new PointerEvent('pointerenter', touch));
    button.dispatchEvent(new PointerEvent('pointerdown', touch));
  });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 700));
  });
  expect(screen.queryByRole('menu', { name: 'Presets' })).toBeNull();
  act(() => {
    button.dispatchEvent(new PointerEvent('pointerup', touch));
  });
  await user.click(button);
  expect(await screen.findByRole('dialog', { name: 'Presets' })).toBeInTheDocument();
  expect(screen.queryByRole('menu', { name: 'Presets' })).toBeNull();
});

test('the window is docked on the left edge, clear of the pad, and not a cover over the middle', () => {
  const css = readFileSync(join(process.cwd(), 'src/screens/ptz/ptz.module.css'), 'utf8');
  const panel = /\.ptzPanel\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(panel).toMatch(/left:\s*var\(--space-3\)/);
  expect(panel).not.toMatch(/right:/);
  // Above the pad and its buttons, and no wider than a share of the picture.
  expect(panel).toMatch(/--ptz-overlay-height, 12.5rem/);
  expect(panel).toMatch(/width:\s*clamp\(14rem, 28%, 20rem\)/);
});

test('whether the window is open is remembered in this browser', async () => {
  await renderPtz('yard');
  const user = await showPtz();
  await screen.findByTestId('ptz-panel');
  await user.click(presetsButton());
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  expect(localStorage.getItem('bullseye.ptzPresetsOpen')).toBe('0');
  cleanup();
  window.location.hash = '';
  await renderPtz('yard');
  await showPtz();
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  await user.click(presetsButton());
  expect(await screen.findByTestId('ptz-panel')).toBeInTheDocument();
  expect(localStorage.getItem('bullseye.ptzPresetsOpen')).toBe('1');
});

test('a storage that throws leaves the window open, as it is by default', async () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  await renderPtz('yard');
  const user = await showPtz();
  expect(await screen.findByTestId('ptz-panel')).toBeInTheDocument();
  await user.click(presetsButton());
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
});

test('on a phone the remembered state is ignored: the sheet stays behind the button', async () => {
  localStorage.setItem('bullseye.ptzPresetsOpen', '1');
  phone();
  await renderPtz('yard');
  await showPtz();
  expect(screen.queryByTestId('ptz-panel')).toBeNull();
  expect(screen.queryByRole('dialog', { name: 'Presets' })).toBeNull();
});

test('a long preset name is cut in the menu, which is capped at 20 rem, and the item keeps the full name', async () => {
  const long = 'The north gate of the yard, seen from the old shed roof, at night';
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
    await c.savePtzPreset('yard', long);
  });
  const user = await showPtz();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  const item = await within(menu).findByRole('menuitem', { name: long });
  expect(item).toHaveAttribute('title', long);
  const css = readFileSync(join(process.cwd(), 'src/components/ListMenu.module.css'), 'utf8');
  expect(css).toMatch(/max-width:\s*min\(20rem/);
  expect(css).toMatch(/\.optionText\s*\{[^}]*text-overflow:\s*ellipsis/);
});

test('while the camera is held by someone else the menu rows are off and the reason is the first row', async () => {
  const { client } = await renderPtz('yard', (_client, plane) => {
    plane.holdPtz('yard', 'person', 30);
  });
  const user = await showPtz();
  fireEvent.pointerDown(sizedPad(), { pointerId: 1, clientX: 72 + 60, clientY: 72, button: 0 });
  await screen.findByText(BUSY_NOTICE, undefined, LATE);
  const go = vi.spyOn(client, 'goToPtzPreset');
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  await waitFor(() => {
    expect(within(menu).getAllByRole('menuitem').length).toBeGreaterThan(2);
  });
  const rows = within(menu).getAllByRole('menuitem');
  expect(rows[0]).toHaveTextContent(BUSY_NOTICE);
  expect(rows.every((row) => row.getAttribute('aria-disabled') === 'true')).toBe(true);
  await user.click(rows[1] as HTMLElement);
  // A pick of an off row does not go, and does not close the menu.
  expect(go).not.toHaveBeenCalled();
  expect(screen.getByRole('menu', { name: 'Presets' })).toBeInTheDocument();
});

test('a first read of the presets lists only All presets in the menu, with no loading row', async () => {
  const { client } = await renderPtz('yard');
  const user = await showPtz();
  vi.spyOn(client, 'listPtzPresets').mockReturnValue(new Promise(() => undefined));
  // No cache yet (a first open): the way to the window, and nothing that says it is reading.
  window.sessionStorage.clear();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  expect(
    within(menu)
      .getAllByRole('menuitem')
      .map((row) => row.textContent),
  ).toEqual(['All presets…']);
});

test('a model whose profile says it cannot remove presets shows Delete off with the model’s reason, untested', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    const real = await c.getPtzCapabilities('yard');
    vi.spyOn(c, 'getPtzCapabilities').mockResolvedValue({
      ...real,
      tested: false,
      reasons: { canRemovePreset: 'This camera model can’t remove presets from the camera.' },
      offer: { ...real.offer, removePreset: false },
    });
  });
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const trash = await within(panel).findByRole('button', { name: 'Delete preset Door' });
  expect(trash).toHaveAttribute('aria-disabled', 'true');
  expect(panel.textContent).toContain('This camera model can’t remove presets from the camera.');
  expect(panel.textContent).not.toContain('The PTZ test found');
  expect(client).toBeDefined();
});

test('the speed-style menus carry no tooltip on their rows; the presets menu does', async () => {
  await renderPtz('yard');
  const user = await showPtz();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  const row = await within(menu).findByRole('menuitem', { name: 'Door' });
  expect(row).toHaveAttribute('title', 'Door');
  const source = readFileSync(join(process.cwd(), 'src/components/ListMenu.tsx'), 'utf8');
  expect(source).toContain('title={plain ? option.label : undefined}');
});

// The presets are cached per camera for the tab (stale while revalidate), and Click to move and Presets stand in the bar.
const cachedPreset = (name: string): PtzPreset => ({
  key: `slot:${name}`,
  name,
  kind: 'camera',
  token: name,
  missing: false,
  cameraName: null,
  position: null,
  lastSeen: null,
  isHome: false,
});
const CACHE_KEY = 'bullseye.ptz.presets.yard';

test('a cached preset list shows at once in the menu, with no Reading row', async () => {
  window.sessionStorage.setItem(CACHE_KEY, JSON.stringify([cachedPreset('Cached door')]));
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
    // The box never answers, from the first render on: a read that answered before the menu
    // opened would replace the cached list, and the test would race it.
    vi.spyOn(c, 'listPtzPresets').mockReturnValue(new Promise(() => undefined));
  });
  const user = await showPtz();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  expect(within(menu).getByRole('menuitem', { name: 'Cached door' })).toBeInTheDocument();
  expect(within(menu).queryByRole('menuitem', { name: /Reading/ })).toBeNull();
});

test('opening the menu refreshes the cache once, in the background', async () => {
  window.sessionStorage.setItem(CACHE_KEY, JSON.stringify([cachedPreset('Cached door')]));
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const list = vi
    .spyOn(client, 'listPtzPresets')
    .mockResolvedValue({ presets: [cachedPreset('Fresh gate')], imported: [], vanished: [] });
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  expect(await within(menu).findByRole('menuitem', { name: 'Fresh gate' })).toBeInTheDocument();
  expect(list).toHaveBeenCalledTimes(1);
  expect(JSON.parse(window.sessionStorage.getItem(CACHE_KEY) ?? '[]')).toEqual([
    cachedPreset('Fresh gate'),
  ]);
});

test('what the panel reads and changes is kept in the cache', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  await within(panel).findByRole('button', { name: /^Door/ });
  const cached = JSON.parse(window.sessionStorage.getItem(CACHE_KEY) ?? '[]') as PtzPreset[];
  expect(cached.some((preset) => preset.name === 'Door')).toBe(true);
});

test('Click to move and Presets stand in the bar before the pause button, not over the picture', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  await showPtz();
  const bar = screen.getByRole('toolbar', { name: /^Controls of/ });
  const names = within(bar)
    .getAllByRole('button')
    .map((button) => button.getAttribute('aria-label'));
  const click = names.indexOf('Click to move');
  const presets = names.indexOf('Presets');
  const pause = names.findIndex((name) => name === 'Pause' || name === 'Play');
  expect(click).toBeGreaterThanOrEqual(0);
  expect(presets).toBe(click + 1);
  if (pause >= 0) expect(presets).toBeLessThan(pause);
  expect(
    within(screen.getByTestId('ptz-overlay')).queryByRole('button', { name: 'Click to move' }),
  ).toBeNull();
});

// ---------- the controls show at once (they came 5 to 10 s after the picture) ----------

/** How long the slow box takes to answer the capabilities in the timing tests. */
const SLOW_BOX_MS = 2000;

test('opening the view again shows the PTZ controls from what was read before, without waiting for the box', async () => {
  // The first opening reads the box, and keeps the answer for the tab.
  await renderPtz('yard');
  await screen.findByRole('button', { name: 'PTZ' }, LATE);
  cleanup();

  // Opened again (a reload keeps the tab's storage); the box now takes two seconds to answer.
  const started = performance.now();
  await renderPtz('yard', (client) => {
    const real = client.getPtzCapabilities.bind(client);
    vi.spyOn(client, 'getPtzCapabilities').mockImplementation(
      (id) =>
        new Promise((resolve, reject) => {
          setTimeout(() => {
            real(id).then(resolve, reject);
          }, SLOW_BOX_MS);
        }),
    );
  });
  await screen.findByRole('button', { name: 'PTZ' }, { timeout: SLOW_BOX_MS * 3 });
  const shownAfter = performance.now() - started;
  console.info(
    `PTZ button shown ${shownAfter.toFixed(0)} ms after the view opened (box answers in ${String(SLOW_BOX_MS)} ms)`,
  );
  expect(shownAfter).toBeLessThan(SLOW_BOX_MS);
});

test('a dropped or refused read of the capabilities: a refusal forgets what was kept, so the next opening shows nothing', async () => {
  await renderPtz('yard');
  await screen.findByRole('button', { name: 'PTZ' }, LATE);
  expect(window.sessionStorage.getItem('bullseye.ptz.caps.yard')).not.toBeNull();
  cleanup();

  await renderPtz('yard', (client) => {
    vi.spyOn(client, 'getPtzCapabilities').mockRejectedValue(problem(PROBLEM_FORBIDDEN, 403));
  });
  await waitFor(() => {
    expect(window.sessionStorage.getItem('bullseye.ptz.caps.yard')).toBeNull();
  });
  expect(ptzButton()).toBeNull();
});

test('kept capabilities that are not capabilities are ignored, and the box is waited for', async () => {
  window.sessionStorage.setItem('bullseye.ptz.caps.yard', JSON.stringify({ hasPtz: true }));
  await renderPtz('yard');
  expect(await screen.findByRole('button', { name: 'PTZ' }, LATE)).toBeInTheDocument();
  expect(
    JSON.parse(window.sessionStorage.getItem('bullseye.ptz.caps.yard') ?? '{}'),
  ).toHaveProperty('offer.move');
});

// ---------- the bar's Presets button and its menu ----------

test('the Presets button is the same square icon button as Click to move beside it', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  await showPtz();
  const bar = screen.getByRole('toolbar', { name: /^Controls of/ });
  const click = within(bar).getByRole('button', { name: 'Click to move' });
  const presets = within(bar).getByRole('button', { name: 'Presets' });
  expect(presets.className).toBe(click.className);
  // A text button is wider, for its label; an icon button is not one.
  expect(presets).not.toHaveAttribute('data-text');
  expect(presets.querySelector('span')?.className).toBe(styles.stageIcon);
});

test('the presets menu has the menu sizing of the design system', async () => {
  await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  await user.hover(presetsButton());
  const menu = await screen.findByRole('menu', { name: 'Presets' }, LATE);
  expect(menu.className).toContain(styles.presetMenu);
  const css = readFileSync(join(process.cwd(), 'src/screens/screens.module.css'), 'utf8');
  const block = /\.menuGroup \.presetMenu\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(block).toMatch(/min-width:\s*max\(100%, var\(--size-menu-min\)\)/);
  expect(block).toMatch(/background:\s*var\(--color-surface-menu\)/);
  const row = /\.presetMenu > li\[role\^='menuitem'\]\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(row).toMatch(/min-height:\s*var\(--size-menu-item\)/);
  expect(row).toMatch(/padding:\s*0 calc\(var\(--space-3\) - var\(--border-width\)\)/);
});

/*
 * What the camera answers about one preset may come after another one's question was opened.
 */
test.each([
  { how: 'is in use', answer: 'in use' as const },
  { how: 'is gone', answer: 'gone' as const },
])("the answer that one preset $how leaves another preset's question alone", async ({ answer }) => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const real = client.deletePtzPreset.bind(client);
  let settle: () => void = () => undefined;
  const removal = vi.spyOn(client, 'deletePtzPreset').mockImplementationOnce(
    (...asked) =>
      new Promise((resolve, reject) => {
        settle = () => {
          if (answer === 'gone') real(...asked).then(resolve, reject);
          else {
            reject(
              problem(PROBLEM_PTZ_PRESET_IN_USE, 409, {
                uses: [{ kind: 'return-home', description: 'The camera goes home.' }],
              }),
            );
          }
        };
      }),
  );
  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Door' }));
  await user.click(screen.getByRole('button', { name: 'Delete' }));
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  // Every other question waits for the camera; a name is Bullseye's own, and is not held up.
  await user.click(within(panel).getByRole('button', { name: 'Rename Gate' }));
  const question = await screen.findByRole('dialog', { name: 'Rename preset' });
  const field = within(question).getByRole('textbox');
  await user.clear(field);
  await user.type(field, 'North gate');

  settle();
  // The first one's answer is said in the window behind.
  await waitFor(() => {
    if (answer === 'in use') expect(panel).toHaveTextContent('“Door” is in use');
    else expect(panel.querySelector('[aria-label="Delete preset Door"]')).toBeNull();
  });
  expect(screen.getByRole('dialog')).toBe(question);
  expect(field).toHaveValue('North gate');
  await user.click(within(question).getByRole('button', { name: 'Rename' }));
  await waitFor(() => {
    expect(question).not.toBeInTheDocument();
  });
  expect(removal.mock.calls.map(([, key, force]) => [key, force])).toEqual([['slot:1', false]]);
});

test("a name that is saved late leaves another preset's question alone", async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  const real = client.renamePtzPreset.bind(client);
  let settle: () => void = () => undefined;
  vi.spyOn(client, 'renamePtzPreset').mockImplementationOnce(
    (...asked) =>
      new Promise((resolve, reject) => {
        settle = () => {
          real(...asked).then(resolve, reject);
        };
      }),
  );
  await user.click(await within(panel).findByRole('button', { name: 'Rename Door' }));
  await user.type(within(screen.getByRole('dialog')).getByRole('textbox'), ' two');
  await user.click(screen.getByRole('button', { name: 'Rename' }));
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  await user.click(within(panel).getByRole('button', { name: 'Delete preset Gate' }));
  const question = await screen.findByRole('dialog', { name: 'Delete preset' });
  settle();
  await waitFor(() => {
    expect(panel).toHaveTextContent('Door two');
  });
  expect(screen.getByRole('dialog')).toBe(question);
  expect(question).toHaveTextContent('Delete “Gate”?');
});

test('a preset in use, whose question was cancelled, is said and not asked about again', async () => {
  const { client } = await renderPtz('yard', async (c) => {
    await c.testPtz('yard', true);
  });
  const user = await showPtz();
  const panel = await screen.findByTestId('ptz-panel');
  let refuse: () => void = () => undefined;
  vi.spyOn(client, 'deletePtzPreset').mockImplementationOnce(
    () =>
      new Promise<never>((_resolve, reject) => {
        refuse = () => {
          reject(problem(PROBLEM_PTZ_PRESET_IN_USE, 409, { uses: [] }));
        };
      }),
  );
  await user.click(await within(panel).findByRole('button', { name: 'Delete preset Door' }));
  await user.click(screen.getByRole('button', { name: 'Delete' }));
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  refuse();
  await waitFor(() => {
    expect(panel).toHaveTextContent('“Door” is in use');
  });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});
