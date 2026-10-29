/*
 * How far the picture moved between two frames, for the automatic click-to-move calibration. Phase correlation: the two frames are windowed (a Hann taper at the edges), transformed (a radix-2 FFT, written here so
 * that no package is added for it), their normalized cross-power spectrum is transformed back, and its peak is the shift, refined
 * to a fraction of a pixel by a parabola through the peak and its neighbours.
 *
 * Pure: no DOM. The page reads the live picture into a `GrayFrame` (src/video/pictureFrame.ts) and hands two of them here.
 */

/** A grey picture, 0 (black) to 1 (white), row by row from the top left. Width and height are powers of two. */
export interface GrayFrame {
  width: number;
  height: number;
  data: Float32Array;
}

/**
 * The size the live picture is read at: the whole picture, stretched to it, so that a shift in pixels over this size is a shift
 * as a share of the picture (what a click's coordinates are). Small enough to measure in a few milliseconds.
 */
export const FRAME_WIDTH = 256;
export const FRAME_HEIGHT = 128;

export interface ShiftEstimate {
  /** How far what was seen in the first frame moved to the right in the second, as a share of the picture's width. */
  dx: number;
  /** How far it moved down, as a share of the picture's height. */
  dy: number;
  /**
   * How clearly the shift stands out: the height of the correlation's peak over the next-highest peak outside its neighbourhood.
   * About 1 to 2 for pictures that have nothing in common; a picture that moved gives several times that.
   */
  confidence: number;
}

/**
 * The confidence below which a shift is not believed. Measured on the synthetic pictures of imageShift.test.ts: unrelated noise
 * and unrelated scenes stay at 1.2 to 1.35 (38 pairs); two views of one textured scene 12% to 43% of the picture apart, with noise
 * on both, give 4 to 14. 2.5 sits between them with room on both sides.
 */
export const MIN_CONFIDENCE = 2.5;

/** A turn whose picture moved less than this share of it is too small to measure from (2% of the picture). */
export const MIN_SHIFT = 0.02;
/**
 * A turn whose picture moved more than this share is not trusted. The correlation wraps at half the picture: a real shift past it
 * folds round to one the other way, which the box would then call an inverted axis. The automatic turn aims at about 12% of the
 * picture (half the usual turn), so a stored share up to almost three times the true one still lands under this.
 */
export const MAX_SHIFT = 0.35;
/** A move across the axis measured larger than this share of the move along it: something else moved, or the camera went diagonal. */
export const MAX_CROSS_RATIO = 0.5;

/** The correlation's peaks this close to no shift at all (pixels) are left out: a time stamp or a logo drawn on the picture never moves. */
const STILL_ZONE = 2;
/** The runner-up peak is looked for this far (pixels) from the best one, so that the best peak's own shoulders do not count. */
const NEIGHBOURHOOD = 4;
/** A frame whose brightness varies less than this (standard deviation, 0..1) has nothing to measure on. */
const MIN_CONTRAST = 0.004;

const isPowerOfTwo = (n: number) => n >= 2 && (n & (n - 1)) === 0;

/** An in-place radix-2 FFT of `n` complex values at `offset`, `stride` apart. `inverse` leaves the 1/n scaling out. */
function fft(
  re: Float64Array,
  im: Float64Array,
  n: number,
  offset: number,
  stride: number,
  inverse: boolean,
): void {
  // Bit-reversed order.
  for (let i = 1, j = 0; i < n; i++) {
    let bit = n >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) {
      const a = offset + i * stride;
      const b = offset + j * stride;
      const tr = re[a] ?? 0;
      re[a] = re[b] ?? 0;
      re[b] = tr;
      const ti = im[a] ?? 0;
      im[a] = im[b] ?? 0;
      im[b] = ti;
    }
  }
  for (let size = 2; size <= n; size <<= 1) {
    const half = size >> 1;
    const angle = ((inverse ? 2 : -2) * Math.PI) / size;
    const wr = Math.cos(angle);
    const wi = Math.sin(angle);
    for (let start = 0; start < n; start += size) {
      let cr = 1;
      let ci = 0;
      for (let k = 0; k < half; k++) {
        const a = offset + (start + k) * stride;
        const b = a + half * stride;
        const br = re[b] ?? 0;
        const bi = im[b] ?? 0;
        const ar = re[a] ?? 0;
        const ai = im[a] ?? 0;
        const xr = br * cr - bi * ci;
        const xi = br * ci + bi * cr;
        re[b] = ar - xr;
        im[b] = ai - xi;
        re[a] = ar + xr;
        im[a] = ai + xi;
        const next = cr * wr - ci * wi;
        ci = cr * wi + ci * wr;
        cr = next;
      }
    }
  }
}

/** A 2-D FFT of a `width` × `height` grid, rows then columns. */
function fft2d(
  re: Float64Array,
  im: Float64Array,
  width: number,
  height: number,
  inverse: boolean,
): void {
  for (let row = 0; row < height; row++) fft(re, im, width, row * width, 1, inverse);
  for (let column = 0; column < width; column++) fft(re, im, height, column, width, inverse);
}

/**
 * The window: flat over the middle, falling to nothing over the outer `TAPER` share of each edge on a Hann (raised cosine) curve
 * (a Tukey window). A full Hann window would weigh only the middle, which a turn of a quarter of the picture moves half out of
 * the overlap; on the test pictures the flat middle gives a shift of a third of the picture twice the confidence.
 */
const TAPER = 0.4;
/**
 * The frequencies weighed in, falling off as a Gaussian of this many cycles a pixel: the finest detail of a scaled-down live
 * picture is mostly noise, which the plain normalized spectrum would count in full.
 */
const BAND = 0.25;

function taperedWindow(n: number): Float64Array {
  const edge = (TAPER * n) / 2;
  return Float64Array.from({ length: n }, (_, i) => {
    const distance = Math.min(i, n - i);
    return distance >= edge ? 1 : 0.5 - 0.5 * Math.cos((Math.PI * distance) / edge);
  });
}

/** The frame less its mean brightness, times the window; null when it has too little contrast to measure on. */
function windowed(frame: GrayFrame): Float64Array | null {
  const { width, height, data } = frame;
  const count = width * height;
  let sum = 0;
  for (let i = 0; i < count; i++) sum += data[i] ?? 0;
  const mean = sum / count;
  let variance = 0;
  for (let i = 0; i < count; i++) variance += ((data[i] ?? 0) - mean) ** 2;
  if (!(Math.sqrt(variance / count) >= MIN_CONTRAST)) return null;
  // The mean comes off before the window: a window over a bright picture would itself be a strong match at no shift.
  const across = taperedWindow(width);
  const down = taperedWindow(height);
  const out = new Float64Array(count);
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const i = y * width + x;
      out[i] = ((data[i] ?? 0) - mean) * (across[x] ?? 0) * (down[y] ?? 0);
    }
  }
  return out;
}

/** A signed shift for an index of a circular axis of length `n`: past the middle it is negative. */
const signed = (index: number, n: number) => (index > n / 2 ? index - n : index);

/** The vertex of the parabola through three values at -1, 0 and 1: within half a step of the middle one. */
function vertex(left: number, middle: number, right: number): number {
  const curve = left - 2 * middle + right;
  if (!(curve < 0)) return 0;
  return Math.max(-0.5, Math.min(0.5, (0.5 * (left - right)) / curve));
}

/**
 * How far the picture moved from `a` to `b`. Both frames are the same size, a power of two each way. A frame with too little
 * contrast gives confidence 0.
 */
export function estimateShift(a: GrayFrame, b: GrayFrame): ShiftEstimate {
  const { width, height } = a;
  if (b.width !== width || b.height !== height) throw new Error('The frames differ in size.');
  if (!isPowerOfTwo(width) || !isPowerOfTwo(height)) {
    throw new Error('The frames are not a power of two each way.');
  }
  const first = windowed(a);
  const second = windowed(b);
  if (first === null || second === null) return { dx: 0, dy: 0, confidence: 0 };
  const count = width * height;
  const are = first;
  const aim = new Float64Array(count);
  const bre = second;
  const bim = new Float64Array(count);
  fft2d(are, aim, width, height, false);
  fft2d(bre, bim, width, height, false);
  // conj(A)·B over its magnitude: back in space, a single peak where what was in a went to in b.
  let largest = 0;
  for (let i = 0; i < count; i++) {
    const ar = are[i] ?? 0;
    const ai = aim[i] ?? 0;
    const br = bre[i] ?? 0;
    const bi = bim[i] ?? 0;
    const r = ar * br + ai * bi;
    const m = ar * bi - ai * br;
    are[i] = r;
    aim[i] = m;
    largest = Math.max(largest, Math.hypot(r, m));
  }
  // The epsilon keeps frequencies with no energy (a blurred or flat band) from becoming noise of full strength.
  const epsilon = largest * 1e-9 + 1e-20;
  for (let i = 0; i < count; i++) {
    const u = signed(i % width, width) / width;
    const v = signed(Math.floor(i / width), height) / height;
    const weight = Math.exp(-(u * u + v * v) / (BAND * BAND));
    const r = are[i] ?? 0;
    const m = aim[i] ?? 0;
    const magnitude = (Math.hypot(r, m) + epsilon) / weight;
    are[i] = r / magnitude;
    aim[i] = m / magnitude;
  }
  fft2d(are, aim, width, height, true);
  const surface = are;

  const inStillZone = (x: number, y: number) =>
    Math.abs(signed(x, width)) <= STILL_ZONE && Math.abs(signed(y, height)) <= STILL_ZONE;
  let best = -Infinity;
  let bestX = 0;
  let bestY = 0;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      if (inStillZone(x, y)) continue;
      const value = surface[y * width + x] ?? 0;
      if (value > best) {
        best = value;
        bestX = x;
        bestY = y;
      }
    }
  }
  let runnerUp = -Infinity;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      if (inStillZone(x, y)) continue;
      const nearX = Math.abs(signed((x - bestX + width) % width, width));
      const nearY = Math.abs(signed((y - bestY + height) % height, height));
      if (nearX <= NEIGHBOURHOOD && nearY <= NEIGHBOURHOOD) continue;
      runnerUp = Math.max(runnerUp, surface[y * width + x] ?? 0);
    }
  }
  const at = (x: number, y: number) =>
    surface[((y + height) % height) * width + ((x + width) % width)] ?? 0;
  const fineX = vertex(at(bestX - 1, bestY), best, at(bestX + 1, bestY));
  const fineY = vertex(at(bestX, bestY - 1), best, at(bestX, bestY + 1));
  const confidence = best > 0 ? (runnerUp > 0 ? best / runnerUp : Infinity) : 0;
  return {
    dx: (signed(bestX, width) + fineX) / width,
    dy: (signed(bestY, height) + fineY) / height,
    confidence,
  };
}

/** The mean absolute difference of two frames of one size, 0 (the same) to 1. */
export function frameDifference(a: GrayFrame, b: GrayFrame): number {
  const count = Math.min(a.data.length, b.data.length);
  if (count === 0) return 0;
  let sum = 0;
  for (let i = 0; i < count; i++) sum += Math.abs((a.data[i] ?? 0) - (b.data[i] ?? 0));
  return sum / count;
}

/** Two frames this close (mean absolute difference) are the same picture: it has stopped moving. */
export const STILL_DIFFERENCE = 0.02;

/** True when two frames in a row are the same picture: nearly no difference. */
export function isStill(previous: GrayFrame, latest: GrayFrame): boolean {
  return frameDifference(previous, latest) < STILL_DIFFERENCE;
}

/**
 * True when the live picture holds still: each of the last frames is the same picture as the one before it (`frames` oldest
 * first, at least three, so that two pairs in a row agree and one slow frame during a move is not taken for a stop).
 */
export function holdsStill(frames: readonly GrayFrame[]): boolean {
  if (frames.length < 3) return false;
  for (let i = 1; i < frames.length; i++) {
    const previous = frames[i - 1];
    const latest = frames[i];
    if (!previous || !latest || !isStill(previous, latest)) return false;
  }
  return true;
}

/**
 * True when the live picture has caught up with a turn: it holds still over the last frames (`holdsStill`), and it is no longer
 * the picture before the turn. The live picture lags the camera, so a still picture alone may be the old one still.
 */
export function caughtUp(before: GrayFrame, frames: readonly GrayFrame[]): boolean {
  const latest = frames.at(-1);
  if (!latest || !holdsStill(frames)) return false;
  return frameDifference(before, latest) > 2 * STILL_DIFFERENCE;
}

export type AxisMeasurement =
  | { ok: true; dx: number; dy: number }
  | { ok: false; reason: 'unclear' | 'small' | 'across' | 'far' };

/**
 * Whether a shift measured over a turn on one axis can be used. `pan` turns left and right, so the picture moves across; a tilt
 * moves it up and down. The direction is not judged here: the box knows which way it turned and says when an axis is inverted.
 */
export function judgeShift(estimate: ShiftEstimate, axis: 'pan' | 'tilt'): AxisMeasurement {
  if (!(estimate.confidence >= MIN_CONFIDENCE)) return { ok: false, reason: 'unclear' };
  const along = Math.abs(axis === 'pan' ? estimate.dx : estimate.dy);
  const across = Math.abs(axis === 'pan' ? estimate.dy : estimate.dx);
  if (along > MAX_SHIFT) return { ok: false, reason: 'far' };
  if (along < MIN_SHIFT) return { ok: false, reason: 'small' };
  if (across > MAX_CROSS_RATIO * along) return { ok: false, reason: 'across' };
  return { ok: true, dx: estimate.dx, dy: estimate.dy };
}
