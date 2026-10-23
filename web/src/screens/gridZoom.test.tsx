import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveGridContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { ConnectionSlots } from '../video/liveGrid';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import { LiveTile } from './LiveTile';

/*
 * Digital zoom of a tile in the grid (Task 76). The geometry and the one-camera view's behaviour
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

test('a zoomed tile opened large keeps its zoom, and keeps it on the way back', async () => {
  const user = userEvent.setup();
  await renderGrid();
  region('Gate');
  ctrlWheel('Gate', -30);
  const zoomed = transform('Gate');
  expect(zoomed).not.toBe('');

  await user.click(openButton('Gate'));
  const large = await screen.findByRole('group', { name: /^Picture of Gate/ });
  large.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  expect((large.firstElementChild as HTMLElement).style.transform).toBe(zoomed);

  await user.keyboard('{Escape}');
  await screen.findByRole('button', { name: 'Show Gate large' }, LATE);
  expect(transform('Gate')).toBe(zoomed);
  expect(
    within(screen.getByRole('figure', { name: 'Gate' })).getByTestId('zoom-badge'),
  ).toBeVisible();
});

// ---------- Quality within the budget of places ----------

function renderTile(slots: ConnectionSlots, upgrade: () => void) {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const shared = { slots, checkSession: () => Promise.resolve(true), announce: () => undefined };
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <LiveGridContext value={shared}>
          <LiveTile
            deviceId="gate"
            name="Gate"
            stream="sub"
            streams={['main', 'sub']}
            onOpen={() => undefined}
            zoomable
            zoomUpgrade={upgrade}
          />
        </LiveGridContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const found = screen
    .getByRole('figure', { name: 'Gate' })
    .querySelector<HTMLElement>('[data-zoomable]');
  if (!found) throw new Error('no picture');
  found.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  return sockets;
}

const zoomTile = (deltaY: number) => {
  fireEvent.wheel(screen.getByRole('button', { name: 'Show Gate large' }), {
    deltaY,
    ctrlKey: true,
    clientX: 400,
    clientY: 225,
  });
};

test('a tile zoomed past 1.5× goes to main once if the grid has a place to spare', async () => {
  const upgrade = vi.fn();
  const sockets = renderTile(new ConnectionSlots(3), upgrade);
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });

  // Up to 1.5× nothing happens.
  zoomTile(-30);
  expect(upgrade).not.toHaveBeenCalled();
  zoomTile(-30);
  await waitFor(() => {
    expect(upgrade).toHaveBeenCalledOnce();
  });
  zoomTile(-30);
  expect(upgrade).toHaveBeenCalledOnce();
  expect(screen.queryByText('LQ')).not.toBeInTheDocument();
});

test('with no place to spare the tile stays on sub and says LQ, until it is zoomed back to 1×', async () => {
  const upgrade = vi.fn();
  const sockets = renderTile(new ConnectionSlots(1), upgrade);
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });

  zoomTile(-60);
  expect(await screen.findByText('LQ')).toBeInTheDocument();
  expect(upgrade).not.toHaveBeenCalled();

  zoomTile(5000);
  expect(screen.queryByText('LQ')).not.toBeInTheDocument();
});
