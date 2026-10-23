import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { PtzMoveRequest } from '../../api/types';
import { MIN_GAP_MS, MOVE_TIMEOUT_MS, PtzHold, RESEND_MS, type PtzSender } from './ptzHold';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

function sender() {
  const calls: string[] = [];
  const api: PtzSender = {
    move: vi.fn((request: PtzMoveRequest) => {
      calls.push(`move ${String(request.pan)} ${String(request.tilt)} ${String(request.zoom)}`);
      return Promise.resolve();
    }),
    stop: vi.fn(() => {
      calls.push('stop');
      return Promise.resolve();
    }),
  };
  return { api, calls };
}

test('a held pad sends a move at once and resends it every 300 ms with a one-second timeout', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5, tilt: -0.2 });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.move).toHaveBeenCalledTimes(1);
  expect(api.move).toHaveBeenLastCalledWith(
    {
      pan: 0.5,
      tilt: -0.2,
      zoom: 0,
      timeoutMs: MOVE_TIMEOUT_MS,
    },
    expect.any(AbortSignal),
  );
  await vi.advanceTimersByTimeAsync(RESEND_MS);
  expect(api.move).toHaveBeenCalledTimes(2);
  await vi.advanceTimersByTimeAsync(RESEND_MS * 2);
  expect(api.move).toHaveBeenCalledTimes(4);
  expect(api.stop).not.toHaveBeenCalled();
});

test('letting go sends a Stop at once and ends the resending', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.update({ pan: 0, tilt: 0 });
  expect(calls).toEqual(['move 1 0 0', 'stop']);
  await vi.advanceTimersByTimeAsync(5000);
  expect(api.move).toHaveBeenCalledTimes(1);
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('a Stop does not wait for a move that has not answered', async () => {
  const stopped = vi.fn(() => Promise.resolve());
  // A move that never comes back.
  const api: PtzSender = { move: vi.fn(() => new Promise<never>(() => undefined)), stop: stopped };
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  expect(stopped).toHaveBeenCalledTimes(1);
});

test('a Stop with nothing held sends nothing', () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.release();
  hold.update({ pan: 0 });
  expect(api.stop).not.toHaveBeenCalled();
  expect(api.move).not.toHaveBeenCalled();
});

test('never more than four moves a second, however fast the thumb moves', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  for (let at = 0; at < 2000; at += 10) {
    hold.update({ pan: (at % 100) / 200 + 0.1, tilt: 0.3 });
    await vi.advanceTimersByTimeAsync(10);
  }
  // 2 s at 4 a second, and the first one is at once.
  expect(vi.mocked(api.move).mock.calls.length).toBeLessThanOrEqual(9);
  expect(vi.mocked(api.move).mock.calls.length).toBeGreaterThanOrEqual(7);
});

test('the latest vector is the one sent when the rate lets it go', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.2 });
  await vi.advanceTimersByTimeAsync(0);
  hold.update({ pan: 0.4 });
  hold.update({ pan: 0.9 });
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  expect(vi.mocked(api.move).mock.calls.at(-1)?.[0].pan).toBe(0.9);
});

test('the pad and the zoom each set their own part, and the camera stops when both are let go', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.update({ zoom: 0.5 });
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  expect(calls.at(-1)).toBe('move 1 0 0.5');
  hold.update({ pan: 0 });
  expect(calls.at(-1)).not.toBe('stop');
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  expect(calls.at(-1)).toBe('move 0 0 0.5');
  hold.update({ zoom: 0 });
  expect(calls.at(-1)).toBe('stop');
});

test('a move the box refuses ends the hold, tells who asked, and sends a best-effort Stop', async () => {
  const failures: unknown[] = [];
  const refusal = new Error('busy');
  const api: PtzSender = {
    move: vi.fn(() => Promise.reject(refusal)),
    stop: vi.fn(() => Promise.reject(new Error('also busy'))),
  };
  const hold = new PtzHold(api);
  hold.onFailure((error) => {
    failures.push(error);
  });
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  // The Stop's own failure is not reported: only the refusal is.
  expect(failures).toEqual([refusal]);
  expect(hold.active).toBe(false);
  expect(api.stop).toHaveBeenCalledTimes(1);
  await vi.advanceTimersByTimeAsync(2000);
  expect(api.move).toHaveBeenCalledTimes(1);
});

test('a refusal that arrives after a newer hold began does not end it', async () => {
  let refuse: (error: Error) => void = () => undefined;
  const move = vi
    .fn<PtzSender['move']>()
    .mockImplementationOnce(
      () =>
        new Promise<never>((_resolve, reject) => {
          refuse = reject;
        }),
    )
    .mockResolvedValue(undefined);
  const api: PtzSender = { move, stop: vi.fn(() => Promise.resolve()) };
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  hold.update({ pan: -1 });
  refuse(new Error('late'));
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  expect(hold.active).toBe(true);
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('a slow server gets one move at a time, and a Stop goes out at once behind it', async () => {
  const move = vi.fn<PtzSender['move']>(() => new Promise<never>(() => undefined));
  const api: PtzSender = { move, stop: vi.fn(() => Promise.resolve()) };
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(3000);
  expect(move).toHaveBeenCalledTimes(1);
  hold.update({ pan: 0 });
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('every move carries a one-second abort signal', async () => {
  const move = vi.fn<PtzSender['move']>(() => Promise.resolve());
  const hold = new PtzHold({ move, stop: vi.fn(() => Promise.resolve()) });
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  expect(move.mock.calls[0]?.[1]).toBeInstanceOf(AbortSignal);
});

test('a press soon after a Stop waits out the rate before it moves', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  hold.update({ pan: -1 });
  expect(api.move).toHaveBeenCalledTimes(1);
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  expect(api.move).toHaveBeenCalledTimes(2);
});
