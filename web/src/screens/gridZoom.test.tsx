import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState, useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveGridContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { ConnectionSlots } from '../video/liveGrid';
import { LivePlayer } from '../video/livePlayer';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import { LiveTile } from './LiveTile';

/*
 * Digital zoom of a tile in the grid. The geometry and the one-camera view's behaviour
 * are in video/zoom.test.ts and zoomView.test.tsx; here it is what is different in the grid:
 * only Ctrl+wheel and a pinch zoom, a drag pans without opening the tile, each tile has its own
 * view, and the view goes with the tile into the large view. jsdom lays nothing out, so a
 * tile's picture region is given an 800 × 450 box.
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
  window.location.hash = '#/live';
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

vi.setConfig({ testTimeout: 10_000 });
const LATE = { timeout: 5000 };
const BOX = { width: 800, height: 450 };

async function renderGrid() {
  const client = createApiClient({ fetch: twoCameras(createMockControlPlane().fetch) });
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext
          value={() => Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))}
        >
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  await screen.findByRole('button', { name: 'Show Gate large' }, LATE);
  await screen.findByRole('button', { name: 'Show Yard large' }, LATE);
  await act(async () => {
    await Promise.resolve();
  });
  return sockets;
}

/** The picture region of a tile, with a box the size of a 16:9 screen. */
function region(name: string): HTMLElement {
  const figure = screen.getByRole('figure', { name });
  const found = figure.querySelector<HTMLElement>('[data-zoomable]');
  if (!found) throw new Error(`${name} has no zoomable picture`);
  found.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  return found;
}

const transform = (name: string) => (region(name).firstElementChild as HTMLElement).style.transform;
const scaleOf = (name: string) => Number(/scale\(([\d.]+)\)/.exec(transform(name))?.[1] ?? 1);
const openButton = (name: string) => screen.getByRole('button', { name: `Show ${name} large` });

/** Ctrl+wheel (a trackpad pinch is the same) over a tile: returns whether the page's own zoom was prevented. */
function ctrlWheel(name: string, deltaY = -500, ctrlKey = true): boolean {
  return !fireEvent.wheel(openButton(name), { deltaY, ctrlKey, clientX: 400, clientY: 225 });
}

test('Ctrl+wheel zooms the tile under the pointer and nothing else, and a plain wheel still scrolls the page', () => {
  return renderGrid().then(() => {
    region('Gate');
    region('Yard');

    // The plain wheel is the page's, at 1× and zoomed alike.
    expect(ctrlWheel('Gate', -500, false)).toBe(false);
    expect(transform('Gate')).toBe('');

    expect(ctrlWheel('Gate')).toBe(true);
    expect(scaleOf('Gate')).toBeGreaterThan(2);
    expect(transform('Yard')).toBe('');

    expect(ctrlWheel('Gate', -500, false)).toBe(false);
    const zoomed = transform('Gate');
    expect(ctrlWheel('Gate', -500, false)).toBe(false);
    expect(transform('Gate')).toBe(zoomed);
  });
});

test('each tile keeps its own zoom, with a badge and a reset', async () => {
  const user = userEvent.setup();
  await renderGrid();
  region('Gate');
  region('Yard');

  ctrlWheel('Gate', -30);
  ctrlWheel('Yard', -60);
  ctrlWheel('Yard', -60);
  expect(scaleOf('Yard')).toBeGreaterThan(scaleOf('Gate') + 0.5);

  const gate = screen.getByRole('figure', { name: 'Gate' });
  const badge = within(gate).getByTestId('zoom-badge');
  expect(badge).toHaveTextContent(/^1.3×/);
  expect(
    within(screen.getByRole('figure', { name: 'Yard' })).getByTestId('zoom-badge'),
  ).toBeVisible();

  await user.click(within(badge).getByRole('button', { name: 'Reset zoom of Gate' }));
  expect(transform('Gate')).toBe('');
  expect(within(gate).queryByTestId('zoom-badge')).not.toBeInTheDocument();
  // Yard is still zoomed, and Gate's reset did not open it.
  expect(scaleOf('Yard')).toBeGreaterThan(1);
  expect(window.location.hash).toBe('#/live');
});

test('a drag pans a zoomed tile without opening it, and a click opens it', async () => {
  await renderGrid();
  region('Gate');
  const button = openButton('Gate');
  const drag = (from: number, to: number) => {
    fireEvent.pointerDown(button, {
      pointerId: 1,
      pointerType: 'mouse',
      button: 0,
      clientX: from,
      clientY: 200,
    });
    fireEvent.pointerMove(button, {
      pointerId: 1,
      pointerType: 'mouse',
      clientX: to,
      clientY: 200,
    });
    fireEvent.pointerUp(button, { pointerId: 1, pointerType: 'mouse', clientX: to, clientY: 200 });
    fireEvent.click(button);
  };

  // At 1× nothing pans, and the click is the tile's own.
  drag(300, 200);
  expect(window.location.hash).toBe('#/live/gate');
  act(() => {
    window.location.hash = '#/live';
  });
  await screen.findByRole('button', { name: 'Show Gate large' }, LATE);
  region('Gate');

  ctrlWheel('Gate', -30);
  const zoomed = transform('Gate');
  drag(300, 250);
  expect(transform('Gate')).not.toBe(zoomed);
  expect(window.location.hash).toBe('#/live');

  // A press that does not move is a click again.
  drag(300, 301);
  expect(window.location.hash).toBe('#/live/gate');
});

test('two fingers pinch a tile, and the keys on its button zoom and reset it', async () => {
  const user = userEvent.setup();
  await renderGrid();
  region('Gate');
  const button = openButton('Gate');
  const touch = (type: 'Down' | 'Move', id: number, clientX: number) => {
    fireEvent[`pointer${type}` as 'pointerDown'](button, {
      pointerId: id,
      pointerType: 'touch',
      clientX,
      clientY: 225,
    });
  };
  touch('Down', 1, 350);
  touch('Down', 2, 450);
  touch('Move', 1, 300);
  touch('Move', 2, 500);
  expect(scaleOf('Gate')).toBeCloseTo(2, 3);
  expect(transform('Yard')).toBe('');

  act(() => {
    button.focus();
  });
  await user.keyboard('0');
  expect(transform('Gate')).toBe('');
  await user.keyboard('+');
  expect(scaleOf('Gate')).toBeCloseTo(1.25, 3);
  await user.keyboard('-');
  expect(transform('Gate')).toBe('');
});

test('the map of a zoomed tile is for hover and focus only', async () => {
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -30);
  const map = within(screen.getByRole('figure', { name: 'Gate' })).getByTestId('zoom-minimap');
  // Hidden by the stylesheet unless the tile is hovered or holds the focus; compact, not the large view's.
  expect(map).toHaveAttribute('data-compact');
});

test('a zoomed tile opened large starts at 1x, and so does the grid on the way back', async () => {
  const user = userEvent.setup();
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -30);
  expect(transform('Gate')).not.toBe('');

  await user.click(openButton('Gate'));
  const large = await screen.findByRole('group', { name: /^Picture of Gate/ });
  large.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  expect((large.firstElementChild as HTMLElement).style.transform).toBe('');
  expect(screen.queryByTestId('zoom-minimap')).toBeNull();

  // Zoomed in the large view, then back to the grid: 1x, and no badge or chip left behind.
  fireEvent.wheel(large, { deltaY: -30, ctrlKey: true, clientX: 400, clientY: 225 });
  expect((large.firstElementChild as HTMLElement).style.transform).not.toBe('');
  await user.keyboard('{Escape}');
  await screen.findByRole('button', { name: 'Show Gate large' }, LATE);
  expect(transform('Gate')).toBe('');
  expect(screen.queryByTestId('zoom-badge')).toBeNull();
  expect(screen.queryByTestId('zoom-minimap')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Reset zoom of Gate' })).toBeNull();
});

test('a zoom in the large view does not follow to another camera', async () => {
  const user = userEvent.setup();
  await renderGrid();
  await user.click(openButton('Gate'));
  const large = await screen.findByRole('group', { name: /^Picture of Gate/ });
  large.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  fireEvent.wheel(large, { deltaY: -30, ctrlKey: true, clientX: 400, clientY: 225 });
  expect((large.firstElementChild as HTMLElement).style.transform).not.toBe('');

  window.location.hash = '#/live/yard';
  const other = await screen.findByRole('group', { name: /^Picture of Yard/ }, LATE);
  expect((other.firstElementChild as HTMLElement).style.transform).toBe('');
  expect(screen.queryByTestId('zoom-minimap')).toBeNull();
});

// Every key and value a storage holds, as one string. A camera's PTZ capabilities are kept for the tab (`ptz/capsCache`) and
// say whether its lens zooms: that is the camera's, not the picture's zoom, so they are left out.
function stored(storage: Storage): string {
  return Array.from({ length: storage.length }, (_, i) => storage.key(i) ?? '')
    .filter((key) => !key.startsWith('bullseye.ptz.caps.'))
    .map((key) => `${key}=${storage.getItem(key) ?? ''}`)
    .join('\n');
}

test('a zoom is not stored: a new page starts at 1x', async () => {
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -30);
  expect(transform('Gate')).not.toBe('');
  expect(stored(localStorage)).not.toMatch(/zoom/i);
  expect(stored(sessionStorage)).not.toMatch(/zoom/i);
  cleanup();
  await renderGrid();
  region('Gate');
  expect(transform('Gate')).toBe('');
  expect(screen.queryByTestId('zoom-badge')).toBeNull();
});

// ---------- Quality within the budget of places ----------

/**
 * One tile in a grid of `slots` places, the way the screen drives it: the upgrade the tile asks
 * for makes it play main (unless `stays`), and a button takes it back to sub.
 */
function Harness({ stays = false, onRelease }: { stays?: boolean; onRelease?: () => void }) {
  // Held outside the tile, as the screen holds it: it outlives the tile.
  const [stream, setStream] = useState<'main' | 'sub'>('sub');
  const [there, setThere] = useState(true);
  return (
    <>
      <output data-testid="role">{stream}</output>
      <button
        type="button"
        onClick={() => {
          setStream('sub');
        }}
      >
        Back to sub
      </button>
      <button
        type="button"
        onClick={() => {
          setThere((was) => !was);
        }}
      >
        Remove or add
      </button>
      {there && (
        <LiveTile
          deviceId="gate"
          name="Gate"
          stream={stream}
          streams={['main', 'sub']}
          onOpen={() => undefined}
          zoomable
          zoomUpgrade={
            stream === 'sub'
              ? () => {
                  if (!stays) setStream('main');
                }
              : undefined
          }
          zoomRelease={() => {
            setStream('sub');
            onRelease?.();
          }}
        />
      )}
    </>
  );
}

function renderTile(
  slots: ConnectionSlots,
  props: { stays?: boolean; onRelease?: () => void } = {},
) {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const shared = { slots, checkSession: () => Promise.resolve(true), announce: () => undefined };
  const view = render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <LiveGridContext value={shared}>
          <Harness {...props} />
        </LiveGridContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const found = screen
    .getByRole('figure', { name: 'Gate' })
    .querySelector<HTMLElement>('[data-zoomable]');
  if (!found) throw new Error('no picture');
  found.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  return { sockets, view };
}

const zoomTile = (deltaY: number) => {
  fireEvent.wheel(screen.getByRole('button', { name: 'Show Gate large' }), {
    deltaY,
    ctrlKey: true,
    clientX: 400,
    clientY: 225,
  });
};

/** Whether the grid has a place to spare right now (and gives it back at once). */
const hasSpare = (slots: ConnectionSlots) => {
  const give = slots.reserve();
  give?.();
  return give !== null;
};

async function playing(sockets: ReturnType<typeof renderTile>['sockets']) {
  await waitFor(() => {
    expect(sockets.opened.length).toBeGreaterThanOrEqual(1);
  });
}

test('a tile zoomed past 1.5× goes to main once, holding one extra place, however often it is zoomed', async () => {
  const slots = new ConnectionSlots(3);
  const { sockets } = renderTile(slots);
  await playing(sockets);

  // Up to 1.5× nothing happens.
  zoomTile(-30);
  expect(screen.getByTestId('role')).toHaveTextContent('sub');
  expect(hasSpare(slots)).toBe(true);

  zoomTile(-30);
  await waitFor(() => {
    expect(screen.getByTestId('role')).toHaveTextContent('main');
  });
  // The tile's own place and one extra: one is left, and it is not taken twice.
  zoomTile(5000);
  zoomTile(-60);
  zoomTile(5000);
  zoomTile(-60);
  expect(screen.getByTestId('role')).toHaveTextContent('main');
  const first = slots.reserve();
  expect(first).not.toBeNull();
  expect(slots.reserve()).toBeNull();
  first?.();
  expect(screen.queryByText('LQ')).not.toBeInTheDocument();
});

test('the extra place goes back when the tile is removed', async () => {
  const slots = new ConnectionSlots(2);
  const { sockets, view } = renderTile(slots);
  await playing(sockets);
  zoomTile(-60);
  await waitFor(() => {
    expect(screen.getByTestId('role')).toHaveTextContent('main');
  });
  expect(hasSpare(slots)).toBe(false);

  view.unmount();
  expect(hasSpare(slots)).toBe(true);
});

test('the extra place goes back, and the screen is told, when the stream goes back to sub', async () => {
  const user = userEvent.setup();
  const slots = new ConnectionSlots(2);
  const onRelease = vi.fn();
  const { sockets } = renderTile(slots, { onRelease });
  await playing(sockets);
  zoomTile(-60);
  await waitFor(() => {
    expect(screen.getByTestId('role')).toHaveTextContent('main');
  });
  expect(hasSpare(slots)).toBe(false);

  await user.click(screen.getByRole('button', { name: 'Back to sub' }));
  await waitFor(() => {
    expect(onRelease).toHaveBeenCalledOnce();
  });
  expect(hasSpare(slots)).toBe(true);
});

test('an upgrade that does not make the tile play main holds no place', async () => {
  const slots = new ConnectionSlots(2);
  const onRelease = vi.fn();
  const { sockets } = renderTile(slots, { stays: true, onRelease });
  await playing(sockets);
  zoomTile(-60);
  expect(hasSpare(slots)).toBe(false);

  // Given back once the tile has had its moment to show main.
  await waitFor(
    () => {
      expect(hasSpare(slots)).toBe(true);
    },
    { timeout: 4000 },
  );
  expect(onRelease).toHaveBeenCalledOnce();
}, 20_000);

test('with no place to spare the tile stays on sub and says LQ, until it is zoomed back to 1×', async () => {
  const slots = new ConnectionSlots(1);
  const { sockets } = renderTile(slots);
  await playing(sockets);

  zoomTile(-60);
  expect(await screen.findByText('LQ')).toBeInTheDocument();
  expect(screen.getByTestId('role')).toHaveTextContent('sub');

  zoomTile(5000);
  expect(screen.queryByText('LQ')).not.toBeInTheDocument();
});

test('a tile that goes to a thumbnail and comes back is on sub again: main is not kept without its place', async () => {
  const user = userEvent.setup();
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -60);
  const gate = () => screen.getByRole('figure', { name: 'Gate' });
  await waitFor(() => {
    expect(within(gate()).getByRole('radio', { name: 'Main' })).toBeChecked();
  });

  // Gate large, then Yard from the thumbnails (Gate becomes one), then back to the grid.
  await user.click(openButton('Gate'));
  await screen.findByRole('group', { name: /^Picture of Gate/ });
  await user.click(await screen.findByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('group', { name: /^Picture of Yard/ });
  await user.keyboard('{Escape}');
  await screen.findByRole('button', { name: 'Show Gate large' }, LATE);

  await waitFor(() => {
    expect(within(gate()).getByRole('radio', { name: 'Sub' })).toBeChecked();
  });
});

// ---------- Overlays, and the grid in Playback ----------

test('two fingers on two tiles zoom only the tile the first finger touched', async () => {
  await renderGrid();
  region('Gate');
  region('Yard');
  ctrlWheel('Yard', -60);
  const yardBefore = transform('Yard');
  const finger = (type: 'Down' | 'Move' | 'Up', name: string, id: number, clientX = 400) => {
    fireEvent[`pointer${type}` as 'pointerDown'](openButton(name), {
      pointerId: id,
      pointerType: 'touch',
      isPrimary: id === 1,
      clientX,
      clientY: 225,
    });
  };
  // Safari says a pinch with gesture events, sent to the tile under each finger.
  const gesture = (type: string, name: string, scale: number) => {
    const event = new Event(type, { bubbles: true, cancelable: true });
    Object.assign(event, { scale, clientX: 400, clientY: 225 });
    act(() => {
      openButton(name).dispatchEvent(event);
    });
  };

  finger('Down', 'Gate', 1);
  finger('Down', 'Yard', 2);
  for (const name of ['Gate', 'Yard']) gesture('gesturestart', name, 1);
  for (const name of ['Gate', 'Yard']) gesture('gesturechange', name, 2);
  // The second finger moving over the zoomed Yard does not pan it either.
  finger('Move', 'Yard', 2, 300);
  finger('Move', 'Yard', 2, 200);

  expect(scaleOf('Gate')).toBeCloseTo(2, 3);
  expect(transform('Yard')).toBe(yardBefore);

  finger('Up', 'Gate', 1);
  finger('Up', 'Yard', 2);
  // Once both fingers are up, the next gesture belongs to the tile it starts on.
  const yardScale = scaleOf('Yard');
  finger('Down', 'Yard', 1);
  gesture('gesturestart', 'Yard', 1);
  gesture('gesturechange', 'Yard', 1.5);
  expect(scaleOf('Yard')).toBeCloseTo(yardScale * 1.5, 3);
});

test('Ctrl+wheel over the badge, the label or the stream switch zooms the tile and not the page', async () => {
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -30);
  const gate = screen.getByRole('figure', { name: 'Gate' });
  for (const over of [
    within(gate).getByTestId('zoom-badge'),
    within(gate).getByRole('radiogroup', { name: 'Stream of Gate' }),
    within(gate).getByRole('link', { name: 'Gate' }),
  ]) {
    const before = scaleOf('Gate');
    const allowed = fireEvent.wheel(over, {
      deltaY: -30,
      ctrlKey: true,
      clientX: 400,
      clientY: 225,
    });
    expect(allowed).toBe(false);
    expect(scaleOf('Gate')).toBeGreaterThan(before);
  }
  // A plain wheel over them is the page's.
  const plain = fireEvent.wheel(within(gate).getByTestId('zoom-badge'), { deltaY: -30 });
  expect(plain).toBe(true);
});

test('a tile of the grid in Playback zooms too, and the time stays', async () => {
  // Inside the demo box's footage (its last six hours), so the tile has a recording to show.
  const at = Date.now() - 3 * 3_600_000;
  window.location.hash = `#/live?at=${at}`;
  await renderGrid();
  const gate = screen.getByRole('figure', { name: 'Gate' });
  await waitFor(() => {
    expect(gate).toHaveAttribute('data-mode', 'playback');
  });
  region('Gate');
  const label = within(gate).getByText(/^Playback, /).textContent;

  ctrlWheel('Gate', -60);
  expect(scaleOf('Gate')).toBeGreaterThan(1.5);
  expect(transform('Yard')).toBe('');
  expect(within(gate).getByTestId('zoom-badge')).toBeVisible();
  expect(within(gate).queryByText('LQ')).not.toBeInTheDocument();
  expect(within(gate).getByText(/^Playback, /).textContent).toBe(label);
  expect(window.location.hash).toBe(`#/live?at=${at}`);
});

test('going from Live to Playback puts a zoomed tile back to 1x', async () => {
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -60);
  expect(scaleOf('Gate')).toBeGreaterThan(1.5);

  const at = Date.parse('2026-10-13T12:00:00Z') - 3 * 3_600_000;
  window.location.hash = `#/live?at=${at}`;
  await waitFor(() => {
    expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-mode', 'playback');
  });
  expect(transform('Gate')).toBe('');
  expect(screen.queryByTestId('zoom-badge')).toBeNull();
});

test('a tile removed on main gives its place back and is on sub when it returns', async () => {
  const user = userEvent.setup();
  const slots = new ConnectionSlots(2);
  const { sockets } = renderTile(slots);
  await playing(sockets);
  zoomTile(-60);
  await waitFor(() => {
    expect(screen.getByTestId('role')).toHaveTextContent('main');
  });
  expect(hasSpare(slots)).toBe(false);

  await user.click(screen.getByRole('button', { name: 'Remove or add' }));
  expect(screen.queryByRole('figure', { name: 'Gate' })).not.toBeInTheDocument();
  expect(hasSpare(slots)).toBe(true);
  expect(screen.getByTestId('role')).toHaveTextContent('sub');

  await user.click(screen.getByRole('button', { name: 'Remove or add' }));
  expect(screen.getByTestId('role')).toHaveTextContent('sub');
  expect(hasSpare(slots)).toBe(true);
});

test('a press whose pointer a pan took ends with the loss of the capture: the press ends and the prepared stream is let go', async () => {
  const slots = new ConnectionSlots(3);
  const { sockets } = renderTile(slots);
  await playing(sockets);
  const open = screen.getByRole('button', { name: 'Show Gate large' });
  const region = screen
    .getByRole('figure', { name: 'Gate' })
    .querySelector<HTMLElement>('[data-zoomable]');
  if (!region) throw new Error('no picture');

  const cancel = vi.spyOn(LivePlayer.prototype, 'cancelPrepared');
  fireEvent.pointerDown(open, { pointerId: 1, pointerType: 'mouse', button: 0 });
  // The pan took the pointer: the button never sees it lift, so the press would stay for good.
  expect(cancel).not.toHaveBeenCalled();
  fireEvent.lostPointerCapture(region, { pointerId: 1 });
  expect(cancel).toHaveBeenCalled();
});
