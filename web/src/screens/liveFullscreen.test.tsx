import { WithTopBar } from '../test/withTopBar';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, initSegment, keyframe } from '../video/fakes';
import { Live, WALL_IDLE_MS } from './Live';
import { wallColumns } from './wallFit';

/*
 * Full screen for the live grid (Task 81): the browser's Fullscreen API is mocked on the page
 * element, the way jsdom lacks it.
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

let fullscreenElement: Element | null = null;
const requestFullscreen = vi.fn();
const exitFullscreen = vi.fn();
const lock = vi.fn<(keys: string[]) => Promise<void>>(() => Promise.resolve());
const unlock = vi.fn();

interface Sentinel {
  released: boolean;
  release: ReturnType<typeof vi.fn>;
}
/** Every wake lock handed out, in order. */
const sentinels: Sentinel[] = [];
const wakeRequest = vi.fn(() => {
  const made: Sentinel = {
    released: false,
    release: vi.fn(() => {
      made.released = true;
      return Promise.resolve();
    }),
  };
  sentinels.push(made);
  return Promise.resolve(made);
});

function mockKeyboard() {
  Object.defineProperty(navigator, 'keyboard', { configurable: true, value: { lock, unlock } });
}

function setFullscreen(element: Element | null) {
  fullscreenElement = element;
  document.dispatchEvent(new Event('fullscreenchange'));
}

function mockFullscreen(enabled = true) {
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: enabled });
  Object.defineProperty(document, 'fullscreenElement', {
    configurable: true,
    get: () => fullscreenElement,
  });
  requestFullscreen.mockImplementation(function (this: Element) {
    act(() => {
      setFullscreen(this);
    });
    return Promise.resolve();
  });
  exitFullscreen.mockImplementation(() => {
    act(() => {
      setFullscreen(null);
    });
    return Promise.resolve();
  });
  HTMLElement.prototype.requestFullscreen = requestFullscreen as never;
  document.exitFullscreen = exitFullscreen as never;
  Object.defineProperty(navigator, 'wakeLock', {
    configurable: true,
    value: { request: wakeRequest },
  });
}

beforeEach(() => {
  window.location.hash = '#/live';
  fullscreenElement = null;
  requestFullscreen.mockReset();
  exitFullscreen.mockReset();
  wakeRequest.mockClear();
  sentinels.length = 0;
  lock.mockReset();
  unlock.mockReset();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  Reflect.deleteProperty(document, 'fullscreenEnabled');
  Reflect.deleteProperty(document, 'fullscreenElement');
  Reflect.deleteProperty(HTMLElement.prototype, 'requestFullscreen');
  Reflect.deleteProperty(document, 'exitFullscreen');
  Reflect.deleteProperty(navigator, 'wakeLock');
  Reflect.deleteProperty(navigator, 'keyboard');
  window.location.hash = '';
});

async function renderLive(
  settings: (client: ReturnType<typeof createApiClient>) => Promise<void> = () => Promise.resolve(),
) {
  const plane = createMockControlPlane().fetch;
  const client = createApiClient({ fetch: plane });
  await settings(createApiClient({ fetch: plane }));
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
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
  const page = view.container.firstElementChild as HTMLElement;
  const socketOf = async (device: string) => {
    const url = `ws://localhost:3000/api/v1/devices/${device}/live/sub`;
    return waitFor(() => {
      const socket = sockets.opened.findLast((candidate) => candidate.url === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  };
  /** Gate plays live; Yard waits for its camera. */
  const play = async () => {
    const gate = await socketOf('gate');
    act(() => {
      gate.open();
      gate.text({ type: 'init', codec: 'avc1.64001E', width: 640, height: 360 });
      gate.binary(initSegment());
      gate.binary(keyframe());
    });
    const yard = await socketOf('yard');
    act(() => {
      yard.open();
      yard.serverCloses(4004);
    });
    await waitFor(() => {
      expect(within(grid).getByRole('figure', { name: 'Yard' })).toHaveAttribute(
        'data-state',
        'waiting',
      );
    });
  };
  return { grid, page, view, play };
}

test('the full screen button enters full screen on the page, with the tooltip and the key', async () => {
  mockFullscreen();
  const { page } = await renderLive();

  const button = screen.getByRole('button', { name: 'Full screen' });
  expect(button).toHaveAttribute('title', 'Full screen (F)');
  await userEvent.click(button);

  expect(requestFullscreen).toHaveBeenCalledTimes(1);
  expect(fullscreenElement).toBe(page);
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  expect(screen.getByRole('button', { name: 'Exit full screen' })).toBeInTheDocument();
});

test('F enters full screen from the grid', async () => {
  mockFullscreen();
  const { page } = await renderLive();

  await userEvent.keyboard('f');

  expect(requestFullscreen).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
});

test('F typed in a text field does not enter full screen', async () => {
  mockFullscreen();
  await renderLive();
  const field = document.createElement('input');
  document.body.append(field);
  field.focus();

  fireEvent.keyDown(field, { key: 'f', code: 'KeyF' });
  fireEvent.keyDown(field, { key: 'а', code: 'KeyF' });

  expect(requestFullscreen).not.toHaveBeenCalled();
  field.remove();
});

test('F enters full screen on the Russian layout too, by the key’s place', async () => {
  mockFullscreen();
  const { page } = await renderLive();

  fireEvent.keyDown(document.body, { key: 'а', code: 'KeyF' });

  expect(requestFullscreen).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
});

test('the button is hidden, and F does nothing, where the browser has no element full screen', async () => {
  mockFullscreen(false);
  await renderLive();

  expect(screen.queryByRole('button', { name: 'Full screen' })).not.toBeInTheDocument();
  await userEvent.keyboard('f');
  expect(requestFullscreen).not.toHaveBeenCalled();
});

test('the header and the control column are not shown while in full screen, and the tiles stay', async () => {
  mockFullscreen();
  const { page, grid } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));

  // The chrome stays in the page for the way back, but the stylesheet hides it by this mark.
  expect(page).toHaveAttribute('data-fullscreen');
  expect(page).not.toHaveAttribute('data-mode');
  expect(within(grid).getAllByRole('figure').length).toBeGreaterThan(0);
  // The button that entered is the header's; the exit is the wall's own.
  expect(screen.getByRole('button', { name: 'Exit full screen' })).toHaveClass(/wallExit/);
});

test('after 3 s without the pointer moving the page goes idle, and a movement brings it back', async () => {
  mockFullscreen();
  const { page } = await renderLive();
  vi.useFakeTimers();
  act(() => {
    void page.requestFullscreen();
  });
  expect(page).toHaveAttribute('data-fullscreen');
  expect(page).not.toHaveAttribute('data-wall-idle');

  act(() => {
    vi.advanceTimersByTime(WALL_IDLE_MS - 200);
  });
  expect(page).not.toHaveAttribute('data-wall-idle');
  act(() => {
    vi.advanceTimersByTime(400);
  });
  expect(page).toHaveAttribute('data-wall-idle');

  act(() => {
    fireEvent.pointerMove(page);
  });
  expect(page).not.toHaveAttribute('data-wall-idle');
  act(() => {
    vi.advanceTimersByTime(WALL_IDLE_MS + 200);
  });
  expect(page).toHaveAttribute('data-wall-idle');
});

test('leaving full screen puts the focus on the full screen button and the scroll back', async () => {
  mockFullscreen();
  const { page, view } = await renderLive();
  // The scroll area of the shell is the page's nearest ancestor that scrolls.
  view.container.style.overflowY = 'auto';
  view.container.scrollTop = 120;
  const button = screen.getByRole('button', { name: 'Full screen' });
  await userEvent.click(button);
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  const exit = screen.getByRole('button', { name: 'Exit full screen' });
  exit.focus();
  // Full screen moved the scroll (the wall scrolls by itself).
  view.container.scrollTop = 0;

  await userEvent.click(exit);

  expect(exitFullscreen).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(page).not.toHaveAttribute('data-fullscreen');
  });
  expect(screen.queryByRole('button', { name: 'Exit full screen' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Full screen' })).toHaveFocus();
  expect(view.container.scrollTop).toBe(120);
});

test('the browser leaving full screen by itself (Escape) restores the focus too', async () => {
  mockFullscreen();
  const { page } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });

  act(() => {
    setFullscreen(null);
  });

  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Full screen' })).toHaveFocus();
  });
});

test('a wake lock is asked for while in full screen, and let go on leaving', async () => {
  mockFullscreen();
  const { page } = await renderLive();
  expect(wakeRequest).not.toHaveBeenCalled();

  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(wakeRequest).toHaveBeenCalledWith('screen');
  });
  expect(sentinels[0]?.release).not.toHaveBeenCalled();

  act(() => {
    setFullscreen(null);
  });
  await waitFor(() => {
    expect(sentinels[0]?.release).toHaveBeenCalledTimes(1);
  });
  expect(page).not.toHaveAttribute('data-fullscreen');
});

test('a wake lock that is refused leaves the full screen as it is, without an error', async () => {
  mockFullscreen();
  wakeRequest.mockImplementationOnce(() => Promise.reject(new Error('denied')));
  const { page } = await renderLive();

  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));

  await waitFor(() => {
    expect(wakeRequest).toHaveBeenCalledTimes(1);
  });
  expect(page).toHaveAttribute('data-fullscreen');
});

test('a browser without a wake lock still enters full screen', async () => {
  mockFullscreen();
  Reflect.deleteProperty(navigator, 'wakeLock');
  const { page } = await renderLive();

  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));

  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
});

test('a video figure going full screen inside the wall keeps the wall on: no lock lost, no focus moved', async () => {
  mockFullscreen();
  const { page, grid } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  await waitFor(() => {
    expect(wakeRequest).toHaveBeenCalledTimes(1);
  });
  const figure = within(grid).getAllByRole('figure')[0] as HTMLElement;
  const opener = within(figure).getByRole('button', { name: /Show .* large/ });
  opener.focus();

  act(() => {
    setFullscreen(figure);
  });

  expect(page).toHaveAttribute('data-fullscreen');
  expect(sentinels[0]?.release).not.toHaveBeenCalled();
  expect(wakeRequest).toHaveBeenCalledTimes(1);
  expect(opener).toHaveFocus();

  // The figure leaves; the wall is still full screen.
  act(() => {
    setFullscreen(page);
  });
  expect(page).toHaveAttribute('data-fullscreen');
  expect(opener).toHaveFocus();
});

test('Escape is asked for only while a camera is large in full screen, and given back after', async () => {
  mockFullscreen();
  mockKeyboard();
  const { page } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  expect(lock).not.toHaveBeenCalled();

  await userEvent.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await waitFor(() => {
    expect(lock).toHaveBeenCalledWith(['Escape']);
  });
  expect(lock).toHaveBeenCalledTimes(1);
  expect(unlock).not.toHaveBeenCalled();

  // Escape closes the large view, which gives the key back; full screen stays.
  await userEvent.keyboard('{Escape}');
  await waitFor(() => {
    expect(unlock).toHaveBeenCalledTimes(1);
  });
  expect(page).toHaveAttribute('data-fullscreen');
});

test('Escape is given back when full screen ends with a camera large', async () => {
  mockFullscreen();
  mockKeyboard();
  const { page } = await renderLive();
  act(() => {
    void page.requestFullscreen();
  });
  await userEvent.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await waitFor(() => {
    expect(lock).toHaveBeenCalledTimes(1);
  });

  act(() => {
    setFullscreen(null);
  });

  await waitFor(() => {
    expect(unlock).toHaveBeenCalledTimes(1);
  });
});

test('Escape is not asked for outside full screen, and a browser without Keyboard Lock is left alone', async () => {
  mockFullscreen();
  mockKeyboard();
  const { page } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Show Gate large' }));
  expect(lock).not.toHaveBeenCalled();
  await userEvent.keyboard('{Escape}');

  Reflect.deleteProperty(navigator, 'keyboard');
  act(() => {
    void page.requestFullscreen();
  });
  await userEvent.click(await screen.findByRole('button', { name: 'Show Gate large' }));
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Gate, shown large' })).toBeInTheDocument();
  });
  expect(page).toHaveAttribute('data-fullscreen');
  expect(lock).not.toHaveBeenCalled();
});

test('a lock that throws instead of refusing does not break the page', async () => {
  mockFullscreen();
  mockKeyboard();
  lock.mockImplementationOnce(() => {
    throw new Error('not allowed');
  });
  const { page } = await renderLive();
  act(() => {
    void page.requestFullscreen();
  });

  await userEvent.click(screen.getByRole('button', { name: 'Show Gate large' }));

  await waitFor(() => {
    expect(lock).toHaveBeenCalledTimes(1);
  });
  expect(page).toHaveAttribute('data-fullscreen');
});

test('the wake lock is asked for again when the tab comes back, and not while it is still held', async () => {
  mockFullscreen();
  const { page } = await renderLive();
  await userEvent.click(screen.getByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(wakeRequest).toHaveBeenCalledTimes(1);
  });
  expect(page).toHaveAttribute('data-fullscreen');

  // Back to the tab with the lock still held: nothing to ask for.
  document.dispatchEvent(new Event('visibilitychange'));
  expect(wakeRequest).toHaveBeenCalledTimes(1);

  // A hidden tab loses its lock; on return another one is asked for.
  const first = sentinels[0];
  if (!first) throw new Error('no wake lock');
  first.released = true;
  document.dispatchEvent(new Event('visibilitychange'));
  await waitFor(() => {
    expect(wakeRequest).toHaveBeenCalledTimes(2);
  });

  act(() => {
    setFullscreen(null);
  });
  await waitFor(() => {
    expect(sentinels[1]?.release).toHaveBeenCalledTimes(1);
  });
});

test('a press on the exit button while the wall is idle only brings the overlays back', async () => {
  mockFullscreen();
  const { page } = await renderLive();
  vi.useFakeTimers();
  act(() => {
    void page.requestFullscreen();
  });
  act(() => {
    vi.advanceTimersByTime(WALL_IDLE_MS + 200);
  });
  expect(page).toHaveAttribute('data-wall-idle');
  const exit = screen.getByRole('button', { name: 'Exit full screen' });

  // A tap: the press, then the click.
  fireEvent.pointerDown(exit, { pointerType: 'touch' });
  expect(page).not.toHaveAttribute('data-wall-idle');
  fireEvent.click(exit);
  expect(exitFullscreen).not.toHaveBeenCalled();
  expect(page).toHaveAttribute('data-fullscreen');

  // The next tap finds it shown, and leaves.
  fireEvent.pointerDown(exit, { pointerType: 'touch' });
  fireEvent.click(exit);
  expect(exitFullscreen).toHaveBeenCalledTimes(1);
});

test('a label shown only by a hover goes while the wall is idle, and a state badge stays', async () => {
  mockFullscreen();
  const { page, grid, play } = await renderLive(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'hover' } });
  });
  await play();
  const gate = within(grid).getByRole('figure', { name: 'Gate' });
  const yard = within(grid).getByRole('figure', { name: 'Yard' });
  const caption = (figure: HTMLElement) => figure.querySelector('figcaption');
  await waitFor(() => {
    expect(caption(gate)).not.toHaveAttribute('data-visible');
  });
  vi.useFakeTimers();
  act(() => {
    void page.requestFullscreen();
  });
  fireEvent.pointerEnter(gate, { pointerType: 'mouse' });
  expect(caption(gate)).toHaveAttribute('data-visible');

  act(() => {
    vi.advanceTimersByTime(WALL_IDLE_MS + 200);
  });
  expect(page).toHaveAttribute('data-wall-idle');
  // The pointer still rests on the tile, but nobody is looking: the name goes.
  expect(caption(gate)).not.toHaveAttribute('data-visible');
  // A camera that is waiting keeps saying so.
  expect(caption(yard)).toHaveAttribute('data-visible');

  act(() => {
    fireEvent.pointerMove(page);
  });
  expect(caption(gate)).toHaveAttribute('data-visible');
});

test('the wall fits all the cameras on the screen at the biggest tile that does not scroll', () => {
  // Two cameras on a wide screen: side by side, not under each other.
  expect(wallColumns(2, { width: 1920, height: 1080 }, 8, 2)).toBe(2);
  // Four on a wide screen: two by two fills it (a 1x4 row would be smaller).
  expect(wallColumns(4, { width: 1920, height: 1100 }, 8, 2)).toBe(2);
  // One camera is one tile.
  expect(wallColumns(1, { width: 1920, height: 1080 }, 8, 1)).toBe(1);
  // On a tall screen two cameras stack.
  expect(wallColumns(2, { width: 600, height: 1200 }, 8, 2)).toBe(1);
  // Too many to fit at 200 px: as many columns as the minimum allows, and the wall scrolls.
  expect(wallColumns(60, { width: 1000, height: 400 }, 8, 6)).toBe(4);
  // No size to go by: the normal grid's count.
  expect(wallColumns(5, null, 8, 3)).toBe(3);
});
