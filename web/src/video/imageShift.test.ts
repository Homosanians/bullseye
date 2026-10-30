import { describe, expect, test } from 'vitest';
import {
  distortedPlace,
  distortedViewOf,
  flatFrame,
  noiseFrame,
  postsScene,
  texturedScene,
  viewOf,
} from '../test/scene';
import {
  FINE_MAX_SHIFT,
  FRAME_HEIGHT,
  FRAME_WIDTH,
  MAX_SHIFT,
  MIN_CONFIDENCE,
  MIN_PEAK_SCORE,
  PRIOR_ACROSS,
  PRIOR_HIGH,
  PRIOR_LOW,
  MIN_PATCH_MATCH,
  caughtUp,
  holdsStill,
  isStill,
  estimateShift,
  judgeShift,
  matchCentre,
} from './imageShift';

/*
 * The picture shift on synthetic pictures: two views of one textured scene, cut from it at a known offset (not a rolled copy,
 * so the edges differ as a real turn's do), with noise on each. Shifts are written as shares of the picture, as a click is.
 */

const scene = texturedScene(7);

/** The shift found, in pixels of the frame, when the camera turns by (`right`, `down`) shares of the picture. */
function measured(right: number, down: number, noise = 0.02) {
  const before = viewOf(scene, 400, 300, { noise, seed: 1 });
  const after = viewOf(scene, 400 + right * FRAME_WIDTH, 300 + down * FRAME_HEIGHT, {
    noise,
    seed: 2,
  });
  const estimate = estimateShift(before, after);
  return {
    x: estimate.dx * FRAME_WIDTH,
    y: estimate.dy * FRAME_HEIGHT,
    confidence: estimate.confidence,
  };
}

test('the live picture is read at 512 × 256', () => {
  expect([FRAME_WIDTH, FRAME_HEIGHT]).toEqual([512, 256]);
});

describe('the shift between two views of a scene', () => {
  test.each([
    [0.25, 0],
    [-0.25, 0],
    [0, 0.25],
    [0, -0.25],
    [0.0793, 0],
    [-0.1469, 0],
    [0, 0.0891],
    [0, -0.1695],
    [0.3535, 0],
    [0.0479, -0.0273],
    // The fine turn: about 30% of the picture, up to about 40%.
    [0.3, 0],
    [-0.4, 0],
    [0, 0.3],
    [0, -0.42],
  ])('a turn of (%f, %f) of the picture is recovered within half a pixel', (right, down) => {
    const found = measured(right, down);
    // What the camera saw moves the other way in the picture.
    expect(Math.abs(found.x + right * FRAME_WIDTH)).toBeLessThan(0.5);
    expect(Math.abs(found.y + down * FRAME_HEIGHT)).toBeLessThan(0.5);
    expect(found.confidence).toBeGreaterThan(MIN_CONFIDENCE * 1.5);
  });

  test('a scene that slides left gives a negative dx', () => {
    const found = measured(0.04, 0);
    expect(found.x).toBeLessThan(0);
  });

  test('heavier noise still leaves the shift clear', () => {
    const found = measured(-0.2, 0, 0.08);
    expect(Math.abs(found.x - 0.2 * FRAME_WIDTH)).toBeLessThan(0.5);
    expect(found.confidence).toBeGreaterThan(MIN_CONFIDENCE);
  });

  test('a time stamp that never moves does not hide the shift', () => {
    const shift = 0.1875 * FRAME_WIDTH;
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 400 + shift, 300, { noise: 0.02, seed: 2 });
    for (const frame of [before, after]) {
      for (let y = 8; y < 40; y++) {
        for (let x = 280; x < 500; x++) frame.data[y * FRAME_WIDTH + x] = (x >> 3) % 2;
      }
    }
    const estimate = estimateShift(before, after);
    expect(Math.abs(estimate.dx * FRAME_WIDTH + shift)).toBeLessThan(0.5);
    expect(estimate.confidence).toBeGreaterThan(MIN_CONFIDENCE);
  });
});

describe('the confidence of a shift', () => {
  test.each([1, 2, 3, 4, 5])('noise against unrelated noise is not believed (seed %i)', (seed) => {
    const estimate = estimateShift(noiseFrame(seed), noiseFrame(seed + 100));
    expect(estimate.confidence).toBeLessThan(MIN_CONFIDENCE);
  });

  test.each([
    [1, 2],
    [3, 4],
    [5, 6],
  ])('two unrelated scenes are not believed (%i and %i)', (first, second) => {
    const estimate = estimateShift(
      viewOf(texturedScene(first), 0, 0, { noise: 0.02 }),
      viewOf(texturedScene(second), 0, 0, { noise: 0.02, seed: 3 }),
    );
    expect(estimate.confidence).toBeLessThan(MIN_CONFIDENCE);
  });

  test('a flat picture has nothing to measure on', () => {
    expect(estimateShift(flatFrame(), flatFrame()).confidence).toBe(0);
    expect(estimateShift(flatFrame(0.3), noiseFrame(1)).confidence).toBe(0);
  });
});

describe('where the old middle went, through a wide lens', () => {
  /**
   * A turn on a camera whose lens has barrel distortion `k` (see `distortedViewOf`), by (`right`, `down`) shares of the picture:
   * the whole picture's shift and the centre patch's, and where the lens truly shows the old middle, in pixels along the turn.
   */
  function throughLens(k: number, right: number, down: number) {
    const before = distortedViewOf(scene, 400, 300, k, { noise: 0.02, seed: 1 });
    const after = distortedViewOf(scene, 400 + right * FRAME_WIDTH, 300 + down * FRAME_HEIGHT, k, {
      noise: 0.02,
      seed: 2,
    });
    const pan = right !== 0;
    const size = pan ? FRAME_WIDTH : FRAME_HEIGHT;
    // The old middle lies (−right, −down) from the camera's new middle in the scene; the lens shows it nearer the middle.
    const truth = distortedPlace(-(pan ? right : down) * size, k);
    const coarse = estimateShift(before, after);
    const refined = matchCentre(before, after, coarse);
    if (!refined.ok) throw new Error(`the patch was not found (match ${String(refined.match)})`);
    return {
      truth,
      coarse: (pan ? coarse.dx : coarse.dy) * size,
      refined: (pan ? refined.dx : refined.dy) * size,
      across: pan ? refined.dy * FRAME_HEIGHT : refined.dx * FRAME_WIDTH,
      match: refined.match,
      size,
    };
  }

  test.each([
    ['tilt', 0, 0.12],
    ['pan', 0.12, 0],
  ])(
    'a %s turn of the first measurement’s size (%f, %f): the whole picture reads it short, the centre patch finds the old middle within a pixel',
    (_, right, down) => {
      const found = throughLens(0.5, right, down);
      // Short: the whole picture weighs the squeezed edges, which moved less than the middle.
      expect(Math.abs(found.coarse)).toBeLessThan(Math.abs(found.truth) - 1);
      expect(Math.abs(found.refined - found.truth)).toBeLessThan(1);
      expect(Math.abs(found.across)).toBeLessThan(1);
      expect(found.match).toBeGreaterThan(MIN_PATCH_MATCH);
    },
  );

  test.each([
    ['tilt', 0, 0.3],
    ['pan', 0.2, 0],
    ['pan', 0.3, 0],
  ])(
    'a %s turn of the fine measurement’s size (%f, %f): the centre patch is nearer the old middle than the whole picture',
    (_, right, down) => {
      const found = throughLens(0.25, right, down);
      const refinedError = Math.abs(found.refined - found.truth);
      expect(refinedError).toBeLessThan(Math.abs(found.coarse - found.truth));
      // The patch is squeezed too out there, so it is found to within 1.5% of the picture, not a pixel.
      expect(refinedError).toBeLessThan(0.015 * found.size);
    },
  );

  test('without distortion the centre patch agrees with the whole picture', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 400 + 0.25 * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
    const refined = matchCentre(before, after, estimateShift(before, after));
    expect(refined.ok).toBe(true);
    if (refined.ok) {
      expect(Math.abs(refined.dx * FRAME_WIDTH + 0.25 * FRAME_WIDTH)).toBeLessThan(0.5);
    }
  });

  test('a flat patch has nothing to find', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    for (let y = 80; y < 176; y++) {
      for (let x = 180; x < 332; x++) before.data[y * FRAME_WIDTH + x] = 0.5;
    }
    const after = viewOf(scene, 400 + 0.2 * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
    expect(matchCentre(before, after, { dx: -0.2, dy: 0 })).toEqual({ ok: false, match: 0 });
  });

  test.each([1, 2, 3])(
    'a patch in an unrelated picture matches nowhere well enough (seed %i)',
    (seed) => {
      const before = viewOf(texturedScene(seed), 0, 0, { noise: 0.02 });
      const after = viewOf(texturedScene(seed + 10), 0, 0, { noise: 0.02, seed: 3 });
      const found = matchCentre(before, after, { dx: 0.1, dy: 0 });
      expect(found.ok).toBe(false);
      expect(found.match).toBeLessThan(MIN_PATCH_MATCH);
    },
  );

  test('the centre patch is found up to about 39% of the picture: its search stays inside the frame', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const found = (right: number) => {
      const after = viewOf(scene, 400 + right * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
      return matchCentre(before, after, estimateShift(before, after));
    };
    expect(found(0.37).ok).toBe(true);
    expect(found(0.42).ok).toBe(false);
  });

  test('a match on the edge of the search is refused: the true place may lie beyond it', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 400 + 0.25 * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
    // Looked for well away from where it went: the best place is the side of the search nearest the truth.
    expect(matchCentre(before, after, { dx: -0.1, dy: 0 }).ok).toBe(false);
  });
});

describe('judging a shift measured over a turn', () => {
  const clear = { confidence: 10 };
  test('a clear pan along the picture is used as it is', () => {
    expect(judgeShift({ dx: -0.15, dy: 0.01, ...clear }, 'x')).toEqual({
      ok: true,
      dx: -0.15,
      dy: 0.01,
    });
    expect(judgeShift({ dx: 0, dy: 0.2, ...clear }, 'y')).toMatchObject({ ok: true });
  });

  test.each([
    [{ dx: -0.15, dy: 0, confidence: 1.5 }, 'x', 'unclear'],
    [{ dx: -0.15, dy: 0, confidence: Number.NaN }, 'x', 'unclear'],
    [{ dx: 0.01, dy: 0, ...clear }, 'x', 'small'],
    [{ dx: -0.15, dy: 0.1, ...clear }, 'x', 'across'],
    [{ dx: 0.1, dy: 0.15, ...clear }, 'y', 'across'],
    [{ dx: -0.38, dy: 0, ...clear }, 'x', 'far'],
  ] as const)('%o on %s is refused as %s', (estimate, axis, reason) => {
    expect(judgeShift(estimate, axis)).toEqual({ ok: false, reason });
  });

  test('the fine turn may move the picture further, up to its own limit', () => {
    expect(MAX_SHIFT).toBe(0.35);
    expect(FINE_MAX_SHIFT).toBe(0.45);
    expect(judgeShift({ dx: -0.4, dy: 0, ...clear }, 'x', FINE_MAX_SHIFT)).toMatchObject({
      ok: true,
    });
    expect(judgeShift({ dx: 0, dy: 0.47, ...clear }, 'y', FINE_MAX_SHIFT)).toEqual({
      ok: false,
      reason: 'far',
    });
  });
});

describe('the shift looked for around where the turn should have put it', () => {
  /*
   * A row of posts every 64 pixels over faint texture, with heavy noise: the whole-picture correlation finds a peak at each
   * multiple of the period nearly alike, as the Dahua's fence did (2026-10-30: pan refused as low_confidence, its peak right).
   */
  const fence = postsScene(5, { period: 64, texture: 0.01 });
  const turn = -0.126;
  const fenceBefore = viewOf(fence, 400, 300, { noise: 0.05, seed: 1 });
  const fenceAfter = viewOf(fence, 400 - turn * FRAME_WIDTH, 300, { noise: 0.05, seed: 2 });

  test('the window is 0.4 to 2.5 times the prior along it, the same way, and 6% of the picture across', () => {
    expect([PRIOR_LOW, PRIOR_HIGH, PRIOR_ACROSS]).toEqual([0.4, 2.5, 0.06]);
  });

  test('a repeating scene the old confidence refuses is recovered within a pixel, and the centre patch agrees', () => {
    expect(estimateShift(fenceBefore, fenceAfter).confidence).toBeLessThan(MIN_CONFIDENCE);

    const guided = estimateShift(fenceBefore, fenceAfter, { dx: turn, dy: 0 }, MAX_SHIFT);
    expect(guided.guided).toBe(true);
    expect(Math.abs((guided.dx - turn) * FRAME_WIDTH)).toBeLessThan(1);
    expect(Math.abs(guided.dy * FRAME_HEIGHT)).toBeLessThan(1);
    expect(guided.confidence).toBeGreaterThanOrEqual(MIN_PEAK_SCORE);
    expect(judgeShift(guided, 'x')).toMatchObject({ ok: true });

    const middle = matchCentre(fenceBefore, fenceAfter, guided);
    expect(middle.ok).toBe(true);
    if (middle.ok) {
      expect(Math.abs((middle.dx - turn) * FRAME_WIDTH)).toBeLessThan(1);
      expect(middle.match).toBeGreaterThanOrEqual(MIN_PATCH_MATCH);
    }
  });

  test('a prior a share in use too large or too small still finds the true shift inside its window', () => {
    for (const prior of [turn * 0.5, turn * 2]) {
      const guided = estimateShift(fenceBefore, fenceAfter, { dx: prior, dy: 0 }, MAX_SHIFT);
      expect(Math.abs((guided.dx - turn) * FRAME_WIDTH)).toBeLessThan(1);
      expect(judgeShift(guided, 'x')).toMatchObject({ ok: true });
    }
  });

  test.each([
    [{ dx: -0.126, dy: 0 }, 1, 101],
    [{ dx: 0.275, dy: 0 }, 2, 102],
    [{ dx: 0, dy: 0.2 }, 3, 103],
  ])(
    'unrelated pictures stand out nowhere in the window of %o and are refused',
    (prior, first, second) => {
      for (const [a, b] of [
        [noiseFrame(first), noiseFrame(second)],
        [
          viewOf(texturedScene(first), 0, 0, { noise: 0.02 }),
          viewOf(texturedScene(second), 0, 0, { noise: 0.02, seed: 3 }),
        ],
      ] as const) {
        const guided = estimateShift(a, b, prior, FINE_MAX_SHIFT);
        expect(guided.confidence).toBeLessThan(MIN_PEAK_SCORE);
        expect(judgeShift(guided, prior.dx === 0 ? 'y' : 'x', FINE_MAX_SHIFT)).toMatchObject({
          ok: false,
        });
      }
    },
  );

  test('a picture that moved clearly but well past the window is off the prior', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 400 + 0.25 * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
    const guided = estimateShift(before, after, { dx: -0.05, dy: 0 }, MAX_SHIFT);
    expect(guided.offPrior).toBe(true);
    expect(judgeShift(guided, 'x')).toEqual({ ok: false, reason: 'offPrior' });
  });

  test('a picture that moved the other way to the prior is off it too', () => {
    const before = viewOf(scene, 400, 300, { noise: 0.02, seed: 1 });
    const after = viewOf(scene, 400 - 0.12 * FRAME_WIDTH, 300, { noise: 0.02, seed: 2 });
    expect(judgeShift(estimateShift(before, after, { dx: -0.12, dy: 0 }), 'x')).toEqual({
      ok: false,
      reason: 'offPrior',
    });
  });

  test('a guided shift is judged by its peak score, not by the old ratio', () => {
    expect(judgeShift({ dx: -0.12, dy: 0, confidence: 2, guided: true }, 'x')).toEqual({
      ok: false,
      reason: 'unclear',
    });
    expect(
      judgeShift({ dx: -0.12, dy: 0, confidence: MIN_PEAK_SCORE, guided: true }, 'x'),
    ).toMatchObject({ ok: true });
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

  test('a still picture with the noise of a 512 × 256 read still holds still', () => {
    // Twice the noise of a pixel at 256 × 128, which averaged four times the source pixels.
    const noisy = viewOf(scene, 60, 0, { noise: 0.03, seed: 7 });
    const noisyAgain = viewOf(scene, 60, 0, { noise: 0.03, seed: 8 });
    expect(isStill(noisy, noisyAgain)).toBe(true);
  });
});
