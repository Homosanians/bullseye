import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { twoCameras } from '../test/twoCameras';
import { LiveSocketContext } from '../video/context';
import { fakeSourceClass, fakeTileSockets, initSegment, keyframe } from '../video/fakes';
import { HIDE_DELAY_MS, SHOW_DELAY_MS } from '../video/liveGrid';
import { Live } from './Live';
import { HOVER_PREPARE_MS } from './LiveTile';

/*
 * The one-camera view: `#/live/<id>` over the grid, on the same tile, and the tile's own
 * switch of stream, which is the same hand-over. The hand-over's timing is in
 * livePlayer.test.ts and handOver.test.ts; here it is the screen around it.
 */

const LIVE = 'ws://localhost:3000/api/v1/devices';
/** A socket's address without its query: a stream switched to asks for a keyframe (`?keyframe=1`). */
const bare = (url: string) => url.split('?')[0] ?? url;
const INIT = { type: 'init', codec: 'avc1.64001E', width: 640, height: 360, startMs: 1_000_000 };
/** What a tile says when the camera refuses main (4004) and the sub picture stays. */
const FALLBACK = "The camera isn't sending the main stream now. Showing the sub stream.";

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/**
 * Moves the clock on by `ms` without waiting for it: the timers of a test that called
 * `vi.useFakeTimers({ shouldAdvanceTime: true })` (which still run with the real clock too, so
 * that Testing Library's waits keep working).
 */
async function later(ms: number) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

/** The Live item of the rail or the bottom bar: a link to `#/live`. */
function goToLive() {
  act(() => {
    window.location.hash = '#/live';
  });
}

/** The live area as the shell gives it its path. */
function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  // The clock stands still unless a test moves it: a playing stream is stalled once Date.now()
  // is STALL_MS (3 s) past its last frame, and on a busy machine a test outlasts that. Timers
  // still run; a test that needs them on a clock calls `freezeTimeouts`.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.parse('2026-10-13T12:00:00Z'));
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

function renderRoute(options: { two?: boolean } = {}) {
  const box = createMockControlPlane();
  const sockets = fakeTileSockets();
  const sources = fakeSourceClass();
  vi.stubGlobal('MediaSource', sources.Source);
  const view = render(
    <ApiContext value={createApiClient({ fetch: options.two ? twoCameras(box.fetch) : box.fetch })}>
      <LiveSocketContext value={sockets.create}>
        <LiveRoute />
      </LiveSocketContext>
    </ApiContext>,
  );
  const socketOf = (device: string, stream = 'sub') =>
    waitFor(() => {
      const url = `${LIVE}/${device}/live/${stream}`;
      const socket = sockets.opened.findLast((candidate) => bare(candidate.url) === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  /** Gate's sub stream describes itself and brings its first picture. */
  const gatePlays = async () => {
    const sub = await socketOf('gate');
    act(() => {
      sub.open();
      sub.text(INIT);
      sub.binary(initSegment());
      const source = sources.made.at(-1);
      source?.open();
      source?.buffer.finish([]);
      sub.binary(keyframe());
      source?.buffer.grow(0.04);
    });
    await waitFor(() => {
      expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-state', 'playing');
    });
    return sub;
  };
  return { ...view, sockets, sources, socketOf, gatePlays };
}

/**
 * Puts the timeouts on the fake clock that advances 20 ms for each 20 ms tick it gets, not for
 * each 20 ms that passed: on a machine that is busy, the three seconds after which a switch is
 * called slow (or a first frame late) do not pass while the test is merely waiting for the machine.
 */
function freezeTimeouts() {
  vi.useFakeTimers({ shouldAdvanceTime: true });
}

test('a tile switched to main keeps its picture: the sub socket stays open while main comes', async () => {
  freezeTimeouts();
  const user = userEvent.setup({ delay: null });
  const { socketOf, gatePlays } = renderRoute();
  const sub = await gatePlays();
  const gate = screen.getByRole('figure', { name: 'Gate' });
  const picture = within(gate).getByLabelText('Live view of Gate');

  await user.click(within(gate).getByRole('radio', { name: 'Main' }));

  const main = await socketOf('gate', 'main');
  expect(sub.closed).toBe(false);
  expect(main.closed).toBe(false);
  // The same element, still holding the sub picture.
  expect(within(gate).getByLabelText('Live view of Gate')).toBe(picture);
  expect(picture).toHaveAttribute('src', 'blob:test');
  expect(gate).toHaveAttribute('data-showing', 'sub');
  expect(gate).toHaveAttribute('data-state', 'playing');
});

test('main that the camera does not send leaves the sub picture up, and a small badge of the tile says why', async () => {
  const user = userEvent.setup();
  const { socketOf, gatePlays } = renderRoute();
  const sub = await gatePlays();
  const gate = screen.getByRole('figure', { name: 'Gate' });

  await user.click(within(gate).getByRole('radio', { name: 'Main' }));
  const main = await socketOf('gate', 'main');
  act(() => {
    main.open();
    main.serverCloses(4004);
  });

  const badge = await within(gate).findByTestId('fallback-badge');
  expect(badge).toHaveAccessibleName(FALLBACK);
  expect(badge).toHaveAttribute('title', FALLBACK);
  expect(badge).toHaveTextContent('LQ');
  // No sentence and no button under the name.
  expect(within(gate).queryByText(/Showing the sub stream/)).toBeNull();
  expect(within(gate).queryByRole('button', { name: 'Try again' })).toBeNull();
  expect(gate).toHaveAttribute('data-state', 'playing');
  expect(within(gate).getByText('Live')).toBeInTheDocument();
  expect(sub.closed).toBe(false);
  expect(main.closed).toBe(true);

  // Back to sub: nothing to switch, and nothing more to explain.
  await user.click(within(gate).getByRole('radio', { name: 'Sub' }));
  expect(within(gate).queryByTestId('fallback-badge')).toBeNull();
});

test('pressing a tile opens its main stream out of sight; one that is not opened lets it go again', async () => {
  const { sockets, socketOf, gatePlays } = renderRoute();
  await gatePlays();
  const opener = screen.getByRole('button', { name: 'Show Gate large' });
  const before = sockets.opened.length;

  // The keyboard reaches it: main starts at once.
  act(() => {
    opener.focus();
  });
  const main = await socketOf('gate', 'main');
  expect(sockets.opened).toHaveLength(before + 1);
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-showing', 'sub');

  // The focus moves on without opening it.
  act(() => {
    opener.blur();
  });
  expect(main.closed).toBe(true);
  expect(window.location.hash).toBe('#/live');
});

test('tabbing across the grid opens no main stream for the tiles it passes', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const { sockets, gatePlays } = renderRoute();
  await gatePlays();

  act(() => {
    screen.getByRole('button', { name: 'Show Gate large' }).focus();
  });
  act(() => {
    screen.getByRole('button', { name: 'Show Yard large' }).focus();
  });
  act(() => {
    screen.getByRole('button', { name: 'Show Yard large' }).blur();
  });
  await later(HOVER_PREPARE_MS + 100);

  expect(sockets.opened.filter((socket) => bare(socket.url).endsWith('/live/main'))).toEqual([]);
});

test('a tile opens large on main, with its name as the heading, and Escape takes the focus back to it', async () => {
  const user = userEvent.setup();
  const { sockets, socketOf, gatePlays } = renderRoute();
  const sub = await gatePlays();
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));

  expect(window.location.hash).toBe('#/live/gate');
  const heading = await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(heading).toHaveFocus();
  expect(screen.getByRole('status')).toHaveTextContent('Gate, shown large on the main stream.');
  expect(screen.queryByRole('button', { name: 'Back to all cameras' })).not.toBeInTheDocument();
  // The main socket is the one the press opened: one more socket in all, and the sub picture stays.
  // The one-camera scroller's marks (Task 39) and its offline bands (where Bullseye or the camera
  // was down) hear the page's one events socket (events/eventChannel.ts), apart from the tiles'.
  const main = await socketOf('gate', 'main');
  expect(sockets.opened).toHaveLength(11);
  await waitFor(() => {
    expect(sockets.events.filter((socket) => !socket.closed)).toHaveLength(1);
  });
  expect(sub.closed).toBe(false);
  // The other tiles are the thumbnails beside it (Task 44): in the keyboard's reach, without
  // their own stream switch.
  const yard = screen.getByRole('figure', { name: 'Yard' });
  expect(yard.closest('li')).not.toHaveAttribute('inert');
  expect(within(yard).queryByRole('radiogroup')).not.toBeInTheDocument();
  // The opened tile has no switch of its own: it is on main, and its control bar has LQ/HQ.
  const large = screen.getByRole('figure', { name: 'Gate' });
  expect(
    within(large).queryByRole('radiogroup', { name: 'Stream of Gate' }),
  ).not.toBeInTheDocument();
  expect(within(large).getByRole('radio', { name: 'High quality (main stream)' })).toBeChecked();

  await user.keyboard('{Escape}');

  await waitFor(() => {
    expect(screen.queryByRole('heading', { level: 2, name: 'Gate' })).not.toBeInTheDocument();
  });
  expect(window.location.hash).toBe('#/live');
  expect(screen.getByRole('button', { name: 'Show Gate large' })).toHaveFocus();
  // The announcement follows the grid's render: on a busy machine a moment later.
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('All cameras.');
  });
  // Back on the grid the tile is on sub again; main, never shown, is let go.
  expect(main.closed).toBe(true);
  expect(sub.closed).toBe(false);
  expect(yard.closest('li')).not.toHaveAttribute('inert');
});

test('what the tile has to say in the first second of the view does not cut off the line that it opened', async () => {
  const user = userEvent.setup();
  const { socketOf, gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });

  // Main is refused at once: the quality switch says so, and not over the region.
  const main = await socketOf('gate', 'main');
  act(() => {
    main.open();
    main.serverCloses(4004);
  });

  const large = screen.getByRole('figure', { name: 'Gate' });
  await waitFor(() => {
    expect(
      within(large).getByRole('radio', { name: 'High quality (main stream)' }),
    ).toHaveAccessibleDescription(`${FALLBACK} Pick HQ again to retry.`);
  });
  expect(screen.getByRole('status')).toHaveTextContent('Gate, shown large on the main stream.');
});

test('a fallback of the one-camera view is said on its quality switch, never under the name, and the switch picked again retries', async () => {
  const user = userEvent.setup();
  const { sockets, socketOf, gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  const main = await socketOf('gate', 'main');
  act(() => {
    main.open();
    main.serverCloses(4004);
  });

  const large = screen.getByRole('figure', { name: 'Gate' });
  const hq = within(large).getByRole('radio', { name: 'High quality (main stream)' });
  await waitFor(() => {
    expect(hq).toHaveAccessibleDescription(`${FALLBACK} Pick HQ again to retry.`);
  });
  // The choice stays, with a mark and the reason on its tooltip.
  expect(hq).toBeChecked();
  expect(hq.parentElement?.querySelector('[data-tone="warning"]')).not.toBeNull();
  expect(hq.parentElement?.getAttribute('title')).toContain(FALLBACK);
  // The caption keeps the name and the status only: no sentence, no button.
  const caption = large.querySelector('figcaption');
  expect(caption).not.toBeNull();
  expect(within(caption as HTMLElement).queryByText(/Showing the sub stream/)).toBeNull();
  expect(within(caption as HTMLElement).queryByRole('button')).toBeNull();
  expect(within(large).queryByRole('button', { name: 'Try again' })).toBeNull();

  // HQ again: main is asked for once more.
  const mains = () =>
    sockets.opened.filter((socket) => bare(socket.url) === `${LIVE}/gate/live/main`).length;
  const before = mains();
  await user.click(hq);
  await waitFor(() => {
    expect(mains()).toBe(before + 1);
  });
  expect(hq).not.toHaveAccessibleDescription();
});

test('the focus given back on the way out opens no main stream again', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  const { sockets, gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Show Gate large' })).toHaveFocus();
  });
  const mains = () =>
    sockets.opened.filter((socket) => bare(socket.url).endsWith('/gate/live/main'));

  const before = mains().length;
  await later(HOVER_PREPARE_MS + 100);

  expect(mains()).toHaveLength(before);
  expect(mains().every((socket) => socket.closed)).toBe(true);
});

test('the way back is the Live item of the rail, and the browser’s Back', async () => {
  const user = userEvent.setup();
  const { gatePlays } = renderRoute();
  await gatePlays();

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  // The Live item of the rail or the bottom bar is a link to the grid.
  goToLive();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  expect(screen.queryByRole('heading', { level: 2, name: 'Gate' })).not.toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    window.history.back();
  });
  await waitFor(() => {
    expect(screen.queryByRole('heading', { level: 2, name: 'Gate' })).not.toBeInTheDocument();
  });
  expect(screen.getByRole('button', { name: 'Show Gate large' })).toHaveFocus();
});

test('Live pressed in the one-camera view puts the focus on the grid and says All cameras', async () => {
  const user = userEvent.setup();
  const { gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });

  // The rail's Live item, as the shell has it: a link the press has focused.
  const link = document.createElement('a');
  link.href = '#/live';
  link.textContent = 'Live';
  document.body.append(link);
  link.focus();
  goToLive();

  await waitFor(() => {
    expect(screen.getByRole('list', { name: 'Cameras' })).toHaveFocus();
  });
  expect(screen.getByRole('status')).toHaveTextContent('All cameras.');
  link.remove();
});

test('the view can be linked to: a reload opens the camera on main, and the thumbnails beside it on sub', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  window.location.hash = '#/live/gate';
  const { sockets, socketOf } = renderRoute();

  expect(await screen.findByRole('heading', { level: 2, name: 'Gate' })).toBeInTheDocument();
  await socketOf('gate', 'main');
  // Long enough for every tile on screen to have connected. This environment has no layout,
  // so every thumbnail counts as on screen (a browser connects only the ones in view).
  await later(SHOW_DELAY_MS + 500);
  const urls = sockets.opened.map((socket) => bare(socket.url));
  expect(urls.filter((url) => url.endsWith('/live/main'))).toEqual([`${LIVE}/gate/live/main`]);
  // The camera shown large was asked for its sub stream first, to show at once (Task 37's
  // lead-in); the mocked box sends it no picture, so it was given up for main.
  expect(urls.filter((url) => url.endsWith('/live/sub'))).toHaveLength(10);
  const lead = sockets.opened.filter((socket) => bare(socket.url) === `${LIVE}/gate/live/sub`);
  expect(lead).toHaveLength(1);
  expect(lead[0]?.closed).toBe(true);
});

test('an address naming no camera says so, over the grid', async () => {
  window.location.hash = '#/live/nowhere';
  renderRoute();

  expect(
    await screen.findByText(/There is no camera “nowhere” on this server/),
  ).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Show all cameras' })).toHaveAttribute('href', '#/live');
  expect(screen.getByRole('list', { name: 'Cameras' })).toBeInTheDocument();
});

test('the thumbnails beside the view keep their streams, and keep them on the way back', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  const { sockets, socketOf, gatePlays } = renderRoute();
  await gatePlays();
  const yard = await socketOf('yard');

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await later(HIDE_DELAY_MS + 100);
  expect(yard.closed).toBe(false);

  await user.keyboard('{Escape}');
  await later(HIDE_DELAY_MS + 100);
  expect(yard.closed).toBe(false);
  expect(
    sockets.opened.filter((socket) => bare(socket.url) === `${LIVE}/yard/live/sub`),
  ).toHaveLength(1);
});

// ---------- The frame of the one-camera view (Task 44) ----------

test('a thumbnail picked beside the view shows that camera large on its own tile, keeps the step back to the grid, and keeps the focus in the list', async () => {
  const user = userEvent.setup();
  const { socketOf, gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  const yard = screen.getByRole('figure', { name: 'Yard' });
  const yardPicture = within(yard).getByLabelText('Live view of Yard');
  const steps = window.history.length;

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));

  expect(window.location.hash).toBe('#/live/yard');
  // The address was replaced, not added to: Back still leads to the grid.
  expect(window.history.length).toBe(steps);
  expect(await screen.findByRole('heading', { level: 2, name: 'Yard' })).not.toHaveFocus();
  // The same tile, the same video: its sub picture is what shows large until main takes over.
  expect(screen.getByRole('figure', { name: 'Yard' })).toBe(yard);
  expect(within(yard).getByLabelText('Live view of Yard')).toBe(yardPicture);
  await socketOf('yard', 'main');
  // The focus is on Yard's place in the list, which says it is the one shown large.
  const current = document.activeElement as HTMLElement;
  expect(current.dataset.current).toBe('yard');
  expect(current).toHaveTextContent('YardShown large');
  // Gate is a thumbnail again, with its own button.
  expect(screen.getByRole('button', { name: 'Show Gate large' })).toBeInTheDocument();

  goToLive();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  expect(screen.getByRole('button', { name: 'Show Yard large' })).toHaveFocus();
});

/** Lets a pause copy the front frame: this environment has no canvas and no decoded video. */
function frameToCopy() {
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockImplementation(
    () => ({ drawImage: () => undefined }) as unknown as CanvasRenderingContext2D,
  );
  for (const [key, value] of [
    ['readyState', 4],
    ['videoWidth', 640],
    ['videoHeight', 360],
  ] as const) {
    Object.defineProperty(HTMLVideoElement.prototype, key, {
      configurable: true,
      get: () => value,
    });
  }
}

/** Takes back what `frameToCopy` and a test's full-screen support set. */
function forgetFrames() {
  for (const key of ['readyState', 'videoWidth', 'videoHeight']) {
    Reflect.deleteProperty(HTMLVideoElement.prototype, key);
  }
  Reflect.deleteProperty(document, 'fullscreenEnabled');
}

test('Space pauses and resumes the large view, and L resumes a pause', async () => {
  frameToCopy();
  // A stream that sends nothing for three seconds is stalled, and a stalled picture has no pause:
  // on a busy machine those seconds pass while the test waits, so they run on the fake clock.
  freezeTimeouts();
  try {
    const user = userEvent.setup({ delay: null });
    const { gatePlays } = renderRoute();
    await gatePlays();
    await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
    const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
    const slider = within(screen.getByRole('region', { name: 'Time' })).getByRole('slider', {
      name: 'Time on the scale',
    });

    await user.keyboard(' ');
    await within(bar).findByText('Paused');
    expect(slider.getAttribute('aria-valuetext')).toMatch(/^Paused at /);
    expect(within(bar).getByRole('button', { name: 'Play' })).toHaveAttribute(
      'title',
      'Play (Space)',
    );

    await user.keyboard(' ');
    expect(within(bar).queryByText('Paused')).not.toBeInTheDocument();
    expect(slider.getAttribute('aria-valuetext')).toMatch(/^Live, /);

    // L is Back to live: it resumes a pause, and does nothing while the picture plays.
    await user.keyboard('l');
    expect(within(bar).queryByText('Paused')).not.toBeInTheDocument();
    await user.keyboard(' ');
    await within(bar).findByText('Paused');
    await user.keyboard('l');
    expect(within(bar).queryByText('Paused')).not.toBeInTheDocument();
    expect(window.location.hash).toBe('#/live/gate');
  } finally {
    forgetFrames();
  }
});

test('the control bar works from the keyboard: pause, LQ/HQ and full screen', async () => {
  frameToCopy();
  freezeTimeouts();
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  try {
    const user = userEvent.setup({ delay: null });
    const { sockets, socketOf, gatePlays } = renderRoute();
    const sub = await gatePlays();
    await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
    const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
    const main = await socketOf('gate', 'main');
    // No live stream of this version has audio: there is nothing to mute.
    expect(within(bar).queryByRole('button', { name: /mute/i })).not.toBeInTheDocument();

    // The Pause button comes with the picture of the large view, which a slow machine is late with.
    const pauseButton = await within(bar).findByRole('button', { name: 'Pause' });
    act(() => {
      pauseButton.focus();
    });
    await user.keyboard('{Enter}');
    expect(await within(bar).findByRole('button', { name: 'Play' })).toHaveFocus();
    expect(within(bar).getByText('Paused')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('Gate: paused.');
    // The time scroller says the same: held at the moment of the pause, and not live.
    const scroller = screen.getByRole('region', { name: 'Time' });
    const slider = within(scroller).getByRole('slider', { name: 'Time on the scale' });
    expect(slider.getAttribute('aria-valuetext')).toMatch(/^Paused at /);
    expect(within(scroller).getByRole('button', { name: 'LIVE' })).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    // The stream goes on underneath: nothing is closed by a pause.
    expect(sub.closed).toBe(false);
    await user.keyboard('{Enter}');
    expect(await within(bar).findByRole('button', { name: 'Pause' })).toHaveFocus();
    expect(screen.getByRole('status')).toHaveTextContent('Gate: live.');
    expect(slider.getAttribute('aria-valuetext')).toMatch(/^Live, /);

    // Paused again, LIVE on the scroller plays again.
    await user.keyboard('{Enter}');
    await within(bar).findByRole('button', { name: 'Play' });
    await user.click(within(scroller).getByRole('button', { name: 'LIVE' }));
    await within(bar).findByRole('button', { name: 'Pause' });
    await waitFor(() => {
      expect(within(bar).queryByText('Paused')).not.toBeInTheDocument();
    });

    // LQ: the view goes back to the sub stream on screen; main, not shown yet, is let go.
    await user.click(within(bar).getByRole('radio', { name: 'Low quality (sub stream)' }));
    expect(main.closed).toBe(true);
    expect(sub.closed).toBe(false);
    await user.click(within(bar).getByRole('radio', { name: 'High quality (main stream)' }));
    // HQ again: main is asked for anew, through the same hand-over.
    await waitFor(() => {
      expect(
        sockets.opened.filter((socket) => bare(socket.url) === `${LIVE}/gate/live/main`),
      ).toHaveLength(2);
    });

    const figure = screen.getByRole('figure', { name: 'Gate' });
    const requestFullscreen = vi.fn(() => Promise.resolve());
    Object.assign(figure, { requestFullscreen });
    act(() => {
      within(bar).getByRole('button', { name: 'Full screen' }).focus();
    });
    await user.keyboard('{Enter}');
    expect(requestFullscreen).toHaveBeenCalledTimes(1);
  } finally {
    forgetFrames();
  }
});

test('a thumbnail picked and left before it was drawn large still takes the focus back on the grid', async () => {
  const user = userEvent.setup();
  const { gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });

  // Orchard is picked, and the address is back on the grid before the pick's own change of
  // address is handled: the view goes from Gate straight back to the grid, as it can in a busy
  // browser when Escape follows the pick at once.
  act(() => {
    screen.getByRole('button', { name: 'Show Orchard large' }).click();
    window.history.replaceState(null, '', '#/live');
  });

  await waitFor(() => {
    expect(screen.queryByRole('heading', { level: 2, name: 'Gate' })).not.toBeInTheDocument();
  });
  expect(screen.queryByRole('heading', { level: 2, name: 'Orchard' })).not.toBeInTheDocument();
  // The focus is on the camera last asked for, not on the one last drawn large.
  expect(screen.getByRole('button', { name: 'Show Orchard large' })).toHaveFocus();
});

test('a view or a pick that is drawn after the user went on to another control does not take its focus', async () => {
  renderRoute();
  const elsewhere = document.createElement('button');
  elsewhere.textContent = 'Elsewhere';
  document.body.append(elsewhere);
  try {
    // Opened, and the user is on another control before the view is drawn.
    const gate = await screen.findByRole('button', { name: 'Show Gate large' });
    act(() => {
      gate.click();
      elsewhere.focus();
    });
    expect(await screen.findByRole('heading', { level: 2, name: 'Gate' })).not.toHaveFocus();
    expect(elsewhere).toHaveFocus();

    // A thumbnail picked, and the same.
    act(() => {
      screen.getByRole('button', { name: 'Show Yard large' }).click();
      elsewhere.focus();
    });
    await screen.findByRole('heading', { level: 2, name: 'Yard' });
    expect(screen.getByRole('button', { name: 'Yard, shown large' })).not.toHaveFocus();
    expect(elsewhere).toHaveFocus();

    // Closed, and the same: the grid does not take the focus back from it.
    act(() => {
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
      elsewhere.focus();
    });
    await waitFor(() => {
      expect(window.location.hash).toBe('#/live');
    });
    await waitFor(() => {
      expect(screen.queryByRole('heading', { level: 2, name: 'Yard' })).not.toBeInTheDocument();
    });
    expect(elsewhere).toHaveFocus();
  } finally {
    elsewhere.remove();
  }
});

/** Two cameras are all these tests need; the steps are awaited conditions. */
const SLOW_TEST_MS = 30_000;

/**
 * Gate paused in its large view, for the two tests below. No typing delay: the user-event
 * default waits a macrotask between steps, which under load made this one test slower than
 * the test timeout. Nothing here depends on that wait.
 */
async function pausedGate() {
  frameToCopy();
  // A stream that sends nothing for three seconds is stalled, and a stalled picture has no pause:
  // on a busy machine those seconds pass while the test waits, so they run on the fake clock.
  freezeTimeouts();
  const user = userEvent.setup({ delay: null });
  const { gatePlays } = renderRoute({ two: true });
  await gatePlays();
  const pauseGate = async () => {
    const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
    await user.click(within(bar).getByRole('button', { name: 'Pause' }));
    await within(bar).findByText('Paused');
  };
  /**
   * Gate's view plays: no held frame over the picture, and the scroller is live. Its bar comes
   * before its picture plays again (Pause needs a picture), so the whole state is waited for.
   */
  const expectGatePlays = () =>
    waitFor(() => {
      const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
      expect(within(bar).getByRole('button', { name: 'Pause' })).toBeInTheDocument();
      expect(within(bar).queryByText('Paused')).not.toBeInTheDocument();
      const figure = screen.getByRole('figure', { name: 'Gate' });
      expect(figure.querySelector('canvas[data-held]')).toBeNull();
      expect(
        screen.getByRole('slider', { name: 'Time on the scale' }).getAttribute('aria-valuetext'),
      ).toMatch(/^Live, /);
    });
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await pauseGate();
  return { user, expectGatePlays };
}

test('a pause ends when the view closes', { timeout: SLOW_TEST_MS }, async () => {
  try {
    const { user, expectGatePlays } = await pausedGate();
    await user.keyboard('{Escape}');
    await waitFor(() => {
      expect(window.location.hash).toBe('#/live');
    });
    await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
    await expectGatePlays();
  } finally {
    forgetFrames();
  }
});

test('a pause ends when another camera is picked', { timeout: SLOW_TEST_MS }, async () => {
  try {
    const { user, expectGatePlays } = await pausedGate();
    await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
    await screen.findByRole('toolbar', { name: 'Controls of Yard' });
    await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
    await expectGatePlays();
  } finally {
    forgetFrames();
  }
});

test('no picture, no pause; a browser that cannot show full screen offers none', async () => {
  const user = userEvent.setup();
  renderRoute();
  // Yard's stream never comes: there is no picture to hold.
  await user.click(await screen.findByRole('button', { name: 'Show Yard large' }));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(within(bar).queryByRole('button', { name: 'Pause' })).not.toBeInTheDocument();
  expect(within(bar).queryByRole('button', { name: 'Full screen' })).not.toBeInTheDocument();
});

test('a picked moment stays where it is on the scale while time goes on', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  const { gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  const scroller = await screen.findByRole('region', { name: 'Time' });
  const slider = within(scroller).getByRole('slider', { name: 'Time on the scale' });
  // The finest zoom moves fastest: five minutes on the scale.
  for (let step = 0; step < 3; step++) {
    await user.click(within(scroller).getByRole('button', { name: 'Zoom in' }));
  }
  act(() => {
    slider.focus();
  });
  await user.keyboard('{ArrowDown}');
  const value = slider.getAttribute('aria-valuenow');
  const top = within(scroller).getByTestId('playhead').style.top;

  await later(60_000);

  expect(slider.getAttribute('aria-valuenow')).toBe(value);
  expect(within(scroller).getByTestId('playhead').style.top).toBe(top);
  expect(Number(value)).toBeGreaterThanOrEqual(Number(slider.getAttribute('aria-valuemin')));
});

test('beside the view, thumbnails play the sub stream whatever the grid chose, and the choice comes back', async () => {
  const user = userEvent.setup();
  const { sockets, socketOf, gatePlays } = renderRoute();
  await gatePlays();
  const yard = screen.getByRole('figure', { name: 'Yard' });
  await user.click(within(yard).getByRole('radio', { name: 'Main' }));
  await socketOf('yard', 'main');

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  // The thumbnail is switched back to sub; its main, not shown yet, is let go.
  await waitFor(() => {
    expect(
      sockets.opened
        .filter((socket) => bare(socket.url) === `${LIVE}/yard/live/main`)
        .every((socket) => socket.closed),
    ).toBe(true);
  });
  // Its name is no link out of the view: the thumbnail is one target.
  expect(within(yard).queryByRole('link')).not.toBeInTheDocument();

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(within(yard).getByRole('radio', { name: 'Main' })).toBeChecked();
  });
  expect(within(yard).getByRole('link', { name: 'Yard' })).toBeInTheDocument();
});

test('the thumbnails are one stop for the keyboard, and the arrow keys move in them', async () => {
  const user = userEvent.setup();
  const { gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Hall large' }));
  await screen.findByRole('heading', { level: 2, name: 'Hall' });
  const current = screen.getByRole('button', { name: 'Hall, shown large' });
  expect(current).not.toHaveAttribute('tabindex', '-1');
  expect(screen.getByRole('button', { name: 'Show Yard large' })).toHaveAttribute('tabindex', '-1');

  act(() => {
    current.focus();
  });
  await user.keyboard('{ArrowDown}');
  expect(screen.getByRole('button', { name: 'Show Porch large' })).toHaveFocus();
  await user.keyboard('{ArrowUp}{ArrowUp}');
  expect(screen.getByRole('button', { name: 'Show Yard large' })).toHaveFocus();
  await user.keyboard('{Home}');
  expect(screen.getByRole('button', { name: 'Show Gate large' })).toHaveFocus();
  await user.keyboard('{End}');
  expect(screen.getByRole('button', { name: 'Show Orchard large' })).toHaveFocus();
  // Enter picks it.
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/orchard');
  });
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Orchard, shown large' })).toHaveFocus();
  });
});

test('the time scroller is a slider: live at the top, the past by the arrow keys plays the recording, Home is back to live', async () => {
  const user = userEvent.setup();
  const { gatePlays } = renderRoute();
  await gatePlays();
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  const scroller = await screen.findByRole('region', { name: 'Time' });
  const slider = within(scroller).getByRole('slider', { name: 'Time on the scale' });
  expect(slider).toHaveAttribute('aria-orientation', 'vertical');
  expect(slider.getAttribute('aria-valuetext')).toMatch(/^Live, /);
  expect(within(scroller).getByRole('button', { name: 'LIVE' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  // The mocked box serves the recordings index: the footage is drawn on the track.
  await waitFor(() => {
    expect(within(scroller).getAllByTestId('track').length).toBeGreaterThan(0);
  });

  act(() => {
    slider.focus();
  });
  const now = Number(slider.getAttribute('aria-valuenow'));
  await user.keyboard('{ArrowDown}');
  // One label step back: five minutes, at an hour on the scale.
  expect(now - Number(slider.getAttribute('aria-valuenow'))).toBeGreaterThan(4 * 60_000);
  expect(now - Number(slider.getAttribute('aria-valuenow'))).toBeLessThan(6 * 60_000);
  expect(slider.getAttribute('aria-valuetext')).toMatch(/^Playback, /);
  // The picture is the recording now, not the live one.
  const gate = screen.getByRole('figure', { name: 'Gate' });
  expect(gate).toHaveAttribute('data-mode', 'playback');
  expect(within(gate).getByText(/^Playback, /)).toBeInTheDocument();
  expect(within(gate).queryByText('Live')).not.toBeInTheDocument();
  expect(within(scroller).getByRole('button', { name: 'Back to live' })).toBeInTheDocument();

  // Zoom in and out are buttons.
  await user.click(within(scroller).getByRole('button', { name: 'Zoom in' }));
  await user.click(within(scroller).getByRole('button', { name: 'Zoom out' }));
  act(() => {
    slider.focus();
  });
  await user.keyboard('{Home}');
  await waitFor(() => {
    expect(slider.getAttribute('aria-valuetext')).toMatch(/^Live, /);
  });
  expect(within(scroller).getByRole('button', { name: 'LIVE' })).toBeInTheDocument();
  expect(gate).toHaveAttribute('data-mode', 'live');
});
