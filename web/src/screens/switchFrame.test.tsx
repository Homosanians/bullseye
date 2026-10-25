import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RETIRE_MS } from '../video/livePlayer';
import { RecordedPlayer } from '../video/recordedPlayer';
import { Live } from './Live';
import { withoutFollow } from './withoutFollow';

/*
 * A switch between HQ and LQ never passes through the tile's background (the owner's report of
 * 2026-10-25: grey between two videos). A recording that changes stream holds the last frame of
 * the old one on a canvas over the picture until the new one has a frame of its own
 * (recordedPlayer.test.ts says when that is), and the live tile's two videos overlap for longer
 * than the fade. The fade itself is CSS (screens.module.css), checked here as text.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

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
  picture.up = true;
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

/** Whether the videos have a decoded picture now (a new source has none until its first frame). */
const picture = { up: true };

/** A picture is decoded in every video, and a canvas can take a copy of it. */
function aPictureIsUp() {
  const draw = vi.fn();
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: draw,
  } as never);
  vi.spyOn(HTMLMediaElement.prototype, 'readyState', 'get').mockImplementation(() =>
    picture.up ? 4 : 0,
  );
  vi.spyOn(HTMLVideoElement.prototype, 'videoWidth', 'get').mockReturnValue(640);
  vi.spyOn(HTMLVideoElement.prototype, 'videoHeight', 'get').mockReturnValue(360);
  return draw;
}

type PlayerOptions = { holdPicture: (on: boolean) => void };

function renderRoute() {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  return render(
    <ApiContext value={createApiClient({ fetch: withoutFollow(box.fetch) })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={() => new Promise<ArrayBuffer>(() => undefined)}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const gate = () => screen.getByRole('figure', { name: 'Gate' });
const canvas = () => within(gate()).getByTestId<HTMLCanvasElement>('preview-hold');
const held = () => canvas().hasAttribute('data-held');

async function playing() {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  window.location.hash = `#/live/gate?at=${NOW - 80 * MINUTE}`;
  renderRoute();
  await waitFor(() => {
    expect(seek).toHaveBeenCalled();
  });
  await act(() => Promise.resolve());
  const optionsOf = (index: number) =>
    (seek.mock.contexts[index] as { options: PlayerOptions }).options;
  return { seek, stop, optionsOf };
}

test('choosing the other quality holds the old frame until the new stream has a frame, then lets it go', async () => {
  const draw = aPictureIsUp();
  const { seek, stop, optionsOf } = await playing();
  expect(held()).toBe(false);
  const first = seek.mock.calls.length;

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));

  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });
  // The frame is copied before the old player goes, and stays on the picture.
  expect(draw).toHaveBeenCalled();
  expect(held()).toBe(true);
  expect(stop).toHaveBeenCalled();
  await act(() => Promise.resolve());
  expect(held()).toBe(true);

  // The new stream has a frame: the player says so, and the old frame fades out (CSS) over it.
  act(() => {
    optionsOf(first).holdPicture(false);
  });
  expect(held()).toBe(false);

  // And back: held again, and let go again.
  await userEvent.click(screen.getByRole('radio', { name: /^High quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 2);
  });
  expect(held()).toBe(true);
  act(() => {
    optionsOf(first + 1).holdPicture(false);
  });
  expect(held()).toBe(false);
});

test('a second switch before the first has a frame keeps the first frame held', async () => {
  aPictureIsUp();
  const { seek } = await playing();
  const first = seek.mock.calls.length;

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });
  expect(held()).toBe(true);
  const copied = canvas().width;
  // The new source has no picture yet, and High is asked for already.
  picture.up = false;
  await userEvent.click(screen.getByRole('radio', { name: /^High quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 2);
  });

  expect(held()).toBe(true);
  expect(canvas().width).toBe(copied);
});

test('the copy is no bigger than the tile is shown, and is let go of after the hold', async () => {
  aPictureIsUp();
  vi.spyOn(HTMLCanvasElement.prototype, 'clientWidth', 'get').mockReturnValue(320);
  vi.spyOn(HTMLCanvasElement.prototype, 'clientHeight', 'get').mockReturnValue(180);
  const { seek, optionsOf } = await playing();
  const first = seek.mock.calls.length;

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });

  // 640 x 360 shown at 320 x 180 (a device pixel ratio of 1 in jsdom).
  expect(canvas().width).toBe(320);
  expect(canvas().height).toBe(180);
  act(() => {
    optionsOf(first).holdPicture(false);
  });
  expect(held()).toBe(false);
  await waitFor(() => {
    expect(canvas().width).toBe(0);
  });
  expect(canvas().height).toBe(0);
});

test('the frame is held before the old player is stopped, so that the tile paints it at once', async () => {
  aPictureIsUp();
  const { seek, stop } = await playing();
  const first = seek.mock.calls.length;
  const order: string[] = [];
  const canvas = within(gate()).getByTestId('preview-hold');
  const watch = new MutationObserver(() => {
    if (canvas.hasAttribute('data-held')) order.push('held');
  });
  watch.observe(canvas, { attributes: true });
  stop.mockImplementation(function (this: RecordedPlayer) {
    order.push(canvas.hasAttribute('data-held') ? 'stopped while held' : 'stopped first');
  });

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });

  expect(order[0]).toBe('stopped while held');
  watch.disconnect();
});

test('a stream that shows no frame leaves the old one held: the player tells when it gives up', async () => {
  aPictureIsUp();
  const { seek } = await playing();
  const first = seek.mock.calls.length;

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });
  await act(() => Promise.resolve());

  // Nothing said that the new picture is up (the view does not release by itself).
  expect(held()).toBe(true);
});

test('with no decoded picture to copy, nothing is held and nothing breaks', async () => {
  vi.spyOn(HTMLMediaElement.prototype, 'readyState', 'get').mockReturnValue(0);
  const { seek } = await playing();
  const first = seek.mock.calls.length;

  await userEvent.click(screen.getByRole('radio', { name: /^Low quality/ }));
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(first + 1);
  });

  expect(held()).toBe(false);
});

function css(path: string): string {
  return readFileSync(resolve(import.meta.dirname, path), 'utf8').replaceAll('\r\n', '\n');
}

test('the fade is a design-system token, and with reduced motion the picture is swapped in one step', () => {
  const tokens = css('../styles/tokens.css');
  const screens = css('./screens.module.css');
  const fade = /--motion-switch-fade:\s*(\d+)ms/.exec(tokens);

  expect(fade).not.toBeNull();
  expect(Number(fade?.[1])).toBe(150);
  expect(screens).toContain('transition:\n    opacity var(--motion-switch-fade) linear');
  expect(screens).toContain('animation: tile-switch-fade-in var(--motion-switch-fade) linear');
  // A hidden picture stays hidden whatever it animates, so showing it does not restart the fade.
  expect(screens).toMatch(/\.tileVideo\[data-hidden\] \{\s*opacity: 0 !important;/);
  // A held frame takes no click, and only the one held across a switch fades (a pause's goes at once).
  expect(screens).toMatch(/\.stageHold \{[^}]*pointer-events: none;/);
  expect(screens).not.toMatch(/\.stageHold \{[^}]*transition/);
  expect(screens).toMatch(/\.tile:not\(\[data-state='playing'\]\) \.stageHold \{\s*filter/);
  expect(screens).toMatch(
    /prefers-reduced-motion: reduce\) \{\s*\.stageHoldFade \{\s*transition: none;/,
  );
  expect(screens).toMatch(
    /prefers-reduced-motion: reduce\) \{\s*\.tileVideo\[data-front\]\[data-fade\] \{\s*animation: none;/,
  );
});

test('a live stream that is let go outlives the fade: the old video is released after it', () => {
  const tokens = css('../styles/tokens.css');
  const fade = Number(/--motion-switch-fade:\s*(\d+)ms/.exec(tokens)?.[1]);

  expect(RETIRE_MS).toBeGreaterThan(fade);
});
