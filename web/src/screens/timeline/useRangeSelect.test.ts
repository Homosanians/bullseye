import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { TimeCell, type PlaybackView } from '../playback';
import { useRangeSelect } from './useRangeSelect';

/*
 * The clip range's session against a player that is only what the session reads and does: its
 * time, whether it plays or is paused, and its pause, play and seek. Leaving without a clip puts
 * back what was: the playhead, the zoom, and play or pause; leaving with one keeps the playhead.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const AT = NOW - 3 * 3_600_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

/** A player at `at`, playing or paused; its pause, play and seek act on it as the real one's do. */
function player(at: number, paused: boolean) {
  const time = new TimeCell();
  time.set(at);
  const state = { paused };
  const view = {
    time,
    get paused() {
      return state.paused;
    },
    get state() {
      return state.paused ? 'paused' : 'playing';
    },
    pause: vi.fn(() => {
      state.paused = true;
    }),
    togglePause: vi.fn(() => {
      state.paused = !state.paused;
    }),
    seek: vi.fn((timeMs: number) => {
      time.set(timeMs);
    }),
  };
  return { view, playback: view as unknown as PlaybackView, state };
}

function session(playback: PlaybackView, zoom = 3) {
  const setZoom = vi.fn();
  const hook = renderHook(() =>
    useRangeSelect({ playback, deviceId: 'gate', zoom, setZoom, footage: () => [] }),
  );
  return { hook, setZoom };
}

test('a playing picture is paused when a range begins, and plays again when it is cancelled', () => {
  const { view, playback, state } = player(AT, false);
  const { hook, setZoom } = session(playback);
  act(() => {
    hook.result.current.enter(AT);
  });
  expect(hook.result.current.range).toEqual({ startMs: AT - 30_000, endMs: AT + 30_000 });
  expect(view.pause).toHaveBeenCalledTimes(1);
  expect(state.paused).toBe(true);
  // A minute's range opens at the closest zoom.
  expect(setZoom).toHaveBeenLastCalledWith(0);

  act(() => {
    hook.result.current.cancel();
  });
  expect(hook.result.current.range).toBeNull();
  expect(state.paused).toBe(false);
  expect(view.togglePause).toHaveBeenCalledTimes(1);
  // The playhead had not moved: nothing is sought.
  expect(view.seek).not.toHaveBeenCalled();
  expect(setZoom).toHaveBeenLastCalledWith(3);
});

test('a paused picture whose playhead moved during the range goes back to it, still paused', () => {
  const { view, playback, state } = player(AT, true);
  const { hook } = session(playback);
  act(() => {
    hook.result.current.enter(AT);
  });
  // Already paused: the range does not pause it again.
  expect(view.pause).not.toHaveBeenCalled();
  // A tap on the scale during the range moves the playhead.
  act(() => {
    view.time.set(AT - 10 * 60_000);
  });
  act(() => {
    hook.result.current.cancel();
  });
  expect(view.seek).toHaveBeenCalledWith(AT);
  expect(view.time.value).toBe(AT);
  expect(state.paused).toBe(true);
  expect(view.togglePause).not.toHaveBeenCalled();
});

test('a clip made keeps the playhead where it is, and plays again what the range paused', () => {
  const { view, playback, state } = player(AT, false);
  const { hook, setZoom } = session(playback);
  act(() => {
    hook.result.current.enter(AT);
  });
  act(() => {
    view.time.set(AT - 10 * 60_000);
  });
  act(() => {
    hook.result.current.done();
  });
  expect(view.seek).not.toHaveBeenCalled();
  expect(view.time.value).toBe(AT - 10 * 60_000);
  expect(state.paused).toBe(false);
  expect(setZoom).toHaveBeenLastCalledWith(3);
});

test('the dialog is asked for only with a range, and goes with it', () => {
  const { playback } = player(AT, true);
  const { hook } = session(playback);
  act(() => {
    hook.result.current.ask();
  });
  expect(hook.result.current.asking).toBe(false);
  act(() => {
    hook.result.current.enter(AT);
  });
  act(() => {
    hook.result.current.ask();
  });
  expect(hook.result.current.asking).toBe(true);
  act(() => {
    hook.result.current.stopAsking();
  });
  expect(hook.result.current.asking).toBe(false);
  expect(hook.result.current.range).not.toBeNull();
  act(() => {
    hook.result.current.ask();
  });
  act(() => {
    hook.result.current.cancel();
  });
  expect(hook.result.current.asking).toBe(false);
});
