import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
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
const release = vi.fn(() => Promise.resolve());
const wakeRequest = vi.fn(() => Promise.resolve({ release }));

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
  release.mockClear();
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
  window.location.hash = '';
});

async function renderLive() {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const view = render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <LiveRoute />
      </LiveSocketContext>
    </ApiContext>,
  );
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  const page = view.container.firstElementChild as HTMLElement;
  return { grid, page, view };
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

  fireEvent.keyDown(field, { key: 'f' });

  expect(requestFullscreen).not.toHaveBeenCalled();
  field.remove();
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
  vi.useFakeTimers({ shouldAdvanceTime: true });
  mockFullscreen();
  const { page } = await renderLive();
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
  const { page } = await renderLive();
  const button = screen.getByRole('button', { name: 'Full screen' });
  await userEvent.click(button);
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  const exit = screen.getByRole('button', { name: 'Exit full screen' });
  exit.focus();

  await userEvent.click(exit);

  expect(exitFullscreen).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(page).not.toHaveAttribute('data-fullscreen');
  });
  expect(screen.queryByRole('button', { name: 'Exit full screen' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Full screen' })).toHaveFocus();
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
  expect(release).not.toHaveBeenCalled();

  act(() => {
    setFullscreen(null);
  });
  await waitFor(() => {
    expect(release).toHaveBeenCalledTimes(1);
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
