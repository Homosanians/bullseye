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
import { PROBLEM_CAMERA_UNREACHABLE, type PtzCapabilities, type PtzOffer } from '../api/types';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live, liveHref } from './Live';
import { RAMP_START } from './ptz/ptzHold';
import { UNREACHABLE_LABEL } from './ptz/ptzText';
import { BUSY_NOTICE } from './ptz/usePtz';

/*
 * The button pad and "Controls go the wrong way?", in the one-camera view on the mocked box. The mocked Yard
 * moves continuously and takes relative steps; a test shapes what it offers.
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
});

vi.setConfig({ testTimeout: 15_000 });
const LATE = { timeout: 5000 };

// A button or a key starts slow (`RAMP_START` of its speed): a tap is a small step.
function startsAt(value: number | undefined, speed: number): boolean {
  return value !== undefined && Math.abs(value - speed * RAMP_START) < 1e-9;
}

interface Rendered {
  client: ApiClient;
  box: MockControlPlane;
}

async function renderYard(
  shape: (client: ApiClient, box: MockControlPlane) => void | Promise<void> = () => undefined,
): Promise<Rendered> {
  window.location.hash = liveHref('yard');
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: twoCameras(box.fetch) });
  await shape(client, box);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={fakeSockets().create}>
        <FetchBytesContext
          value={() => Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))}
        >
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  await screen.findByRole('heading', { level: 2 }, LATE);
  return { client, box };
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
    nudge: true,
    ...on,
  };
}

async function capsWith(client: ApiClient, on: Partial<PtzOffer>) {
  const real = await client.getPtzCapabilities('yard');
  const caps: PtzCapabilities = {
    ...real,
    offer: offer(on),
    home: { supported: on.goHome === true, settable: on.setHome === true },
  };
  vi.spyOn(client, 'getPtzCapabilities').mockResolvedValue(caps);
}

/** The camera's own choice of pad, and the speed of its buttons, set before the view opens. */
const withPad = (values: Record<string, string | number>) => async (client: ApiClient) => {
  await client.updateCameraSettings('yard', { values });
};

const buttonPad = () => screen.getByRole('group', { name: 'PTZ buttons' });
const dirButton = (name: string) => within(buttonPad()).getByRole('button', { name });

async function showButtons() {
  const user = userEvent.setup();
  const button = await screen.findByRole('button', { name: 'PTZ' }, LATE);
  if (button.getAttribute('aria-pressed') !== 'true') await user.click(button);
  await screen.findByRole('group', { name: 'PTZ buttons' }, LATE);
  return user;
}

async function showJoystick() {
  const user = userEvent.setup();
  const button = await screen.findByRole('button', { name: 'PTZ' }, LATE);
  if (button.getAttribute('aria-pressed') !== 'true') await user.click(button);
  await screen.findByRole('application', { name: 'PTZ pad' }, LATE);
  return user;
}

// ---------- which pad ----------

test('the pad is the joystick unless the camera is set to buttons, and the buttons take its place', async () => {
  await renderYard();
  await showJoystick();
  expect(screen.queryByRole('group', { name: 'PTZ buttons' })).toBeNull();
  cleanup();

  await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
  for (const name of ['Move up', 'Move down', 'Move left', 'Move right']) {
    expect(dirButton(name)).toBeInTheDocument();
  }
});

test('a global choice of buttons applies to a camera that has none of its own, and the camera can choose again', async () => {
  await renderYard(async (client) => {
    await client.updateSettings({ values: { 'ptz.pad': 'buttons' } });
  });
  await showButtons();
  cleanup();

  await renderYard(async (client) => {
    await client.updateSettings({ values: { 'ptz.pad': 'buttons' } });
    await client.updateCameraSettings('yard', { values: { 'ptz.pad': 'joystick' } });
  });
  await showJoystick();
  expect(screen.queryByRole('group', { name: 'PTZ buttons' })).toBeNull();
});

test('a camera that takes steps only gets the buttons whatever was chosen', async () => {
  await renderYard((client) => capsWith(client, { move: false, nudge: true }));
  await showButtons();
  expect(screen.queryByRole('application', { name: 'PTZ pad' })).toBeNull();
  expect(dirButton('Move up')).toBeInTheDocument();
});

test('a camera that takes neither a move nor a step has no pad', async () => {
  await renderYard((client) => capsWith(client, { move: false, nudge: false }));
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByRole('button', { name: 'PTZ' })).toBeNull();
});

test('the buttons are at least 44 px, in the stylesheet', () => {
  const css = readFileSync(join(__dirname, 'ptz', 'ptz.module.css'), 'utf8');
  // A pad cell is a finger's target: the touch-target token, which the tokens make 44 px.
  expect(css).toMatch(/--cell:\s*max\(var\(--size-touch-target\),/);
  const tokens = readFileSync(join(__dirname, '..', 'styles', 'tokens.css'), 'utf8');
  const touch = /--size-touch-target:\s*(\d+)px/.exec(tokens)?.[1];
  expect(Number(touch)).toBeGreaterThanOrEqual(44);
  expect(css).toMatch(/\.ptzDir\s*\{[^}]*width:\s*var\(--cell\)/);
  expect(css).toMatch(/\.ptzDir\s*\{[^}]*height:\s*var\(--cell\)/);
});

// ---------- tap, hold and the ways out ----------

test('a tap on a button is one move, sent as the button goes down, and one Stop: never a step', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const up = dirButton('Move up');

  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  // At once, not on the release nor after a wait to tell a tap from a hold; a button starts slow, so a tap is a small step.
  expect(move).toHaveBeenCalledTimes(1);
  expect(move.mock.calls[0]?.[1]).toMatchObject({ pan: 0, zoom: 0 });
  expect(move.mock.calls[0]?.[1].tilt).toBeCloseTo(0.5 * RAMP_START);
  fireEvent.pointerUp(up, { pointerId: 1 });

  // A press shorter than the shortest move still makes it: the Stop follows it, as a let-go.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
  expect(stop).toHaveBeenCalledWith('yard', true);
  expect(move).toHaveBeenCalledTimes(1);
  expect(nudge).not.toHaveBeenCalled();
});

test('a press held moves the camera at the speed set for it, and letting go sends a Stop', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons', 'ptz.button_speed': 0.8 }));
  await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const left = dirButton('Move left');

  fireEvent.pointerDown(left, { pointerId: 1, button: 0 });
  expect(move).toHaveBeenCalledTimes(1);
  // It starts slow, at a share of the speed set.
  expect(move.mock.calls[0]?.[1]).toMatchObject({ tilt: 0, zoom: 0, timeoutMs: 1000 });
  expect(move.mock.calls[0]?.[1].pan).toBeCloseTo(-0.8 * RAMP_START);
  // Held: the move is resent at the speed set, and no Stop comes before the release.
  await waitFor(() => {
    expect(move.mock.calls.slice(1).some((call) => call[1].pan === -0.8)).toBe(true);
  }, LATE);
  expect(stop).not.toHaveBeenCalled();
  fireEvent.pointerUp(left, { pointerId: 1 });

  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
  expect(nudge).not.toHaveBeenCalled();
});

test('two buttons held together move the camera both ways, and the Stop comes when both are up', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const up = dirButton('Move up');
  const right = dirButton('Move right');

  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  fireEvent.pointerDown(right, { pointerId: 2, button: 0 });
  await waitFor(() => {
    expect(move.mock.calls.some((call) => call[1].pan === 0.5 && call[1].tilt === 0.5)).toBe(true);
  }, LATE);
  fireEvent.pointerUp(up, { pointerId: 1 });
  expect(stop).not.toHaveBeenCalled();
  fireEvent.pointerUp(right, { pointerId: 2 });
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
});

/** Every way a held button can end sends a Stop. */
const WAYS_OUT: [string, (element: HTMLElement) => void][] = [
  ['the pointer is cancelled', (el) => fireEvent.pointerCancel(el, { pointerId: 1 })],
  ['the pointer capture is lost', (el) => fireEvent.lostPointerCapture(el, { pointerId: 1 })],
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

test.each(WAYS_OUT)('a Stop is sent when %s while a button is held', async (_name, leave) => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const down = dirButton('Move down');
  fireEvent.pointerDown(down, { pointerId: 1, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  }, LATE);

  leave(down);

  expect(stop).toHaveBeenCalledTimes(1);
});

test('a Stop is sent when the view closes while a button is held', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  fireEvent.pointerDown(dirButton('Move right'), { pointerId: 1, button: 0 });
  await waitFor(() => {
    expect(move).toHaveBeenCalled();
  }, LATE);
  cleanup();
  expect(stop).toHaveBeenCalledTimes(1);
});

test('a press that is cancelled at once has sent its move and stops the camera at once, with no step', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const up = dirButton('Move up');
  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  fireEvent.pointerCancel(up, { pointerId: 1 });
  expect(move).toHaveBeenCalledTimes(1);
  // Not a let-go: the Stop goes now, not after the shortest move.
  expect(stop).toHaveBeenCalledTimes(1);
  expect(stop.mock.calls[0]?.[1]).not.toBe(true);
  await new Promise((resolve) => setTimeout(resolve, 400));
  expect(nudge).not.toHaveBeenCalled();
  expect(move).toHaveBeenCalledTimes(1);
  expect(stop).toHaveBeenCalledTimes(1);
});

test('the arrow keys press the buttons while the pad has the focus, and plus and minus the lens: a move from the key going down, a Stop when it comes up', async () => {
  const { client } = await renderYard(async (api) => {
    await withPad({ 'ptz.pad': 'buttons' })(api);
    await capsWith(api, { zoom: true });
  });
  const user = await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  act(() => {
    buttonPad().focus();
  });

  await user.keyboard('{ArrowRight>}');
  expect(move.mock.calls.some((call) => startsAt(call[1].pan, 0.5) && call[1].tilt === 0)).toBe(
    true,
  );
  expect(stop).not.toHaveBeenCalled();
  await user.keyboard('{/ArrowRight}');
  // A press shorter than the shortest move still makes it: the Stop follows it.
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);

  await user.keyboard('{ArrowUp>}');
  // Pressed right after that Stop, the move may wait for the least gap between two (`MIN_GAP_MS`).
  await waitFor(() => {
    expect(move.mock.calls.some((call) => startsAt(call[1].tilt, 0.5) && call[1].pan === 0)).toBe(
      true,
    );
  }, LATE);
  await user.keyboard('{/ArrowUp}');
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(2);
  }, LATE);

  await user.keyboard('{+}');
  await waitFor(() => {
    expect(move.mock.calls.some((call) => startsAt(call[1].zoom, 0.5))).toBe(true);
  }, LATE);
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(3);
  }, LATE);
  await user.keyboard('{-}');
  await waitFor(() => {
    expect(move.mock.calls.some((call) => startsAt(call[1].zoom, -0.5))).toBe(true);
  }, LATE);
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(4);
  }, LATE);
  expect(nudge).not.toHaveBeenCalled();
});

test('the zoom buttons of the pad move the lens from the press to the release', async () => {
  const { client } = await renderYard(async (api) => {
    await withPad({ 'ptz.pad': 'buttons' })(api);
    await capsWith(api, { zoom: true });
  });
  await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const zoomIn = within(screen.getByRole('group', { name: 'Optical zoom' })).getByRole('button', {
    name: 'Optical zoom in',
  });

  fireEvent.pointerDown(zoomIn, { pointerId: 1, button: 0 });
  expect(move.mock.calls.some((call) => startsAt(call[1].zoom, 0.5))).toBe(true);
  fireEvent.pointerUp(zoomIn, { pointerId: 1 });
  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
  expect(nudge).not.toHaveBeenCalled();
});

test('a camera that takes steps only is nudged as the button goes down, and the release sends nothing', async () => {
  const { client } = await renderYard(async (api) => {
    await withPad({ 'ptz.pad': 'buttons' })(api);
    await capsWith(api, { move: false, nudge: true });
  });
  await showButtons();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const up = dirButton('Move up');
  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  expect(nudge).toHaveBeenCalledWith('yard', { pan: 0, tilt: 1, zoom: 0 });
  fireEvent.pointerUp(up, { pointerId: 1 });
  await new Promise((resolve) => setTimeout(resolve, 100));
  expect(nudge).toHaveBeenCalledTimes(1);
  expect(move).not.toHaveBeenCalled();
  expect(stop).not.toHaveBeenCalled();
});

test('a camera someone else holds turns the buttons off', async () => {
  await renderYard(async (client, box) => {
    await withPad({ 'ptz.pad': 'buttons' })(client);
    box.holdPtz('yard', 'person', 30);
  });
  await showButtons();
  const up = dirButton('Move up');
  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  fireEvent.pointerUp(up, { pointerId: 1 });
  await waitFor(() => {
    expect(screen.getByTestId('ptz-overlay')).toHaveTextContent(BUSY_NOTICE);
  }, LATE);
  await waitFor(() => {
    expect(dirButton('Move up')).toBeDisabled();
  });
});

test('a press whose move fails because the camera does not answer shows the warning icon', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  vi.spyOn(client, 'movePtz').mockRejectedValue(
    new ApiError({ type: PROBLEM_CAMERA_UNREACHABLE, title: 'Nope', status: 422 }),
  );
  const up = dirButton('Move up');
  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  await screen.findByRole('img', { name: UNREACHABLE_LABEL });
  fireEvent.pointerUp(up, { pointerId: 1 });
});

test('Tab stops once on the pad: the six buttons are not tab stops', async () => {
  await renderYard(async (api) => {
    await withPad({ 'ptz.pad': 'buttons' })(api);
    await capsWith(api, { zoom: true });
  });
  await showButtons();
  expect(buttonPad()).toHaveAttribute('tabindex', '0');
  for (const button of within(buttonPad()).getAllByRole('button')) {
    expect(button).toHaveAttribute('tabindex', '-1');
  }
});

test('a held button ends when the pointer leaves it, as letting go does', async () => {
  const { client } = await renderYard(withPad({ 'ptz.pad': 'buttons' }));
  await showButtons();
  const move = vi.spyOn(client, 'movePtz');
  const stop = vi.spyOn(client, 'stopPtz');
  const up = dirButton('Move up');
  fireEvent.pointerDown(up, { pointerId: 1, button: 0 });
  expect(move).toHaveBeenCalledTimes(1);

  fireEvent.pointerLeave(up, { pointerId: 1 });

  await waitFor(() => {
    expect(stop).toHaveBeenCalledTimes(1);
  }, LATE);
  expect(stop).toHaveBeenCalledWith('yard', true);
  // The pointer coming up afterwards, elsewhere, sends nothing more.
  fireEvent.pointerUp(up, { pointerId: 1 });
  await new Promise((resolve) => setTimeout(resolve, 500));
  expect(stop).toHaveBeenCalledTimes(1);
});

// ---------- "Controls go the wrong way?" ----------

async function openDirections() {
  const panel = await screen.findByTestId('ptz-panel');
  const user = userEvent.setup();
  await user.click(within(panel).getByRole('button', { name: 'Controls go the wrong way?' }));
  return { panel, user };
}

test('the switches save the camera’s axis settings at once, and a switch it has set can go back to the global value', async () => {
  const { client } = await renderYard((api) => capsWith(api, { presets: true }));
  await showJoystick();
  const { panel, user } = await openDirections();

  await user.click(within(panel).getByRole('switch', { name: 'Swap up/down with left/right' }));
  await waitFor(async () => {
    const own = (await client.getCameraSettings('yard')).values.find(
      (entry) => entry.path === 'ptz.swap_axes',
    );
    expect(own).toMatchObject({ value: true, source: 'camera' });
  });
  expect(within(panel).getByRole('switch', { name: 'Swap up/down with left/right' })).toBeChecked();
  expect(within(panel).getByRole('switch', { name: 'Invert up and down' })).not.toBeChecked();

  await user.click(
    within(panel).getByRole('button', {
      name: 'Use the global value for Swap up/down with left/right',
    }),
  );
  await waitFor(async () => {
    const back = (await client.getCameraSettings('yard')).values.find(
      (entry) => entry.path === 'ptz.swap_axes',
    );
    expect(back).toMatchObject({ value: false, source: 'default' });
  });
});

test('the live test presses Up and Right and says which switch fits what was seen', async () => {
  const { client } = await renderYard((api) => capsWith(api, { presets: true }));
  await showJoystick();
  const nudge = vi.spyOn(client, 'nudgePtz');
  const { panel, user } = await openDirections();

  await user.click(within(panel).getByRole('button', { name: 'Test: press Up' }));
  await waitFor(() => {
    expect(nudge).toHaveBeenLastCalledWith('yard', { tilt: 1 });
  });
  // Only the hint for the button pressed.
  const hint = await within(panel).findByText(/Did the camera go up\?/);
  expect(hint).toHaveTextContent('Invert up and down');
  expect(hint).not.toHaveTextContent('Invert left and right');
  await user.click(within(panel).getByRole('button', { name: 'Test: press Right' }));
  await waitFor(() => {
    expect(nudge).toHaveBeenLastCalledWith('yard', { pan: 1 });
  });
});

test('the box applies the axis settings: the camera is told what the settings make of a press, not what was pressed', async () => {
  const { client, box } = await renderYard((api) => capsWith(api, { presets: true }));
  await showJoystick();
  const { panel, user } = await openDirections();
  await user.click(within(panel).getByRole('switch', { name: 'Swap up/down with left/right' }));
  await user.click(within(panel).getByRole('switch', { name: 'Invert up and down' }));
  await waitFor(async () => {
    const values = (await client.getCameraSettings('yard')).values;
    expect(values.find((entry) => entry.path === 'ptz.invert_tilt')?.value).toBe(true);
  });

  await user.click(within(panel).getByRole('button', { name: 'Test: press Up' }));

  await waitFor(() => {
    // Up is asked for; with "up and down trade places" it is down, and with the swap it goes in the pan channel.
    expect(box.ptzTold('yard')).toEqual([{ pan: -1, tilt: 0, zoom: 0, kind: 'nudge' }]);
  });
});
