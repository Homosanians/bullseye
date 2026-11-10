import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore, type ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Coverage } from '../api/types';
import { StillLoaderContext, type StillLoader, type StillResult } from '../search/stills';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer } from '../video/recordedPlayer';
import { Live } from './Live';
import { PictureHold } from './playback';
import { withoutFollow } from './withoutFollow';

/*
 * 32×, 64× and 128× in the one-camera view: no browser decodes that fast, so
 * the picture is a walk of keyframes from the box's stills of the low quality stream; the video's
 * player is stopped meanwhile, and takes over again from the walk's moment below 32×.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;
const AT = NOW - 3 * HOUR;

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
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  // jsdom draws nothing: a keyframe is drawn over the last on a canvas (`HeldPicture`).
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: () => undefined,
  } as unknown as CanvasRenderingContext2D);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

const pending = () => new Promise<ArrayBuffer>(() => undefined);

/** A box whose keyframes are every 2 s: each still is of the keyframe at or before its moment. */
function fakeStills() {
  const asked: { at: number; stream: string }[] = [];
  // Only `loadOwn`: the walk's pictures never go among those the app keeps for the strip and Search.
  const loader = {
    loadOwn: (url: string): Promise<StillResult> => {
      const query = new URLSearchParams(url.split('?')[1]);
      const at = Number(query.get('at'));
      asked.push({ at, stream: query.get('stream') ?? '' });
      const keyframe = at - (at % 2000);
      return Promise.resolve({
        kind: 'picture',
        url: `still:${String(keyframe)}`,
        keyframeAt: keyframe,
      });
    },
  } as unknown as StillLoader;
  return { asked, loader };
}

/** The coverage with no low quality footage from `fromMs` to `toMs`: only high quality was kept there. */
const subHole =
  (fromMs: number, toMs: number) =>
  (path: string, body: unknown): unknown => {
    if (!path.includes('/coverage')) return body;
    const coverage = body as Coverage;
    return {
      ...coverage,
      streams: coverage.streams.map((stream) =>
        stream.role !== 'sub'
          ? stream
          : {
              ...stream,
              ranges: stream.ranges.flatMap((range) => {
                const start = Date.parse(range.start);
                const end = Date.parse(range.end);
                if (end <= fromMs || start >= toMs) return [range];
                return [
                  ...(start < fromMs
                    ? [{ start: range.start, end: new Date(fromMs).toISOString() }]
                    : []),
                  ...(end > toMs ? [{ start: new Date(toMs).toISOString(), end: range.end }] : []),
                ];
              }),
            },
      ),
    };
  };

function renderAt(stills: StillLoader, at = AT, change?: (path: string, body: unknown) => unknown) {
  window.location.hash = `#/live/gate?at=${String(at)}`;
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await withoutFollow(box.fetch)(input, init);
    if (!change || !response.ok) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, body)), {
      status: response.status,
      headers: response.headers,
    });
  };
  const wrap = (children: ReactNode) => (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <StillLoaderContext value={stills}>{children}</StillLoaderContext>
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>
  );
  return render(wrap(<LiveRoute />));
}

async function openBar(stills: StillLoader, change?: (path: string, body: unknown) => unknown) {
  renderAt(stills, AT, change);
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await within(screen.getByRole('figure', { name: 'Gate' })).findByText(/^Playback, /);
  return bar;
}

async function pickSpeed(bar: HTMLElement, from: string, to: string) {
  const user = userEvent.setup();
  await user.hover(
    within(bar).getByRole('button', {
      name: `Playback speed, ${from} (hold or press Up for speeds)`,
    }),
  );
  await user.click(await screen.findByRole('menuitemradio', { name: to }));
  await user.unhover(
    within(bar).getByRole('button', {
      name: `Playback speed, ${to} (hold or press Up for speeds)`,
    }),
  );
}

const keyframePicture = () => screen.queryByTestId('keyframe-picture');
const shownAt = () => Number(keyframePicture()?.getAttribute('data-picture')?.split(':')[1]);

test('the speed menu goes to 128× on a computer', async () => {
  const user = userEvent.setup();
  const bar = await openBar(fakeStills().loader);
  await user.hover(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  );
  const menu = await screen.findByRole('menu', { name: 'Playback speed' });
  expect(
    within(menu)
      .getAllByRole('menuitemradio')
      .map((item) => item.textContent),
  ).toEqual(['0.25×', '0.5×', '1×', '2×', '4×', '8×', '16×', '32×', '64×', '128×']);
});

test('64× stops the video and walks the keyframes of the low quality stream, about 64 s a second', async () => {
  const stills = fakeStills();
  const bar = await openBar(stills.loader);
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const video = screen.getByLabelText('Recording of Gate');
  const began = performance.now();

  await pickSpeed(bar, '1×', '64×');

  expect(stop).toHaveBeenCalled();
  await waitFor(() => {
    expect(keyframePicture()).toBeInTheDocument();
  });
  const first = shownAt();
  expect(first).toBeGreaterThanOrEqual(AT - 2000);
  // No video plays meanwhile, and no element was asked for more than a browser takes.
  expect(seek).not.toHaveBeenCalled();
  expect((video as HTMLVideoElement).playbackRate).toBeLessThanOrEqual(16);
  expect(stills.asked.every((each) => each.stream === 'sub')).toBe(true);

  await act(() => new Promise((resolve) => setTimeout(resolve, 600)));

  // Half a second or so at 64×: well over 20 s of footage, in pictures that only go forward.
  await waitFor(() => {
    expect(shownAt() - first).toBeGreaterThanOrEqual(20_000);
  });
  // Never ahead of 64× the time that passed, but for the few steps asked for ahead.
  const moments = stills.asked.map((each) => each.at);
  expect(Math.max(...moments) - AT).toBeLessThanOrEqual(64 * (performance.now() - began) + 30_000);
  expect(within(bar).getByRole('button', { name: 'Pause' })).toBeInTheDocument();
});

test('back to 16× the video plays on from the walk’s moment, the last keyframe held until it has a picture', async () => {
  const stills = fakeStills();
  const bar = await openBar(stills.loader);
  await pickSpeed(bar, '1×', '64×');
  await waitFor(() => {
    expect(keyframePicture()).toBeInTheDocument();
  });
  await act(() => new Promise((resolve) => setTimeout(resolve, 300)));
  const walked = shownAt();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const hold = vi.spyOn(PictureHold.prototype, 'set');
  const before = performance.now();

  await pickSpeed(bar, '64×', '16×');

  // The keyframe on screen (the last one shown) is the picture held, not the video's old frame.
  const held = hold.mock.calls.find(([on, , from]) => on && from !== undefined)?.[2];
  expect(held).toBeInstanceOf(HTMLImageElement);
  expect(Number(held?.getAttribute('src')?.split(':')[1])).toBeGreaterThanOrEqual(walked);
  expect(keyframePicture()).not.toBeInTheDocument();
  expect(seek).toHaveBeenCalledTimes(1);
  // From where the walk was: no further than 64× the time the pick took, and not back.
  const resumed = seek.mock.calls[0]?.[0] ?? 0;
  expect(resumed).toBeGreaterThanOrEqual(walked);
  expect(resumed - walked).toBeLessThanOrEqual(64 * (performance.now() - before) + 2000);
  expect(setRate).toHaveBeenLastCalledWith(16);
});

test('paused at 64× the clock stands; a frame step hands over to the video, paused; play walks again', async () => {
  const stills = fakeStills();
  const user = userEvent.setup();
  const bar = await openBar(stills.loader);
  await pickSpeed(bar, '1×', '64×');
  await waitFor(() => {
    expect(keyframePicture()).toBeInTheDocument();
  });

  await user.click(within(bar).getByRole('button', { name: 'Pause' }));
  const standing = stills.asked.length;
  await act(() => new Promise((resolve) => setTimeout(resolve, 300)));
  expect(stills.asked.length).toBe(standing);

  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await user.keyboard('.');
  expect(keyframePicture()).not.toBeInTheDocument();
  expect(pause).toHaveBeenCalled();
  expect(seek).toHaveBeenCalled();

  // Played again at 64×, the walk takes over from the video's moment.
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  await user.keyboard(' ');
  expect(stop).toHaveBeenCalled();
  await waitFor(() => {
    expect(keyframePicture()).toBeInTheDocument();
  });
});

test('where only high quality was kept the walk takes its stills from it, and does not jump the stretch', async () => {
  const stills = fakeStills();
  const holeFrom = AT + 5_000;
  const holeTo = AT + 10 * 60_000;
  const bar = await openBar(stills.loader, subHole(holeFrom, holeTo));
  // The coverage is held before the speed is picked.
  await act(() => new Promise((resolve) => setTimeout(resolve, 200)));

  await pickSpeed(bar, '1×', '64×');
  await act(() => new Promise((resolve) => setTimeout(resolve, 400)));

  const inStretch = stills.asked.filter((each) => each.at >= holeFrom && each.at < holeTo);
  expect(inStretch.length).toBeGreaterThan(0);
  expect(inStretch.every((each) => each.stream === 'main')).toBe(true);
  expect(
    stills.asked.filter((each) => each.at < holeFrom).every((each) => each.stream === 'sub'),
  ).toBe(true);
});

test('back in the grid from a camera at 64×, the grid stays at 16× or below, and its click goes to 16×', async () => {
  const bar = await openBar(fakeStills().loader);
  await pickSpeed(bar, '1×', '64×');

  act(() => {
    window.location.hash = `#/live?at=${String(AT)}`;
  });

  const grid = await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  const speed = await within(grid).findByRole('button', { name: /^Playback speed, / });
  expect(speed.getAttribute('aria-label')).toMatch(/, (0\.25|0\.5|1|2|4|8|16)× /);
  // The 64× remembered by the one-camera view is the grid's 16×.
  expect(speed.getAttribute('title')).toMatch(/click for (1|16)×/);
});
