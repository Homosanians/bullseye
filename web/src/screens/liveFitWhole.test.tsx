import { WithTopBar } from '../test/withTopBar';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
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
 * "Fit whole tiles" on the Live grid. jsdom lays nothing out, so the grid's
 * room is given (`room`). The mocked box has seamless tiles: no gap, so 3 columns of a 1280 px
 * screen are 240 px high. The fit itself is tested in live/fitWholeTiles.test.ts.
 */
const room = vi.hoisted(() => ({ width: 1280, height: 720 }));
vi.mock('./live/fitBox', () => ({
  measureFitBox: () => ({ ...room }),
  measurePageBar: () => 40,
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

let fullscreenElement: Element | null = null;

function setFullscreen(element: Element | null) {
  fullscreenElement = element;
  document.dispatchEvent(new Event('fullscreenchange'));
}

function mockFullscreen() {
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  Object.defineProperty(document, 'fullscreenElement', {
    configurable: true,
    get: () => fullscreenElement,
  });
  HTMLElement.prototype.requestFullscreen = function (this: Element) {
    act(() => {
      setFullscreen(this);
    });
    return Promise.resolve();
  };
  document.exitFullscreen = () => Promise.resolve();
}

beforeEach(() => {
  window.location.hash = '#/live';
  window.localStorage.clear();
  fullscreenElement = null;
  room.width = 1280;
  room.height = 720;
  // 3 columns: a 1280 px screen in jsdom's 1024 px window class gives Auto 3 anyway.
  setLivePrefs({ columns: 3, fitWhole: false });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  Reflect.deleteProperty(document, 'fullscreenEnabled');
  Reflect.deleteProperty(document, 'fullscreenElement');
  Reflect.deleteProperty(HTMLElement.prototype, 'requestFullscreen');
  Reflect.deleteProperty(document, 'exitFullscreen');
  setLivePrefs({ columns: 'auto', fitWhole: false });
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
  return { grid, page: view.container.firstElementChild as HTMLElement, sockets };
}

const figures = (grid: HTMLElement) => within(grid).getAllByRole('figure');

test('off, the grid shows every camera and has no pages', async () => {
  const { grid, page } = await renderLive();
  expect(figures(grid)).toHaveLength(8);
  expect(grid).not.toHaveAttribute('data-fit');
  expect(page).not.toHaveAttribute('data-fit');
  expect(screen.queryByRole('navigation', { name: 'Camera pages' })).not.toBeInTheDocument();
});

test('on, 8 cameras in 3 columns of 240 px in 700 px show 2 whole rows, not 2.9, the rest on page 2', async () => {
  room.height = 700;
  setLivePrefs({ fitWhole: true });
  const { grid, page, sockets } = await renderLive();
  expect(page).toHaveAttribute('data-fit');
  expect(grid).toHaveAttribute('data-fit');
  expect(figures(grid)).toHaveLength(6);
  // The cameras of the other page were never mounted: none of them asked for its stream.
  const shown = new Set(figures(grid).map((figure) => figure.getAttribute('data-device') ?? ''));
  const streamed = () =>
    sockets.opened.flatMap((socket) => /devices\/([^/]+)\/live\//.exec(socket.url)?.[1] ?? []);
  await waitFor(() => {
    expect(new Set(streamed())).toEqual(shown);
  });
  expect(streamed().filter((id) => !shown.has(id))).toEqual([]);
  expect(grid.style.getPropertyValue('--live-columns')).toBe('3');
  // Two rows of 426 x 240 px at the top of the window, the page bar right under them.
  expect(grid.style.getPropertyValue('--live-fit-height')).toBe('480px');
  expect(grid.style.getPropertyValue('--live-fit-top')).toBe('0px');
  const bar = screen.getByRole('navigation', { name: 'Camera pages' });
  expect(bar).toHaveTextContent('Page 1 of 2');

  await userEvent.click(within(bar).getByRole('button', { name: 'Next page' }));
  expect(bar).toHaveTextContent('Page 2 of 2');
  expect(figures(grid)).toHaveLength(2);

  // The keys and the wheel turn the pages too, one page a turn of the wheel.
  fireEvent.keyDown(document.body, { key: 'PageUp' });
  expect(bar).toHaveTextContent('Page 1 of 2');
  fireEvent.keyDown(document.body, { key: 'PageDown' });
  expect(bar).toHaveTextContent('Page 2 of 2');
  fireEvent.wheel(grid, { deltaY: -100, timeStamp: 10_000 });
  expect(bar).toHaveTextContent('Page 1 of 2');
});

test('on, in full screen at 1280 x 720 on Auto, the 8 cameras are one page of whole tiles', async () => {
  setLivePrefs({ columns: 'auto', fitWhole: true });
  mockFullscreen();
  // The wall's size: jsdom lays nothing out.
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(1280);
  vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockReturnValue(720);
  const { grid, page } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  expect(page).toHaveAttribute('data-fullscreen');
  expect(page).toHaveAttribute('data-fit');
  // The wall's 3 columns of 240 px high: 3 whole rows, room for the 8 cameras.
  expect(grid.style.getPropertyValue('--live-columns')).toBe('3');
  expect(figures(grid)).toHaveLength(8);
  // 3 rows of 426 x 239.6 px fill the screen; what is left is centred: nothing.
  expect(grid.style.getPropertyValue('--live-fit-height')).toBe('719px');
  expect(grid.style.getPropertyValue('--live-fit-top')).toBe('0px');
  expect(screen.queryByRole('navigation', { name: 'Camera pages' })).not.toBeInTheDocument();

  // A smaller screen pages instead of cutting a row.
  room.height = 500;
  act(() => {
    window.dispatchEvent(new Event('resize'));
  });
  expect(figures(grid)).toHaveLength(3);
  expect(screen.getByRole('navigation', { name: 'Camera pages' })).toHaveTextContent('Page 1 of 3');
});

test('a camera opened large from page 2 comes back on page 2', async () => {
  room.height = 700;
  setLivePrefs({ fitWhole: true });
  const { grid } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
  const opens = within(grid).getAllByRole('button', { name: /^Show .+ large$/ });
  expect(opens).toHaveLength(2);
  const name = /^Show (.+) large$/.exec(opens[0]?.getAttribute('aria-label') ?? '')?.[1] ?? '';
  expect(name).not.toBe('');

  await userEvent.click(within(grid).getByRole('button', { name: `Show ${name} large` }));
  // One camera large: its thumbnails are every camera, and there are no pages.
  expect(await screen.findByRole('button', { name: `${name}, shown large` })).toBeVisible();
  expect(figures(grid)).toHaveLength(8);
  expect(screen.queryByRole('navigation', { name: 'Camera pages' })).not.toBeInTheDocument();

  act(() => {
    window.location.hash = '#/live';
  });
  expect(await screen.findByRole('navigation', { name: 'Camera pages' })).toHaveTextContent(
    'Page 2 of 2',
  );
  expect(within(grid).getAllByRole('button', { name: /^Show .+ large$/ })[0]).toHaveAccessibleName(
    `Show ${name} large`,
  );
});
