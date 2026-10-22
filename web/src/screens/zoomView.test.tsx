import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer, RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';

/*
 * Digital zoom of the one-camera view. The geometry is in video/zoom.test.ts; here it is the
 * screen: what the wheel, the keys, a drag and the control do to the picture's box, and what
 * keeps the zoom. jsdom lays nothing out, so the picture region is given an 800 × 450 box.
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
  window.location.hash = '#/live/gate';
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

/** Waits for what renders: a loaded machine takes longer than the default second. */
vi.setConfig({ testTimeout: 20_000 });
const LATE = { timeout: 5000 };
const BOX = { width: 800, height: 450 };

async function renderZoom(
  settings?: (client: ReturnType<typeof createApiClient>) => Promise<void>,
) {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  await settings?.(client);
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
  await screen.findByRole('toolbar', { name: 'Controls of Gate' }, LATE);
  region();
  return sockets;
}

/** The picture region of the large view, with a box the size of a 16:9 screen. */
function region(): HTMLElement {
  const found = screen.getByRole('group', { name: /^Picture of Gate/ });
  found.getBoundingClientRect = () => new DOMRect(0, 0, BOX.width, BOX.height);
  return found;
}

/** The box inside it that carries the transform. */
const layer = () => region().firstElementChild as HTMLElement;
const transform = () => layer().style.transform;
const scaleOf = () => Number(/scale\(([\d.]+)\)/.exec(transform())?.[1] ?? 1);
const levelOf = () => screen.getByRole('button', { name: 'Zoom' }).getAttribute('title');

const wheelIn = (clientX = 400, clientY = 225, deltaY = -500) => {
  fireEvent.wheel(region(), { deltaY, clientX, clientY });
};

test('the wheel zooms around the pointer, and the picture is only a transform of the box that holds every picture', async () => {
  await renderZoom();
  expect(transform()).toBe('');
  expect(levelOf()).toBe('Zoom, 1×');

  wheelIn(600, 120);

  expect(scaleOf()).toBeGreaterThan(2);
  expect(levelOf()).toMatch(/^Zoom, 2\.\d×$/);
  // The point under the pointer is where it was: 600 = x + scale * 600 is the translate.
  const [, x, y] = /translate\((-?[\d.]+)px, (-?[\d.]+)px\)/.exec(transform()) ?? [];
  expect(Number(x) + scaleOf() * 600).toBeCloseTo(600, 0);
  expect(Number(y) + scaleOf() * 120).toBeCloseTo(120, 0);
  // Both live videos, the recording and the held frame are inside the one box.
  expect(layer().querySelectorAll('video').length).toBeGreaterThanOrEqual(3);
  expect(layer().querySelectorAll('canvas').length).toBeGreaterThanOrEqual(1);

  // Wheel out past 1×: back to the picture as it is today, no transform at all.
  wheelIn(600, 120, 5000);
  expect(transform()).toBe('');
});

test('a double-click toggles between 1× and 2.5× at the point, and + − and 0 work with the picture focused', async () => {
  const user = userEvent.setup();
  await renderZoom();

  fireEvent.doubleClick(region(), { clientX: 200, clientY: 100 });
  expect(levelOf()).toBe('Zoom, 2.5×');
  fireEvent.doubleClick(region(), { clientX: 200, clientY: 100 });
  expect(transform()).toBe('');

  act(() => {
    region().focus();
  });
  await user.keyboard('+');
  expect(scaleOf()).toBeCloseTo(1.25, 3);
  await user.keyboard('+=');
  expect(scaleOf()).toBeCloseTo(1.25 ** 3, 3);
  await user.keyboard('-');
  expect(scaleOf()).toBeCloseTo(1.25 ** 2, 3);
  await user.keyboard('0');
  expect(transform()).toBe('');
  // Out from 1× stays at 1×.
  await user.keyboard('-');
  expect(transform()).toBe('');
});

test('the arrow keys move a zoomed picture and never past its edges; at 1× they are left alone', async () => {
  const user = userEvent.setup();
  await renderZoom();
  act(() => {
    region().focus();
  });
  await user.keyboard('{ArrowRight}');
  expect(transform()).toBe('');

  fireEvent.doubleClick(region(), { clientX: 400, clientY: 225 });
  const before = transform();
  await user.keyboard('{ArrowRight}');
  expect(transform()).not.toBe(before);
  const moved = /translate\((-?[\d.]+)px/.exec(transform())?.[1];
  const start = /translate\((-?[\d.]+)px/.exec(before)?.[1];
  expect(Number(moved)).toBeLessThan(Number(start));

  // Held down far enough, the picture's right edge reaches the box's and stops there.
  await user.keyboard('{ArrowRight>40/}');
  expect(Number(/translate\((-?[\d.]+)px/.exec(transform())?.[1])).toBeCloseTo(800 - 2.5 * 800, 1);
});

test('the zoom control has a label, a slider, plus, minus and Reset, and says the level politely once it settles', async () => {
  const user = userEvent.setup();
  await renderZoom();
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const open = within(bar).getByRole('button', { name: 'Zoom' });
  expect(open).toHaveAttribute('aria-expanded', 'false');

  await user.click(open);

  const panel = within(bar).getByRole('region', { name: 'Zoom' });
  const slider = within(panel).getByRole('slider', { name: 'Zoom level' });
  expect(slider).toHaveAttribute('aria-valuetext', '1×');
  expect(within(panel).getByRole('button', { name: 'Reset' })).toBeDisabled();

  await user.click(within(panel).getByRole('button', { name: 'Zoom in' }));
  expect(scaleOf()).toBeCloseTo(1.25, 3);
  fireEvent.change(slider, { target: { value: '1' } });
  expect(scaleOf()).toBeCloseTo(2, 3);
  expect(slider).toHaveAttribute('aria-valuetext', '2×');
  await user.click(within(panel).getByRole('button', { name: 'Zoom out' }));
  expect(scaleOf()).toBeCloseTo(1.6, 3);

  // Said once, after the changes stopped, in the polite region.
  expect(await screen.findByText('Gate: zoom 1.6×.', {}, LATE)).toBeInTheDocument();
  expect(screen.queryByText('Gate: zoom 1.3×.')).not.toBeInTheDocument();

  await user.click(within(panel).getByRole('button', { name: 'Reset' }));
  expect(transform()).toBe('');
});

test('the picture region is focusable and its label carries the hint', async () => {
  await renderZoom();
  const picture = region();
  expect(picture).toHaveAttribute('tabindex', '0');
  expect(picture).toHaveAccessibleName(
    'Picture of Gate. Use plus and minus to zoom, arrows to move',
  );
});

test('the minimap shows only while zoomed, and dragging its rectangle pans', async () => {
  await renderZoom();
  expect(screen.queryByTestId('zoom-minimap')).not.toBeInTheDocument();

  fireEvent.doubleClick(region(), { clientX: 400, clientY: 225 });

  const map = screen.getByTestId('zoom-minimap');
  map.getBoundingClientRect = () =>
    ({ left: 0, top: 0, width: 160, height: 90, right: 160, bottom: 90, x: 0, y: 0 }) as DOMRect;
  const viewport = screen.getByTestId('zoom-viewport');
  expect(viewport.style.width).toBe('40%');
  expect(viewport.style.left).toBe('30%');

  // Dragged to the top left corner of the map: the picture shows its top left.
  fireEvent.pointerDown(map, {
    pointerId: 3,
    pointerType: 'mouse',
    buttons: 1,
    clientX: 0,
    clientY: 0,
  });
  expect(screen.getByTestId('zoom-viewport').style.left).toBe('0%');
  expect(screen.getByTestId('zoom-viewport').style.top).toBe('0%');
  expect(transform()).toContain('translate(0.00px, 0.00px)');

  fireEvent.keyDown(region(), { key: '0' });
  expect(screen.queryByTestId('zoom-minimap')).not.toBeInTheDocument();
});

test('dragging pans a zoomed picture, a click without a drag does not, and nothing pans at 1×', async () => {
  await renderZoom();
  const drag = (from: number, to: number, id = 1) => {
    fireEvent.pointerDown(region(), {
      pointerId: id,
      pointerType: 'mouse',
      button: 0,
      clientX: from,
      clientY: 200,
    });
    fireEvent.pointerMove(region(), {
      pointerId: id,
      pointerType: 'mouse',
      clientX: to,
      clientY: 200,
    });
    fireEvent.pointerUp(region(), {
      pointerId: id,
      pointerType: 'mouse',
      clientX: to,
      clientY: 200,
    });
  };

  drag(300, 200);
  expect(transform()).toBe('');

  wheelIn();
  const zoomed = transform();
  drag(300, 301);
  expect(transform()).toBe(zoomed);
  drag(300, 250);
  expect(transform()).not.toBe(zoomed);
  const x = (css: string) => Number(/translate\((-?[\d.]+)px/.exec(css)?.[1]);
  expect(x(transform())).toBeCloseTo(x(zoomed) - 50, 1);
});

test('two fingers pinch about their centre', async () => {
  await renderZoom();
  const touch = (type: 'Down' | 'Move', id: number, clientX: number) => {
    fireEvent[`pointer${type}` as 'pointerDown'](region(), {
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
  // The fingers are twice as far apart: 2×, about the same centre.
  expect(scaleOf()).toBeCloseTo(2, 3);
  expect(Number(/translate\((-?[\d.]+)px/.exec(transform())?.[1])).toBeCloseTo(400 - 400 * 2, 1);
});

test('the zoom survives a switch of quality, and a quality switch above 1.5× goes to main on auto', async () => {
  const user = userEvent.setup();
  await renderZoom();
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const lq = within(bar).getByRole('radio', { name: /Low quality/ });
  const hq = within(bar).getByRole('radio', { name: /High quality/ });
  // The large view starts on main (auto); the viewer picks LQ, then zooms in.
  expect(hq).toBeChecked();
  await user.click(lq);
  expect(lq).toBeChecked();

  // Up to 1.5× nothing happens (the point is the magnification).
  act(() => {
    region().focus();
  });
  await user.keyboard('+');
  expect(scaleOf()).toBeCloseTo(1.25, 3);
  expect(lq).toBeChecked();

  await user.keyboard('+');
  expect(scaleOf()).toBeGreaterThan(1.5);
  await waitFor(() => {
    expect(hq).toBeChecked();
  });
  const zoomed = transform();
  expect(zoomed).not.toBe('');

  // The viewer's own LQ now stays, and so does the zoom through both switches.
  await user.click(lq);
  expect(lq).toBeChecked();
  expect(transform()).toBe(zoomed);
  await user.click(hq);
  expect(transform()).toBe(zoomed);
  // Back to 1×: nothing switches back by itself.
  await user.keyboard('0');
  expect(hq).toBeChecked();
});

test('the low setting keeps the sub stream however far the picture is zoomed', async () => {
  const user = userEvent.setup();
  await renderZoom(async (client) => {
    await client.updateSettings({ values: { 'liveview.quality': 'low' } });
  });
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const lq = within(bar).getByRole('radio', { name: /Low quality/ });
  expect(lq).toBeChecked();

  wheelIn(400, 225, -2000);

  expect(scaleOf()).toBeGreaterThan(4);
  await user.click(screen.getByRole('button', { name: 'Zoom' }));
  expect(lq).toBeChecked();
});

test('Live to Playback and back keeps the zoom, and a seek does not reset it', async () => {
  await renderZoom();
  wheelIn(500, 300);
  const zoomed = transform();

  window.location.hash = `#/live/gate?at=${Date.now() - 3 * 3_600_000}`;
  await waitFor(() => {
    expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-mode', 'playback');
  });
  expect(transform()).toBe(zoomed);
  expect(levelOf()).toMatch(/^Zoom, 2\.\d×$/);

  window.location.hash = `#/live/gate?at=${Date.now() - 2 * 3_600_000}`;
  await screen.findByRole('toolbar', { name: 'Controls of Gate' }, LATE);
  expect(transform()).toBe(zoomed);

  window.location.hash = '#/live/gate';
  await waitFor(() => {
    expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-mode', 'live');
  });
  expect(transform()).toBe(zoomed);
});

test('in Playback a drag on the picture pans and never seeks', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${Date.now() - 3 * 3_600_000}`;
  await renderZoom();
  const before = window.location.hash;
  // Opening a recording seeks once by itself; a drag adds none.
  const opened = seek.mock.calls.length;
  wheelIn();
  const zoomed = transform();

  fireEvent.pointerDown(region(), {
    pointerId: 1,
    pointerType: 'mouse',
    button: 0,
    clientX: 400,
    clientY: 200,
  });
  fireEvent.pointerMove(region(), {
    pointerId: 1,
    pointerType: 'mouse',
    clientX: 300,
    clientY: 150,
  });
  fireEvent.pointerUp(region(), { pointerId: 1, pointerType: 'mouse', clientX: 300, clientY: 150 });

  expect(transform()).not.toBe(zoomed);
  expect(seek).toHaveBeenCalledTimes(opened);
  expect(window.location.hash).toBe(before);
});

test('another camera starts at 1×, and so does the same camera opened again', async () => {
  const user = userEvent.setup();
  await renderZoom();
  wheelIn();
  expect(scaleOf()).toBeGreaterThan(1);

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' }, LATE);
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Gate' }, LATE);
  expect(transform()).toBe('');
  expect(levelOf()).toBe('Zoom, 1×');
});

test('the grid’s tiles have no zoom: no region, no transform', async () => {
  window.location.hash = '#/live';
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <LiveSocketContext value={sockets.create}>
        <LiveRoute />
      </LiveSocketContext>
    </ApiContext>,
  );
  const tile = await screen.findByRole('figure', { name: 'Gate' }, LATE);
  expect(within(tile).queryByRole('group')).not.toBeInTheDocument();
  expect(tile.querySelector('[style*="transform"]')).toBeNull();
  fireEvent.wheel(tile, { deltaY: -500 });
  expect(tile.querySelector('[style*="transform"]')).toBeNull();
});
