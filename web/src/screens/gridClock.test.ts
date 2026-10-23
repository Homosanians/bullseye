import { describe, expect, test, vi } from 'vitest';
import {
  DRIFT_MS,
  MAX_LATENCY_MS,
  PENDING_GRACE_MS,
  SEEK_COOLDOWN_MS,
  SharedClock,
  driftTarget,
  footageAction,
  reconcile,
} from './gridClock';

const AT = Date.parse('2026-10-13T09:00:00Z');

function clockAt() {
  let now = 1_000_000;
  const clock = new SharedClock(() => now);
  return {
    clock,
    pass: (ms: number) => {
      now += ms;
    },
  };
}

describe('the shared clock', () => {
  test('stands at the moment picked until a first picture is there', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);

    pass(2000);

    expect(clock.status).toBe('pending');
    expect(clock.position()).toBe(AT);
  });

  test('runs from the first picture’s time, at the playback rate', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);
    clock.anchor(AT + 120);

    pass(1000);
    expect(clock.position()).toBe(AT + 1120);

    clock.setRate(4);
    pass(1000);
    expect(clock.position()).toBe(AT + 1120 + 4000);
  });

  test('takes only the first picture: a later one does not move it', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);
    clock.anchor(AT);
    pass(500);

    clock.anchor(AT + 10_000);

    expect(clock.position()).toBe(AT + 500);
  });

  test('runs from the moment picked when no picture comes in time', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);
    pass(PENDING_GRACE_MS - 1);
    clock.settle();
    expect(clock.status).toBe('pending');

    pass(1);
    clock.settle();

    expect(clock.status).toBe('running');
    expect(clock.position()).toBe(AT);
    pass(1000);
    expect(clock.position()).toBe(AT + 1000);
  });

  test('pauses where it stands and goes on from there', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);
    clock.anchor(AT);
    pass(2500);

    clock.pause();
    pass(10_000);
    expect(clock.paused).toBe(true);
    expect(clock.position()).toBe(AT + 2500);

    clock.resume();
    pass(500);
    expect(clock.position()).toBe(AT + 3000);
  });

  test('a moment picked while paused keeps it paused, there', () => {
    const { clock, pass } = clockAt();
    clock.start(AT);
    clock.anchor(AT);
    clock.pause();

    clock.start(AT + 60_000);
    pass(5000);

    expect(clock.paused).toBe(true);
    expect(clock.position()).toBe(AT + 60_000);
  });

  test('a new pick is a new generation, and says so to those who listen', () => {
    const { clock } = clockAt();
    const told = vi.fn();
    clock.subscribe(told);
    const before = clock.generation;

    clock.start(AT);

    expect(clock.generation).toBe(before + 1);
    expect(told).toHaveBeenCalledTimes(1);
  });
});

describe('the drift rule', () => {
  const base = {
    clockMs: AT + 10_000,
    pictureMs: AT + 10_000,
    playing: true,
    lastSeekAt: null,
    nowMs: 50_000,
    rate: 1,
    latencyMs: 0,
  };

  test('leaves a picture within the threshold alone', () => {
    expect(driftTarget({ ...base, pictureMs: base.clockMs - DRIFT_MS })).toBeNull();
    expect(driftTarget({ ...base, pictureMs: base.clockMs + DRIFT_MS })).toBeNull();
  });

  test('seeks a picture that fell behind or got ahead by more than the threshold to the clock', () => {
    expect(driftTarget({ ...base, pictureMs: base.clockMs - DRIFT_MS - 1 })).toBe(base.clockMs);
    expect(driftTarget({ ...base, pictureMs: base.clockMs + 2000 })).toBe(base.clockMs);
  });

  test('aims ahead by what the last start cost, but not by more than the cap', () => {
    const late = { ...base, pictureMs: base.clockMs - 2000 };

    expect(driftTarget({ ...late, latencyMs: 400 })).toBe(base.clockMs + 400);
    expect(driftTarget({ ...late, latencyMs: 60_000 })).toBe(base.clockMs + MAX_LATENCY_MS);
    expect(driftTarget({ ...late, latencyMs: 400, rate: 4 })).toBe(base.clockMs + 1600);
  });

  test('does not wait for the tile: the clock is what it is however far behind the picture is', () => {
    expect(driftTarget({ ...base, pictureMs: base.clockMs - 600_000 })).toBe(base.clockMs);
  });

  test('leaves a tile that is not playing alone: loading, caught up, failed, out of footage', () => {
    expect(driftTarget({ ...base, pictureMs: base.clockMs - 5000, playing: false })).toBeNull();
    expect(driftTarget({ ...base, pictureMs: null })).toBeNull();
  });

  test('leaves a tile that has just seeked alone until its fetch has had its time', () => {
    const late = { ...base, pictureMs: base.clockMs - 5000, lastSeekAt: base.nowMs - 100 };
    expect(driftTarget(late)).toBeNull();

    expect(driftTarget({ ...late, lastSeekAt: base.nowMs - SEEK_COOLDOWN_MS })).toBe(base.clockMs);
  });

  test('widens the threshold with the rate', () => {
    const off = { ...base, pictureMs: base.clockMs - 2 * DRIFT_MS };

    expect(driftTarget({ ...off, rate: 1 })).not.toBeNull();
    expect(driftTarget({ ...off, rate: 4 })).toBeNull();
  });
});

describe('a tile joining when its footage starts', () => {
  test('joins when the clock reaches footage, leaves where there is none', () => {
    expect(footageAction(true, false)).toBe('join');
    expect(footageAction(false, true)).toBe('leave');
  });

  test('does nothing where nothing changes', () => {
    expect(footageAction(true, true)).toBe('none');
    expect(footageAction(false, false)).toBe('none');
  });

  test('where the coverage does not say, the player decides: it joins, and is not stopped', () => {
    expect(footageAction(null, false)).toBe('join');
    expect(footageAction(null, true)).toBe('none');
  });

  test('a tile with footage from minute 5 joins when the clock gets there', () => {
    const spans = [{ from: AT + 5 * 60_000, to: AT + 9 * 60_000 }];
    const has = (ms: number) => spans.some((span) => ms >= span.from && ms < span.to);
    const { clock, pass } = clockAt();
    clock.start(AT);
    clock.anchor(AT);
    let running = false;
    const actions: string[] = [];

    for (let minute = 0; minute <= 10; minute += 1) {
      const action = footageAction(has(clock.position()), running);
      if (action === 'join') running = true;
      if (action === 'leave') running = false;
      actions.push(`${String(minute)}:${action}`);
      pass(60_000);
    }

    expect(actions.filter((entry) => !entry.endsWith('none'))).toEqual(['5:join', '9:leave']);
  });
});

describe('following the clock’s pause and speed', () => {
  test('pauses a tile that plays when the clock is paused, and resumes it when it is not', () => {
    expect(
      reconcile({ paused: true, rate: 1 }, { paused: false, speed: 1, canPause: true }),
    ).toEqual({ pause: true, resume: false, speed: null });
    expect(
      reconcile({ paused: false, rate: 1 }, { paused: true, speed: 1, canPause: true }),
    ).toEqual({ pause: false, resume: true, speed: null });
  });

  test('waits with a pause for a tile that has no picture yet', () => {
    expect(
      reconcile({ paused: true, rate: 1 }, { paused: false, speed: 1, canPause: false }).pause,
    ).toBe(false);
  });

  test('gives every tile the clock’s speed', () => {
    expect(
      reconcile({ paused: false, rate: 4 }, { paused: false, speed: 1, canPause: true }).speed,
    ).toBe(4);
  });
});
