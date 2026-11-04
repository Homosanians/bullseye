import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { RecordedSegment } from '../api/types';
import { PREVIEW_DWELL_MS, resetPreviewForTests } from './hoverPreview';
import { StillImage } from './StillImage';
import { STILL_AT_HEADER, StillLoader, StillLoaderContext } from './stills';
import { PREVIEW_LONG_PRESS_MS, useHoverPreview } from './useHoverPreview';

/** Every recorded player the previews built, and whether each was stopped. */
const players = vi.hoisted(() => ({
  made: [] as { seeks: number[]; rate: number; stopped: boolean }[],
}));
vi.mock('../video/recordedPlayer', async (original) => {
  const actual = await original<typeof import('../video/recordedPlayer')>();
  class FakePlayer {
    private readonly mine = { seeks: [] as number[], rate: 1, stopped: false };
    constructor() {
      players.made.push(this.mine);
    }
    seek(ms: number) {
      this.mine.seeks.push(ms);
      return Promise.resolve();
    }
    setRate(rate: number) {
      this.mine.rate = rate;
    }
    stop() {
      this.mine.stopped = true;
    }
  }
  return { ...actual, RecordedPlayer: FakePlayer };
});

const START = Date.parse('2026-10-24T11:00:00Z');
const iso = (ms: number) => new Date(ms).toISOString();

/** The item at `index`, which the test expects to be there. */
function at<T>(list: readonly T[], index: number): T {
  const item = list[index];
  if (item === undefined) throw new Error(`nothing at ${String(index)}`);
  return item;
}

const api = {
  listSegments: () =>
    Promise.resolve<RecordedSegment[]>([
      { start: iso(START), durationMs: 600_000, sizeBytes: 1, open: false, audio: null },
    ]),
  segmentUrl: () => '/segment',
} as unknown as ApiClient;

const loader = () =>
  new StillLoader({
    fetch: () =>
      Promise.resolve({
        status: 200,
        headers: { get: (name: string) => (name === STILL_AT_HEADER ? String(START) : null) },
        blob: () => Promise.resolve(new Blob(['jpeg'])),
      }),
  });

const opened = vi.fn<(name: string) => void>();

function Picture({ name, endMs }: { name: string; endMs: number }) {
  const preview = useHoverPreview({ cameraId: 'gate', start: iso(START), end: iso(endMs) });
  return (
    <button
      type="button"
      aria-label={name}
      {...preview.handlers}
      onClick={() => {
        opened(name);
      }}
    >
      <StillImage
        cameraName="Gate"
        time="11:00:00"
        still={{ url: `/still/${name}`, atMs: START }}
        preview={preview.clip}
      />
    </button>
  );
}

function renderPictures(...names: string[]) {
  const view = render(
    <ApiContext value={api}>
      <StillLoaderContext value={loader()}>
        {names.map((name) => (
          <Picture key={name} name={name} endMs={START + 60_000} />
        ))}
      </StillLoaderContext>
    </ApiContext>,
  );
  return view;
}

const videos = () => document.querySelectorAll('video[data-preview-video]');

async function pictures(count: number) {
  // The stills come in with real timers; the dwell then runs on fake ones.
  expect(await screen.findAllByRole('img')).toHaveLength(count);
  vi.useFakeTimers();
}

async function wait(ms: number) {
  await act(async () => {
    vi.advanceTimersByTime(ms);
    await Promise.resolve();
  });
}

function reduceMotion(reduce: boolean) {
  vi.stubGlobal(
    'matchMedia',
    (query: string) =>
      ({
        matches: reduce && query.includes('reduce'),
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
      }) as unknown as MediaQueryList,
  );
}

beforeEach(() => {
  players.made.length = 0;
  opened.mockClear();
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: () => 'blob:still', revokeObjectURL: () => undefined }),
  );
  reduceMotion(false);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  resetPreviewForTests();
});

test('a dwell on a picture starts one preview over it, of the event at its rate', async () => {
  renderPictures('one');
  await pictures(1);
  fireEvent.pointerEnter(screen.getByRole('button', { name: 'one' }), { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS - 50);
  expect(videos()).toHaveLength(0);
  await wait(50);
  expect(videos()).toHaveLength(1);
  // Over the still, which stays: the video shows nothing until its first frame.
  const video = at([...videos()], 0);
  expect(video.closest('[data-still="picture"]')).not.toBeNull();
  expect(video).not.toHaveAttribute('data-shown');
  // Silent: a hover makes no noise, and browsers refuse autoplay with sound.
  expect((video as HTMLVideoElement).muted).toBe(true);
  expect(screen.getByRole('img')).toBeInTheDocument();
  expect(players.made).toHaveLength(1);
  expect(at(players.made, 0).seeks).toEqual([START]);
  // 60 s of action loops at 8×.
  expect(at(players.made, 0).rate).toBe(8);
});

test('moving away stops the preview and frees its player at once', async () => {
  renderPictures('one');
  await pictures(1);
  const host = screen.getByRole('button', { name: 'one' });
  fireEvent.pointerEnter(host, { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS);
  expect(videos()).toHaveLength(1);
  fireEvent.pointerLeave(host, { pointerType: 'mouse' });
  await wait(0);
  expect(videos()).toHaveLength(0);
  expect(at(players.made, 0).stopped).toBe(true);
});

test('leaving before the dwell starts nothing', async () => {
  renderPictures('one');
  await pictures(1);
  const host = screen.getByRole('button', { name: 'one' });
  fireEvent.pointerEnter(host, { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS / 2);
  fireEvent.pointerLeave(host, { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS);
  expect(videos()).toHaveLength(0);
  expect(players.made).toHaveLength(0);
});

test('a second picture’s preview replaces the first: one video in the whole page', async () => {
  renderPictures('one', 'two');
  await pictures(2);
  fireEvent.pointerEnter(screen.getByRole('button', { name: 'one' }), { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS);
  // The keyboard's focus on another picture previews it.
  const two = screen.getByRole('button', { name: 'two' });
  act(() => {
    two.focus();
  });
  await wait(PREVIEW_DWELL_MS);
  expect(videos()).toHaveLength(1);
  expect(two.querySelector('video')).not.toBeNull();
  expect(players.made).toHaveLength(2);
  expect(at(players.made, 0).stopped).toBe(true);
  expect(at(players.made, 1).stopped).toBe(false);
});

test('a press opens the event: the preview stops', async () => {
  renderPictures('one');
  await pictures(1);
  const host = screen.getByRole('button', { name: 'one' });
  fireEvent.pointerEnter(host, { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS);
  fireEvent.click(host);
  await wait(0);
  expect(videos()).toHaveLength(0);
});

test('under reduced motion there is no preview, the still only', async () => {
  reduceMotion(true);
  renderPictures('one');
  await pictures(1);
  fireEvent.pointerEnter(screen.getByRole('button', { name: 'one' }), { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS * 2);
  expect(videos()).toHaveLength(0);
  expect(players.made).toHaveLength(0);
});

test('a long press on a touch screen previews, and its lift opens nothing', async () => {
  renderPictures('one');
  await pictures(1);
  const host = screen.getByRole('button', { name: 'one' });
  fireEvent.pointerDown(host, { pointerType: 'touch', pointerId: 1 });
  await wait(PREVIEW_LONG_PRESS_MS);
  expect(videos()).toHaveLength(1);
  fireEvent.pointerUp(host, { pointerType: 'touch', pointerId: 1 });
  fireEvent.pointerLeave(host, { pointerType: 'touch' });
  fireEvent.click(host);
  await wait(0);
  expect(opened).not.toHaveBeenCalled();
  expect(videos()).toHaveLength(1);
  // A touch anywhere else stops it.
  fireEvent.pointerDown(document.body, { pointerType: 'touch', pointerId: 2 });
  await wait(0);
  expect(videos()).toHaveLength(0);
  expect(at(players.made, 0).stopped).toBe(true);
});

test('a hover and then the focus on one picture start one preview, which leaves nothing behind', async () => {
  renderPictures('one');
  await pictures(1);
  // Only now: the stills wait for an observer of their own to load.
  const observers = { made: 0, disconnected: 0 };
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor() {
        observers.made += 1;
      }
      observe() {
        return undefined;
      }
      disconnect() {
        observers.disconnected += 1;
      }
    },
  );
  const added = vi.spyOn(document, 'addEventListener');
  const removed = vi.spyOn(document, 'removeEventListener');
  const presses = (spy: typeof added) =>
    spy.mock.calls.filter(([type]) => type === 'pointerdown').length;
  const host = screen.getByRole('button', { name: 'one' });
  fireEvent.pointerEnter(host, { pointerType: 'mouse' });
  await wait(PREVIEW_DWELL_MS);
  // The keyboard reaches the same picture while it previews (jsdom keeps no focus-visible state).
  const matches = Element.prototype.matches.bind(host);
  vi.spyOn(host, 'matches').mockImplementation(
    (selector) => selector === ':focus-visible' || matches(selector),
  );
  act(() => {
    host.focus();
  });
  await wait(PREVIEW_DWELL_MS);
  expect(videos()).toHaveLength(1);
  act(() => {
    host.blur();
  });
  await wait(0);
  expect(videos()).toHaveLength(0);
  expect(presses(removed)).toBe(presses(added));
  expect(observers.disconnected).toBe(observers.made);
  added.mockRestore();
  removed.mockRestore();
});
