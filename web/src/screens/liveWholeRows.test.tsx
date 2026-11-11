import { WithTopBar } from '../test/withTopBar';
import { act, render, screen, within } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useSyncExternalStore } from 'react';
import { parseRoute } from '../App';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { setLivePrefs } from './live/livePrefs';
import { Live } from './Live';

/*
 * The Live grid in screens of whole rows of 16:9 tiles. jsdom lays nothing out,
 * so the grid's room is given (`room`). The mocked box has seamless tiles: no gap. The layout
 * itself is tested in live/gridScreens.test.ts.
 */
const room = vi.hoisted(() => ({ width: 1280, height: 720 }));
vi.mock('./live/fitBox', () => ({
  measureFitBox: () => ({ ...room }),
}));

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
  window.location.hash = '#/live';
  window.localStorage.clear();
  room.width = 1280;
  room.height = 720;
  setLivePrefs({ columns: 'auto' });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  setLivePrefs({ columns: 'auto' });
  window.location.hash = '';
});

async function renderLive() {
  const client = createApiClient({
    fetch: createMockControlPlane(Date.now(), { cameras: 8 }).fetch,
  });
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const sockets = fakeSockets();
  const view = render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <WithTopBar>
          <LiveRoute />
        </WithTopBar>
      </LiveSocketContext>
    </ApiContext>,
  );
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  await within(grid).findAllByRole('figure');
  return { grid, page: view.container.firstElementChild as HTMLElement };
}

const figures = (grid: HTMLElement) => within(grid).getAllByRole('figure');

test('8 cameras at 1280 x 720 on Auto take 3 columns of 16:9 tiles, nothing cut', async () => {
  const { grid, page } = await renderLive();
  expect(figures(grid)).toHaveLength(8);
  expect(grid).toHaveAttribute('data-whole-rows', '');
  expect(grid).not.toHaveAttribute('data-scrolls');
  expect(page).toHaveAttribute('data-whole-rows', '');
  // 3 + 3 + 2 tiles of 427 x 240 px fill the room; 2 columns would be 4 rows of 360 px.
  expect(grid.style.getPropertyValue('--live-columns')).toBe('3');
  expect(parseFloat(grid.style.getPropertyValue('--live-row-height'))).toBeCloseTo(240, 6);
  expect(grid.style.getPropertyValue('--live-room')).toBe('720px');
  expect(screen.queryByRole('navigation', { name: 'Camera pages' })).not.toBeInTheDocument();
});

test('a number under Columns keeps its columns, its rows as tall as its 16:9 tiles', async () => {
  setLivePrefs({ columns: 4 });
  const { grid } = await renderLive();
  expect(grid.style.getPropertyValue('--live-columns')).toBe('4');
  // 2 rows of 320 x 180 px tiles; the rest of the room's height is under them.
  expect(grid.style.getPropertyValue('--live-row-height')).toBe('180px');
  expect(grid).not.toHaveAttribute('data-scrolls');
});

test('one column stacks full-width 16:9 tiles and scrolls', async () => {
  setLivePrefs({ columns: 1 });
  const { grid } = await renderLive();
  expect(grid.style.getPropertyValue('--live-columns')).toBe('1');
  expect(grid.style.getPropertyValue('--live-row-height')).toBe('720px');
  expect(grid).toHaveAttribute('data-scrolls', '');
  expect(grid).toHaveAttribute('data-rows-per-screen', '1');
});

test('a short room scrolls in rows as tall as the tiles', async () => {
  // No count shows all 8 without scrolling in tiles of at least 200 px, so Auto keeps the width
  // class's 3 columns: rows of 240 px, one a screen.
  room.height = 200;
  const { grid } = await renderLive();
  expect(figures(grid)).toHaveLength(8);
  expect(grid).toHaveAttribute('data-scrolls', '');
  expect(grid).toHaveAttribute('data-rows-per-screen', '1');
  expect(parseFloat(grid.style.getPropertyValue('--live-row-height'))).toBeCloseTo(240, 6);
  // Whole screens of rows: 3 screens of one row, so each screen's first row can reach the top.
  expect(grid.style.getPropertyValue('--live-rows')).toBe('3');
  // The grid comes to rest on the first camera of each screen only.
  const starts = [...grid.querySelectorAll(':scope > li')].map((li) =>
    li.hasAttribute('data-screen-start'),
  );
  expect(starts).toEqual([true, false, false, true, false, false, true, false]);

  // A resize measures again: everything fits once more.
  room.height = 720;
  act(() => {
    window.dispatchEvent(new Event('resize'));
  });
  expect(grid).not.toHaveAttribute('data-scrolls');
  expect(parseFloat(grid.style.getPropertyValue('--live-row-height'))).toBeCloseTo(240, 6);
  expect(grid.style.getPropertyValue('--live-rows')).toBe('');
});

test('one camera opened large keeps its thumbnails, not the rows', async () => {
  const { grid } = await renderLive();
  const open = within(grid).getAllByRole('button', { name: /^Show .+ large$/ })[0];
  if (open === undefined) throw new Error('no camera to open');
  act(() => {
    open.click();
  });
  expect(await screen.findByRole('button', { name: /, shown large$/ })).toBeVisible();
  expect(grid).not.toHaveAttribute('data-whole-rows');
  expect(figures(grid)).toHaveLength(8);
});

test('16:9 tiles fill the width from the top left', () => {
  const css = readFileSync(join(__dirname, 'screens.module.css'), 'utf8');
  const rule = /\.liveGrid\[data-whole-rows\] \{([^}]*)\}/.exec(css)?.[1] ?? '';
  // Equal shares of the width (no strip on the right), rows as tall as the tiles.
  expect(rule).toMatch(/grid-template-columns: repeat\(var\(--live-columns\), minmax\(0, 1fr\)\);/);
  expect(rule).toMatch(/grid-auto-rows: var\(--live-row-height\);/);
  expect(rule).toMatch(/justify-content: start;/);
  expect(rule).toMatch(/align-content: start;/);
  // The tile is its cell, whose shape `gridScreens` keeps 16:9 or within 10% of it.
  const tile = /\.liveGrid\[data-whole-rows\] > li > \.tile \{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(tile).toMatch(/height: 100%;/);
  expect(tile).toMatch(/aspect-ratio: auto;/);
  const wholeRows = css.match(/\.liveGrid\[data-whole-rows\][^{]*\{[^}]*\}/g) ?? [];
  for (const block of wholeRows) {
    expect(block).not.toMatch(/(justify|align)-content: center/);
  }
  // Only where the room's height caps the tiles are the columns narrower than their share.
  const capped = /\.liveGrid\[data-whole-rows\]\[data-capped\] \{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(capped).toMatch(
    /grid-template-columns: repeat\(var\(--live-columns\), var\(--live-tile-width\)\);/,
  );
  expect(rule).not.toMatch(/--live-tile-width/);
  // Only scrolling do the rows run to whole screens.
  const scrolling =
    /\.liveGrid\[data-whole-rows\]\[data-scrolls\] \{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(scrolling).toMatch(
    /grid-template-rows: repeat\(var\(--live-rows\), var\(--live-row-height\)\);/,
  );
  expect(rule).not.toMatch(/--live-rows/);
});

test('auto’s number beside a chosen count is the one auto draws once picked', async () => {
  // A 2560 px window: Auto's width class is 5, but 8 cameras show the biggest tiles without
  // scrolling in 4 columns (2 rows of 640 x 360 px; 3 columns would be 3 rows of 480 px).
  vi.stubGlobal('innerWidth', 2560);
  room.width = 2560;
  room.height = 1300;
  setLivePrefs({ columns: 2 });
  const { grid } = await renderLive();
  expect(grid.style.getPropertyValue('--live-columns')).toBe('2');
  act(() => {
    screen.getByRole('button', { name: 'View options' }).click();
  });
  const columns = await screen.findByRole('radiogroup', { name: 'Columns' });
  // Was "Auto (5)": the width class, without the fit Auto then applies.
  const auto = within(columns).getByRole('radio', { name: 'Auto (4)' });
  act(() => {
    auto.click();
  });
  expect(grid.style.getPropertyValue('--live-columns')).toBe('4');
  expect(within(columns).getByRole('radio', { name: 'Auto (4)' })).toBeChecked();
});

test('auto’s columns fit the room’s whole width, its scroll bar included', async () => {
  // 1000 px of room hold 5 tiles of 200 px; the grid's client width, less a scroll bar, holds 4.
  vi.stubGlobal('innerWidth', 2560);
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.tagName === 'UL' ? 990 : 0;
  });
  room.width = 1000;
  room.height = 120;
  const { grid } = await renderLive();
  expect(grid).toHaveAttribute('data-scrolls', '');
  expect(grid.style.getPropertyValue('--live-columns')).toBe('5');
});

test('one camera is a 16:9 tile as big as the room allows, never scrolling', async () => {
  for (const size of [
    { width: 1280, height: 720, row: 720, tile: 1280, capped: false },
    // An ultrawide: the room's height caps the tile, the spare room on the right.
    { width: 2560, height: 1080, row: 1080, tile: 1920, capped: true },
  ]) {
    room.width = size.width;
    room.height = size.height;
    const client = createApiClient({
      fetch: createMockControlPlane(Date.now(), { cameras: 1 }).fetch,
    });
    vi.stubGlobal('MediaSource', fakeSourceClass().Source);
    const view = render(
      <ApiContext value={client}>
        <LiveSocketContext value={fakeSockets().create}>
          <WithTopBar>
            <LiveRoute />
          </WithTopBar>
        </LiveSocketContext>
      </ApiContext>,
    );
    const grid = await screen.findByRole('list', { name: 'Cameras' });
    await within(grid).findAllByRole('figure');
    expect(grid.style.getPropertyValue('--live-columns')).toBe('1');
    expect(grid.style.getPropertyValue('--live-row-height')).toBe(`${String(size.row)}px`);
    expect(grid.style.getPropertyValue('--live-tile-width')).toBe(`${String(size.tile)}px`);
    expect(grid).not.toHaveAttribute('data-scrolls');
    expect(grid.hasAttribute('data-capped')).toBe(size.capped);
    view.unmount();
  }
});
