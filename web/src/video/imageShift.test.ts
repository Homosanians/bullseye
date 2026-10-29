import { describe, expect, test } from 'vitest';
import { flatFrame, noiseFrame, texturedScene, viewOf } from '../test/scene';
import {
  FRAME_HEIGHT,
  FRAME_WIDTH,
  MIN_CONFIDENCE,
  caughtUp,
  holdsStill,
  isStill,
  estimateShift,
  judgeShift,
} from './imageShift';

/*
 * The picture shift on synthetic pictures: two views of one textured scene, cut from it at a known offset (not a rolled copy,
 * so the edges differ as a real turn's do), with noise on each.
 */

const scene = texturedScene(7);

/** The shift found, in pixels of the frame, when the camera turns by (`right`, `down`) pixels. */
function measured(right: number, down: number, noise = 0.02) {
  const before = viewOf(scene, 400, 300, { noise, seed: 1 });
  const after = viewOf(scene, 400 + right, 300 + down, { noise, seed: 2 });
  const estimate = estimateShift(before, after);
  return {
    x: estimate.dx * FRAME_WIDTH,
    y: estimate.dy * FRAME_HEIGHT,
    confidence: estimate.confidence,
  };
}

describe('the shift between two views of a scene', () => {
  test.each([
    [64, 0],
    [-64, 0],
    [0, 32],
    [0, -32],
    [20.3, 0],
    [-37.6, 0],
    [0, 11.4],
    [0, -21.7],
    [90.5, 0],
    [12.25, -3.5],
  ])('a turn of (%f, %f) pixels is recovered within half a pixel', (right, down) => {
    const found = measured(right, down);
    // What the camera saw moves the other way in the picture.
    expect(Math.abs(found.x + right)).toBeLessThan(0.5);
    expect(Math.abs(found.y + down)).toBeLessThan(0.5);
    expect(found.confidence).toBeGreaterThan(MIN_CONFIDENCE * 1.5);
  });

  test('a scene that slides left gives a negative dx', () => {
    const found = measured(10, 0);
    expect(found.x).toBeLessThan(0);
  });

  test('heavier noise still leaves the shift clear', () => {
    const found = measured(-50, 0, 0.08);
    expect(Math.abs(found.x - 50)).toBeLessThan(0.5);
    expect(found.confidence).toBeGreaterThan(MIN_CONFIDENCE);
  });

  test('a time stamp that never moves does not hide the shift', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 448, 300, { noise: 0.02, seed: 2 });
    for (const frame of [before, after]) {
      for (let y = 4; y < 20; y++) {
        for (let x = 140; x < 250; x++) frame.data[y * FRAME_WIDTH + x] = (x >> 2) % 2;
      }
    }
    const estimate = estimateShift(before, after);
    expect(Math.abs(estimate.dx * FRAME_WIDTH + 48)).toBeLessThan(0.5);
    expect(estimate.confidence).toBeGreaterThan(MIN_CONFIDENCE);
  });
});

describe('the confidence of a shift', () => {
  test.each([1, 2, 3, 4, 5])('noise against unrelated noise is not believed (seed %i)', (seed) => {
    const estimate = estimateShift(noiseFrame(seed), noiseFrame(seed + 100));
    expect(estimate.confidence).toBeLessThan(MIN_CONFIDENCE);
  });

  test('two unrelated scenes are not believed', () => {
    const estimate = estimateShift(
      viewOf(texturedScene(1), 0, 0, { noise: 0.02 }),
      viewOf(texturedScene(2), 0, 0, { noise: 0.02, seed: 3 }),
    );
    expect(estimate.confidence).toBeLessThan(MIN_CONFIDENCE);
  });

  test('a flat picture has nothing to measure on', () => {
    expect(estimateShift(flatFrame(), flatFrame()).confidence).toBe(0);
    expect(estimateShift(flatFrame(0.3), noiseFrame(1)).confidence).toBe(0);
  });
});

describe('judging a shift measured over a turn', () => {
  const clear = { confidence: 10 };
  test('a clear pan along the picture is used as it is', () => {
    expect(judgeShift({ dx: -0.15, dy: 0.01, ...clear }, 'pan')).toEqual({
      ok: true,
      dx: -0.15,
      dy: 0.01,
    });
    expect(judgeShift({ dx: 0, dy: 0.2, ...clear }, 'tilt')).toMatchObject({ ok: true });
  });

  test.each([
    [{ dx: -0.15, dy: 0, confidence: 1.5 }, 'pan', 'unclear'],
    [{ dx: -0.15, dy: 0, confidence: Number.NaN }, 'pan', 'unclear'],
    [{ dx: 0.01, dy: 0, ...clear }, 'pan', 'small'],
    [{ dx: -0.15, dy: 0.1, ...clear }, 'pan', 'across'],
    [{ dx: 0.1, dy: 0.15, ...clear }, 'tilt', 'across'],
    [{ dx: -0.38, dy: 0, ...clear }, 'pan', 'far'],
  ] as const)('%o on %s is refused as %s', (estimate, axis, reason) => {
    expect(judgeShift(estimate, axis)).toEqual({ ok: false, reason });
  });
});

describe('waiting for the live picture to hold still and catch up', () => {
  const before = viewOf(scene, 0, 0, { noise: 0.01, seed: 1 });
  const turned = viewOf(scene, 60, 0, { noise: 0.01, seed: 2 });
  const turnedAgain = viewOf(scene, 60, 0, { noise: 0.01, seed: 3 });
  const turnedThird = viewOf(scene, 60, 0, { noise: 0.01, seed: 6 });
  const halfWay = viewOf(scene, 30, 0, { noise: 0.01, seed: 4 });
  const oldAgain = viewOf(scene, 0, 0, { noise: 0.01, seed: 5 });

  test('a still picture that is still the old one has not caught up', () => {
    expect(caughtUp(before, [before, oldAgain, before])).toBe(false);
  });

  test('a picture still moving has not caught up', () => {
    expect(caughtUp(before, [halfWay, turned, turnedAgain])).toBe(false);
  });

  test('one still pair is not enough: two in a row are', () => {
    expect(caughtUp(before, [turned, turnedAgain])).toBe(false);
    expect(caughtUp(before, [turned, turnedAgain, turnedThird])).toBe(true);
  });

  test('a picture holds still when each frame is the same picture as the last', () => {
    expect(holdsStill([before, oldAgain, before])).toBe(true);
    expect(holdsStill([before, oldAgain])).toBe(false);
    expect(holdsStill([before, halfWay, turned])).toBe(false);
    expect(isStill(turned, turnedAgain)).toBe(true);
  });
});
