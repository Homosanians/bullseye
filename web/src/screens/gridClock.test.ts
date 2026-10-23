import { describe, expect, test, vi } from 'vitest';
import {
  BACKOFF_RESET_MS,
  CorrectionBackoff,
  CorrectionBudget,
  MAX_COOLDOWN_MS,
  MAX_CORRECTIONS_PER_TICK,
  TICK_MS,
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

describe('the backoff of a tile that keeps falling behind', () => {
  test('doubles the wait after each correction in a row, up to ten seconds', () => {
    const backoff = new CorrectionBackoff();
    const waits: number[] = [backoff.cooldownMs];
    for (let i = 0; i < 6; i += 1) {
      backoff.corrected();
      waits.push(backoff.cooldownMs);
    }

    expect(waits).toEqual([
      SEEK_COOLDOWN_MS,
      1500,
      3000,
      6000,
      MAX_COOLDOWN_MS,
      MAX_COOLDOWN_MS,
      MAX_COOLDOWN_MS,
    ]);
  });

  test('starts again after five seconds within the threshold, and not before', () => {
    const backoff = new CorrectionBackoff();
    backoff.corrected();
    backoff.corrected();
    backoff.within(1000);
    backoff.within(1000 + BACKOFF_RESET_MS - 1);
    expect(backoff.cooldownMs).toBe(3000);

    backoff.within(1000 + BACKOFF_RESET_MS);

    expect(backoff.cooldownMs).toBe(SEEK_COOLDOWN_MS);
  });

  test('a stretch within the threshold that is broken by a miss does not count', () => {
    const backoff = new CorrectionBackoff();
    backoff.corrected();
    backoff.corrected();
    backoff.within(0);
    backoff.off();
    backoff.within(4000);
    backoff.within(4000 + BACKOFF_RESET_MS - 1);

    expect(backoff.cooldownMs).toBe(3000);
  });
});

describe('a grid of tiles that cannot keep up', () => {
  test('the budget lets two corrections through in a tick, and the next tick two more', () => {
    let now = 0;
    const budget = new CorrectionBudget(() => now);

    const first = [budget.claim(), budget.claim(), budget.claim(), budget.claim()];
    now += TICK_MS;
    const second = [budget.claim(), budget.claim(), budget.claim()];

    expect(first).toEqual([true, true, false, false]);
    expect(second).toEqual([true, true, false]);
    expect(MAX_CORRECTIONS_PER_TICK).toBe(2);
  });

  test('at 16× with 20 tiles whose pictures never catch up, the seeks are bounded', () => {
    let now = 1_000_000;
    const clock = new SharedClock(() => now);
    clock.start(AT);
    clock.anchor(AT);
    clock.setRate(16);
    const tiles = Array.from({ length: 20 }, () => ({
      backoff: new CorrectionBackoff(),
      seekedAt: null as number | null,
      picture: AT,
      seeks: 0,
    }));
    const perTick: number[] = [];
    const SECONDS = 60;

    for (let tick = 0; tick < (SECONDS * 1000) / TICK_MS; tick += 1) {
      now += TICK_MS;
      let seeks = 0;
      for (const tile of tiles) {
        // A picture that cannot keep up: it plays at 1× whatever the rate, and a seek lands on
        // the clock only to fall behind again.
        tile.picture += TICK_MS;
        const position = clock.position();
        if (Math.abs(position - tile.picture) <= DRIFT_MS * 16) tile.backoff.within(now);
        else tile.backoff.off();
        const target = driftTarget({
          clockMs: position,
          pictureMs: tile.picture,
          playing: true,
          lastSeekAt: tile.seekedAt,
          cooldownMs: tile.backoff.cooldownMs,
          nowMs: now,
          rate: 16,
          latencyMs: 0,
        });
        if (target !== null && clock.corrections.claim()) {
          tile.seekedAt = now;
          tile.backoff.corrected();
          tile.picture = target;
          tile.seeks += 1;
          seeks += 1;
        }
      }
      perTick.push(seeks);
    }

    expect(Math.max(...perTick)).toBeLessThanOrEqual(MAX_CORRECTIONS_PER_TICK);
    // Backed off: a tile is corrected about every 10 s once it is at the top, not every 1.5 s.
    for (const tile of tiles) expect(tile.seeks).toBeLessThanOrEqual(12);
    const total = tiles.reduce((sum, tile) => sum + tile.seeks, 0);
    expect(total).toBeLessThanOrEqual(20 * 12);
    // Without backoff or budget it would be a seek per tile each 1.5 s: 800 in a minute.
    expect(total).toBeLessThan(800 / 2);
  });
});
