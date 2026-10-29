import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { PtzMoveRequest } from '../../api/types';
import {
  MIN_GAP_MS,
  MIN_MOVE_MS,
  MOVE_TIMEOUT_MS,
  PtzHold,
  RAMP_MS,
  RESEND_MS,
  type PtzSender,
} from './ptzHold';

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

test('a press sends its move in the same call that sets it, with no timer in between', () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ tilt: 0.5 });
  expect(calls).toEqual(['move 0 0.5 0']);
});

test('a ten-second hold keeps the move going the whole time, with no Stop before the release, and the release stops it', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: -0.5 });
  await vi.advanceTimersByTimeAsync(10_000);
  expect(api.stop).not.toHaveBeenCalled();
  expect(calls.every((call) => call === 'move -0.5 0 0')).toBe(true);
  // Resent all the while (the server's watchdog needs one inside every second).
  expect(calls.length).toBeGreaterThanOrEqual(10_000 / RESEND_MS);
  hold.update({ pan: 0 });
  expect(calls.at(-1)).toBe('stop');
  await vi.advanceTimersByTimeAsync(5000);
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('letting go of a long press sends a Stop at once and ends the resending', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  // Longer than the shortest move, and long enough for one resend.
  await vi.advanceTimersByTimeAsync(Math.max(MIN_MOVE_MS, RESEND_MS));
  hold.update({ pan: 0, tilt: 0 });
  expect(calls.at(-1)).toBe('stop');
  await vi.advanceTimersByTimeAsync(5000);
  expect(api.move).toHaveBeenCalledTimes(2);
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('a tap moves the camera for the shortest move, then stops it', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: -0.4 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  expect(calls).toEqual(['move -0.4 0 0']);
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS - 1);
  expect(calls).toEqual(['move -0.4 0 0']);
  await vi.advanceTimersByTimeAsync(1);
  expect(calls).toEqual(['move -0.4 0 0', 'stop']);
});

test('a tap let go of before its move went out still sends the move, then the Stop', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  // Within the rate of the last move: its move had not gone out when it was let go.
  hold.update({ tilt: 0.4 });
  hold.release();
  expect(calls.at(-1)).toBe('move 0 0.4 0');
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  expect(calls.at(-1)).toBe('stop');
});

test('a key tapped faster than a timer can look still moves the camera, then stops it', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  // The pad sets the keys' vector and zeroes it in the same tick, as a quick keydown and keyup do.
  hold.update({ pan: -0.4, tilt: 0, zoom: 0 });
  hold.update({ pan: 0, tilt: 0, zoom: 0 });
  expect(calls).toEqual(['move -0.4 0 0']);
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  expect(calls).toEqual(['move -0.4 0 0', 'stop']);
});

test('a press held longer than the shortest move moves until it is let go', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ tilt: 0.4 });
  await vi.advanceTimersByTimeAsync(1500);
  expect(calls).not.toContain('stop');
  hold.release();
  expect(calls.at(-1)).toBe('stop');
});

test('pressing again within the shortest move goes on without a Stop between', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS / 2);
  hold.update({ pan: -1 });
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  expect(calls).not.toContain('stop');
  expect(calls.at(-1)).toBe('move -1 0 0');
});

test('a let-go Stop says so (the box keeps a tap moving), and an exit Stop does not', async () => {
  const stop = vi.fn<PtzSender['stop']>(() => Promise.resolve());
  const hold = new PtzHold({ move: vi.fn(() => Promise.resolve()), stop });
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  expect(stop).toHaveBeenLastCalledWith(true);

  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  hold.release({ now: true });
  expect(stop).toHaveBeenLastCalledWith(false);
});

test('a quick tap’s Stop waits for its move to answer, so that it cannot overtake it', async () => {
  let answer: () => void = () => undefined;
  const move = vi.fn<PtzSender['move']>(
    () =>
      new Promise<void>((resolve) => {
        answer = resolve;
      }),
  );
  const stop = vi.fn<PtzSender['stop']>(() => Promise.resolve());
  const hold = new PtzHold({ move, stop });
  hold.update({ pan: 1 });
  hold.update({ pan: 0 });
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS * 2);
  expect(stop).not.toHaveBeenCalled();
  answer();
  await vi.advanceTimersByTimeAsync(0);
  expect(stop).toHaveBeenCalledTimes(1);
});

test('an exit stops at once, however short the press', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release({ now: true });
  expect(calls).toEqual(['move 1 0 0', 'stop']);
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS * 2);
  expect(api.stop).toHaveBeenCalledTimes(1);
});

test('a Stop waits for the first move of a press no longer than that move is waited for', async () => {
  const stopped = vi.fn(() => Promise.resolve());
  // A move that never comes back.
  const api: PtzSender = { move: vi.fn(() => new Promise<never>(() => undefined)), stop: stopped };
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  hold.release();
  await vi.advanceTimersByTimeAsync(MOVE_TIMEOUT_MS - 1);
  expect(stopped).not.toHaveBeenCalled();
  await vi.advanceTimersByTimeAsync(1);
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

test('never more than one move per 100 ms, however fast the thumb moves', async () => {
  const stamps: number[] = [];
  const api: PtzSender = {
    move: vi.fn(() => {
      stamps.push(Date.now());
      return Promise.resolve();
    }),
    stop: vi.fn(() => Promise.resolve()),
  };
  const hold = new PtzHold(api);
  for (let at = 0; at < 2000; at += 10) {
    hold.update({ pan: (at % 100) / 200 + 0.1, tilt: 0.3 });
    await vi.advanceTimersByTimeAsync(10);
  }
  // 2 s at one every 120 ms, and the first one is at once.
  expect(stamps.length).toBeLessThanOrEqual(17);
  expect(stamps.length).toBeGreaterThanOrEqual(14);
  for (let i = 1; i < stamps.length; i += 1) {
    expect((stamps[i] ?? 0) - (stamps[i - 1] ?? 0)).toBeGreaterThanOrEqual(100);
  }
});

test('a tremble of the thumb that does not change the speed by a step sends nothing', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5, tilt: 0.3 });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.move).toHaveBeenCalledTimes(1);
  for (let i = 0; i < 20; i += 1) {
    hold.update({ pan: 0.5 + (i % 2 === 0 ? 0.01 : -0.01), tilt: 0.3 });
    await vi.advanceTimersByTimeAsync(MIN_GAP_MS);
  }
  // Only the resend of the held move every 300 ms, 2.4 s of it: eight.
  expect(vi.mocked(api.move).mock.calls.length).toBeLessThanOrEqual(9);
  const pans = vi.mocked(api.move).mock.calls.map((call) => call[0].pan);
  expect(pans.every((pan) => pan === 0.5)).toBe(true);
});

test('a change of direction goes out the moment the gap since the last move allows, when the move before it answered', async () => {
  const { api, calls } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  await vi.advanceTimersByTimeAsync(40);
  hold.update({ pan: -1 });
  await vi.advanceTimersByTimeAsync(MIN_GAP_MS - 41);
  expect(calls).toEqual(['move 1 0 0']);
  await vi.advanceTimersByTimeAsync(2);
  expect(calls).toEqual(['move 1 0 0', 'move -1 0 0']);
});

test('a change of direction waits for the move in flight and then goes at once, not at the next look of a timer', async () => {
  const answers: (() => void)[] = [];
  const move = vi.fn<PtzSender['move']>(
    () =>
      new Promise<void>((resolve) => {
        answers.push(resolve);
      }),
  );
  const hold = new PtzHold({ move, stop: vi.fn(() => Promise.resolve()) });
  hold.update({ pan: 1 });
  await vi.advanceTimersByTimeAsync(0);
  expect(move).toHaveBeenCalledTimes(1);

  // The camera takes 700 ms to answer; the thumb turns meanwhile.
  await vi.advanceTimersByTimeAsync(700);
  hold.update({ pan: -1 });
  await vi.advanceTimersByTimeAsync(300);
  expect(move).toHaveBeenCalledTimes(1);
  answers[0]?.();
  await vi.advanceTimersByTimeAsync(0);
  expect(move).toHaveBeenCalledTimes(2);
  expect(move.mock.calls[1]?.[0].pan).toBe(-1);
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
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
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
  // Pressed again within the shortest move: no Stop between the two.
  expect(api.stop).toHaveBeenCalledTimes(0);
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

test('an exit while the first move has not answered leaves no timer behind', async () => {
  const api: PtzSender = {
    move: vi.fn(() => new Promise<unknown>(() => undefined)),
    stop: vi.fn(() => Promise.resolve()),
  };
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5 });
  expect(api.move).toHaveBeenCalledTimes(1);
  hold.release({ now: true });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.stop).toHaveBeenCalledTimes(1);
  expect(vi.getTimerCount()).toBe(0);
});

test('the cap on the wait for the first move is cleared as soon as that move answers', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5 });
  await vi.advanceTimersByTimeAsync(0);
  // Only the resend is left: the first move answered, so the one-second cap on its wait is gone.
  expect(vi.getTimerCount()).toBe(1);
  hold.release({ now: true });
});

/** What a press makes the camera do: the time from its first move to its Stop, and the pan speed it moved at meanwhile, weighted by time. */
async function pressFor(pressMs: number, speed: number) {
  const sent: { at: number; pan: number }[] = [];
  const stopped: { at: number | null } = { at: null };
  const api: PtzSender = {
    move: vi.fn((request: PtzMoveRequest) => {
      sent.push({ at: Date.now(), pan: request.pan ?? 0 });
      return Promise.resolve();
    }),
    stop: vi.fn(() => {
      stopped.at ??= Date.now();
      return Promise.resolve();
    }),
  };
  const hold = new PtzHold(api);
  hold.update({ pan: speed }, { ramp: true });
  await vi.advanceTimersByTimeAsync(pressMs);
  hold.update({ pan: 0 });
  await vi.advanceTimersByTimeAsync(2000);
  const start = sent[0]?.at ?? 0;
  const end = stopped.at ?? start;
  let travel = 0;
  sent.forEach((move, index) => {
    const until = Math.min(sent[index + 1]?.at ?? end, end);
    travel += Math.max(0, until - move.at) * move.pan;
  });
  return { movedMs: end - start, firstSpeed: sent[0]?.pan ?? 0, travel: travel / 1000 };
}

test('a 50 ms tap of a button moves for 100 ms at the slow start speed, a tenth of what the 400 ms floor at button speed moved', async () => {
  const tap = await pressFor(50, 0.5);

  expect(tap.movedMs).toBe(MIN_MOVE_MS);
  expect(MIN_MOVE_MS).toBe(100);
  expect(tap.firstSpeed).toBeCloseTo(0.2);
  // The 400 ms floor at button speed 0.5 was 0.2 speed-seconds of travel.
  expect(tap.travel).toBeCloseTo(0.02);
});

test('a button held past the ramp reaches its full speed at the first resend', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5 }, { ramp: true });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.move).toHaveBeenLastCalledWith(
    expect.objectContaining({ pan: 0.2 }),
    expect.any(AbortSignal),
  );
  // The ramp ends a little before the first resend, which carries the full speed.
  expect(RAMP_MS).toBeLessThan(RESEND_MS);
  await vi.advanceTimersByTimeAsync(RESEND_MS);
  expect(api.move).toHaveBeenLastCalledWith(
    expect.objectContaining({ pan: 0.5 }),
    expect.any(AbortSignal),
  );
  hold.release({ now: true });
});

test('the slow start never goes below the slowest button speed, and the joystick has none', async () => {
  const { api } = sender();
  const slow = new PtzHold(api);
  slow.update({ tilt: -0.1 }, { ramp: true });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.move).toHaveBeenLastCalledWith(
    expect.objectContaining({ tilt: -0.1 }),
    expect.any(AbortSignal),
  );
  slow.release({ now: true });

  const stick = new PtzHold(api);
  stick.update({ pan: 0.5 });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.move).toHaveBeenLastCalledWith(
    expect.objectContaining({ pan: 0.5 }),
    expect.any(AbortSignal),
  );
  stick.release({ now: true });
});

test('muted for a calibration, a release sends no Stop, and unmuted it does again', async () => {
  const { api } = sender();
  const hold = new PtzHold(api);
  hold.update({ pan: 0.5 });
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  hold.mute(true);
  hold.release({ now: true });
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  expect(api.stop).not.toHaveBeenCalled();

  hold.mute(false);
  hold.update({ pan: 0.5 });
  await vi.advanceTimersByTimeAsync(MIN_MOVE_MS);
  hold.release({ now: true });
  await vi.advanceTimersByTimeAsync(0);
  expect(api.stop).toHaveBeenCalledTimes(1);
});
