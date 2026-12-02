/*
 * How far the picture moved between two frames, for the automatic click-to-move calibration. Phase correlation: the
 * two frames are windowed (a Hann taper at the edges), transformed (a radix-2 FFT, written here so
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
 * as a share of the picture (what a click's coordinates are). Twice the 256 × 128 it was, so that a pixel is 0.4% of the picture
 * high, not 0.8% (at that precision the error grows fast); a measurement still takes some tens of
 * milliseconds.
 */
export const FRAME_WIDTH = 512;
export const FRAME_HEIGHT = 256;

export interface ShiftEstimate {
  /** How far what was seen in the first frame moved to the right in the second, as a share of the picture's width. */
  dx: number;
  /** How far it moved down, as a share of the picture's height. */
  dy: number;
  /**
   * How clearly the shift stands out. Without a prior: the height of the correlation's peak over the next-highest peak outside its
   * neighbourhood, about 1 to 2 for pictures that have nothing in common and several times that for a picture that moved. With a
   * prior (`guided`): the peak's score, how many standard deviations of the whole correlation surface the peak in the window stands
   * above its mean (`MIN_PEAK_SCORE`).
   */
  confidence: number;
  /** True when the shift was looked for only around a prior (`estimateShift`'s third argument), and `confidence` is the peak's score. */
  guided?: boolean;
  /**
   * True when, with a prior, nothing in the window stood out (or its best lay on the window's edge) while a clear peak lay outside it:
   * the picture moved, but not as the turn should have moved it.
   */
  offPrior?: boolean;
}

/**
 * Where the turn should have moved the picture, as a share of it (right and down positive): what the box was asked to turn, by the
 * share in use. The shift is then looked for only near it (`PRIOR_LOW` to `PRIOR_HIGH` times as far along it, the same way, and
 * within `PRIOR_ACROSS` across it), which leaves a repeating scene (posts, a fence) one peak to pick instead of several alike.
 */
export interface ShiftPrior {
  dx: number;
  dy: number;
}

/** The nearest along the prior's axis the shift is looked for, as a share of the prior: a share in use up to 2.5 times too large. */
export const PRIOR_LOW = 0.4;
/** The furthest, as a share of the prior: a share in use down to 0.4 of the true one. Never past the stage's largest shift. */
export const PRIOR_HIGH = 2.5;
/** How far across the prior's axis the shift is looked for, as a share of the picture: a camera that drifts a little on the other axis. */
export const PRIOR_ACROSS = 0.06;
/**
 * The score the peak in the prior's window must reach: its height over the mean of the whole correlation surface, in standard
 * deviations of the surface. Measured on the synthetic pictures of imageShift.test.ts at 512 × 256, in the windows the calibration
 * uses (priors of 6% to 35% of the picture, each of the four ways): unrelated noise, unrelated scenes and unrelated scenes of posts
 * reach 7.35 at most (360 pairs); views of one scene 6% to 35% apart give 13.1 to 122 (the textured scene and two scenes of posts,
 * noise 0.02 and 0.05), the posts over the faintest texture 13.3 to 15.3, where the old ratio gave 1.6 to 2.1. 9 sits between them,
 * nearer the unrelated side: a refusal sends the person to clicks, and a wrong peak is still caught by the decisive gate, the centre
 * patch (`matchCentre`, `MIN_PATCH_MATCH`).
 */
export const MIN_PEAK_SCORE = 9;

/**
 * The confidence below which a shift is not believed. Measured on the synthetic pictures of imageShift.test.ts at 512 × 256:
 * unrelated noise and unrelated scenes stay at 1.0 to 1.35 (38 pairs); two views of one textured scene 12% to 43% of the picture
 * apart, with noise on both, give 11 to 32 (at 256 × 128 they gave 4 to 14: twice the pixels make the true peak sharper, while
 * the unrelated ones stay where they were). 2.5 still sits between them with room on both sides, so it is kept.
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
/**
 * The same for the fine turn, which aims at 30% of the picture by the share the first turn just measured: that share is known to
 * within about a quarter, so the picture moves at most about 40%, short of the wrap at half. The centre patch (`matchCentre`)
 * reaches less far: its search stays inside the frame and refuses a match at its edge, so past about 39% of the picture the fine
 * measurement is refused as `patch_weak` and the first share is kept.
 */
export const FINE_MAX_SHIFT = 0.45;
/** A move across the axis measured larger than this share of the move along it: something else moved, or the camera went diagonal. */
export const MAX_CROSS_RATIO = 0.5;

/**
 * The correlation's peaks this close to no shift at all (pixels) are left out: a time stamp or a logo drawn on the picture never moves.
 * This and `NEIGHBOURHOOD` doubled with the frame (2 and 4 at 256 × 128), so that they cover the same share of the picture.
 */
const STILL_ZONE = 4;
/** The runner-up peak is looked for this far (pixels) from the best one, so that the best peak's own shoulders do not count. */
const NEIGHBOURHOOD = 8;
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

/** A prior's window over the correlation surface, in signed pixels: `near` to `far` along its axis (times `sign`), and across it. */
interface PriorWindow {
  alongX: boolean;
  sign: number;
  near: number;
  far: number;
  acrossLow: number;
  acrossHigh: number;
}

/** The window of `prior` (`ShiftPrior`); null when the prior is too small to give one. */
function priorWindow(
  prior: ShiftPrior,
  width: number,
  height: number,
  maxShift: number,
): PriorWindow | null {
  const alongX = Math.abs(prior.dx) >= Math.abs(prior.dy);
  const along = alongX ? prior.dx : prior.dy;
  const across = alongX ? prior.dy : prior.dx;
  const size = alongX ? width : height;
  const crossSize = alongX ? height : width;
  const magnitude = Math.abs(along);
  if (!(magnitude >= MIN_SHIFT) || !Number.isFinite(across)) return null;
  const near = Math.round(PRIOR_LOW * magnitude * size);
  // Short of the wrap at half the picture, where a shift folds round to one the other way.
  const far = Math.min(Math.round(Math.min(PRIOR_HIGH * magnitude, maxShift) * size), size / 2 - 1);
  if (far <= near) return null;
  return {
    alongX,
    sign: Math.sign(along),
    near,
    far,
    acrossLow: Math.round((across - PRIOR_ACROSS) * crossSize),
    acrossHigh: Math.round((across + PRIOR_ACROSS) * crossSize),
  };
}

/**
 * The best peak of the correlation `surface` inside `window`, scored against the whole surface (`MIN_PEAK_SCORE`), the still zone
 * left out of both. `offPrior` when a clear peak lies outside the window and the one inside is not clear, or lies on its edge.
 */
function guidedPeak(
  surface: Float64Array,
  width: number,
  height: number,
  window: PriorWindow,
  inStillZone: (x: number, y: number) => boolean,
): ShiftEstimate {
  let sum = 0;
  let squares = 0;
  let count = 0;
  let bestIn = -Infinity;
  let inX = 0;
  let inY = 0;
  let onEdge = false;
  let bestOut = -Infinity;
  for (let y = 0; y < height; y++) {
    const sy = signed(y, height);
    for (let x = 0; x < width; x++) {
      if (inStillZone(x, y)) continue;
      const value = surface[y * width + x] ?? 0;
      sum += value;
      squares += value * value;
      count += 1;
      const sx = signed(x, width);
      const along = (window.alongX ? sx : sy) * window.sign;
      const across = window.alongX ? sy : sx;
      const inside =
        along >= window.near &&
        along <= window.far &&
        across >= window.acrossLow &&
        across <= window.acrossHigh;
      if (inside && value > bestIn) {
        bestIn = value;
        inX = x;
        inY = y;
        onEdge =
          along === window.near ||
          along === window.far ||
          across === window.acrossLow ||
          across === window.acrossHigh;
      } else if (!inside && value > bestOut) {
        bestOut = value;
      }
    }
  }
  const mean = count > 0 ? sum / count : 0;
  const spread = count > 0 ? Math.sqrt(Math.max(0, squares / count - mean * mean)) : 0;
  const score = (value: number) =>
    spread > 0 && Number.isFinite(value) ? (value - mean) / spread : 0;
  const inside = score(bestIn);
  const outside = score(bestOut);
  const offPrior =
    outside >= MIN_PEAK_SCORE && bestOut > bestIn && (inside < MIN_PEAK_SCORE || onEdge);
  const at = (x: number, y: number) =>
    surface[((y + height) % height) * width + ((x + width) % width)] ?? 0;
  const fineX = vertex(at(inX - 1, inY), bestIn, at(inX + 1, inY));
  const fineY = vertex(at(inX, inY - 1), bestIn, at(inX, inY + 1));
  return {
    dx: (signed(inX, width) + fineX) / width,
    dy: (signed(inY, height) + fineY) / height,
    confidence: Math.max(0, inside),
    guided: true,
    ...(offPrior ? { offPrior: true } : {}),
  };
}

/**
 * How far the picture moved from `a` to `b`. Both frames are the same size, a power of two each way. A frame with too little
 * contrast gives confidence 0. With a `prior`, the peak is looked for only in its window (`ShiftPrior`), never past `maxShift`
 * along it, and its confidence is the peak's score (`MIN_PEAK_SCORE`); a prior too small to give a window is no prior.
 */
export function estimateShift(
  a: GrayFrame,
  b: GrayFrame,
  prior?: ShiftPrior,
  maxShift = FINE_MAX_SHIFT,
): ShiftEstimate {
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
  const window = prior ? priorWindow(prior, width, height, maxShift) : null;
  if (window) return guidedPeak(surface, width, height, window, inStillZone);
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

/**
 * The mean absolute difference of two frames of one size, 0 (the same) to 1, over blocks of 2 × 2 pixels: the frames are read at
 * 512 × 256 for the shift, but each pixel then averages a quarter of the source pixels it did at 256 × 128, so a still picture's
 * noise would double; averaged over the blocks, `STILL_DIFFERENCE` keeps the meaning it had at the smaller size.
 */
export function frameDifference(a: GrayFrame, b: GrayFrame): number {
  const width = Math.min(a.width, b.width);
  const height = Math.min(a.height, b.height);
  const columns = width >> 1;
  const rows = height >> 1;
  if (columns === 0 || rows === 0) return 0;
  let sum = 0;
  for (let row = 0; row < rows; row++) {
    for (let column = 0; column < columns; column++) {
      let block = 0;
      for (let y = row * 2; y < row * 2 + 2; y++) {
        for (let x = column * 2; x < column * 2 + 2; x++) {
          block += (a.data[y * a.width + x] ?? 0) - (b.data[y * b.width + x] ?? 0);
        }
      }
      sum += Math.abs(block) / 4;
    }
  }
  return sum / (columns * rows);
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
  | { ok: false; reason: 'unclear' | 'small' | 'across' | 'far' | 'offPrior' };

/**
 * Whether a shift measured over a turn on one axis can be used. `along` is the way the turn moves the picture: `x` across it (a
 * pan, unless the camera's axes are swapped), `y` up and down. The direction is not judged here: the box knows which way it turned
 * and says when an axis is inverted. A guided shift (`estimateShift` with a prior) is judged by its peak's score
 * (`MIN_PEAK_SCORE`), and one off its prior is refused as such; one without, by `MIN_CONFIDENCE`. `maxShift` is `MAX_SHIFT` for the
 * first turn and `FINE_MAX_SHIFT` for the fine one.
 */
export function judgeShift(
  estimate: ShiftEstimate,
  along: 'x' | 'y',
  maxShift = MAX_SHIFT,
): AxisMeasurement {
  if (estimate.offPrior === true) return { ok: false, reason: 'offPrior' };
  const gate = estimate.guided === true ? MIN_PEAK_SCORE : MIN_CONFIDENCE;
  if (!(estimate.confidence >= gate)) return { ok: false, reason: 'unclear' };
  return judgeSize(estimate, along, maxShift);
}

/** The size and the way of a shift that stood out clearly: along the turn's axis, not too small or too far, and not much across. */
function judgeSize(estimate: ShiftEstimate, axis: 'x' | 'y', maxShift: number): AxisMeasurement {
  const along = Math.abs(axis === 'x' ? estimate.dx : estimate.dy);
  const across = Math.abs(axis === 'x' ? estimate.dy : estimate.dx);
  if (along > maxShift) return { ok: false, reason: 'far' };
  if (along < MIN_SHIFT) return { ok: false, reason: 'small' };
  if (across > MAX_CROSS_RATIO * along) return { ok: false, reason: 'across' };
  return { ok: true, dx: estimate.dx, dy: estimate.dy };
}

/**
 * The centre patch, as a share of the frame each way. Where the old middle went is what the box measures by (a click, and the
 * share it works out, are both about the middle); a wide lens's barrel distortion moves the edges of the picture less than its
 * middle, and the whole-frame correlation, which weighs all of it, then reads the turn short (the automatic tilt
 * "goes lower than it needs"). So the shift it gives is only where to look: the patch at the middle of the frame before the turn is
 * found again in the frame after it.
 */
export const PATCH_SHARE = 0.2;
/** How far around the whole-frame shift the patch is looked for, as a share of the frame each way. */
export const PATCH_SEARCH = 0.08;
/**
 * The normalized cross-correlation the patch must reach where it is found. Measured on the synthetic pictures of
 * imageShift.test.ts: a true match with noise on both frames gives 0.85 to 0.95 within 20% of the middle, falling to about 0.6
 * at 30% through a strongly distorting lens (the patch is squeezed out there); the best place in an unrelated picture stays at
 * or under 0.47 (48 tries). 0.6 sits between them.
 */
export const MIN_PATCH_MATCH = 0.6;

export type PatchMatch =
  | {
      ok: true;
      /** Where the old middle went, as a share of the picture: right and down. */
      dx: number;
      dy: number;
      /** The normalized cross-correlation where the patch was found, -1 to 1. */
      match: number;
    }
  /** The patch has nothing to find (no contrast), matched nowhere well enough, or matched only at the edge of where it was looked for. */
  | { ok: false; match: number };

/**
 * Finds the patch at the middle of `before` (`PATCH_SHARE` of it each way) in `after`, within `PATCH_SEARCH` of the shift `coarse`
 * (from `estimateShift`) and inside the frame, by normalized cross-correlation, refined to a fraction of a pixel by a parabola
 * through the best place and its neighbours. Refused when the best match is under `MIN_PATCH_MATCH` or lies on the edge of the
 * search: the true place may then be outside it.
 */
export function matchCentre(
  before: GrayFrame,
  after: GrayFrame,
  coarse: { dx: number; dy: number },
): PatchMatch {
  const { width, height } = before;
  if (after.width !== width || after.height !== height)
    throw new Error('The frames differ in size.');
  const pw = Math.max(4, Math.round((width * PATCH_SHARE) / 2) * 2);
  const ph = Math.max(4, Math.round((height * PATCH_SHARE) / 2) * 2);
  const left = (width - pw) / 2;
  const top = (height - ph) / 2;
  const count = pw * ph;

  // The patch less its mean, and its spread.
  const patch = new Float64Array(count);
  let mean = 0;
  for (let y = 0; y < ph; y++) {
    for (let x = 0; x < pw; x++) mean += before.data[(top + y) * width + left + x] ?? 0;
  }
  mean /= count;
  let spread = 0;
  for (let y = 0; y < ph; y++) {
    for (let x = 0; x < pw; x++) {
      const value = (before.data[(top + y) * width + left + x] ?? 0) - mean;
      patch[y * pw + x] = value;
      spread += value * value;
    }
  }
  if (!(Math.sqrt(spread / count) >= MIN_CONTRAST)) return { ok: false, match: 0 };

  // Sums and sums of squares of `after` from the top left, so that each window's mean and spread take four reads.
  const stride = width + 1;
  const sums = new Float64Array(stride * (height + 1));
  const squares = new Float64Array(stride * (height + 1));
  for (let y = 0; y < height; y++) {
    let row = 0;
    let rowSquares = 0;
    for (let x = 0; x < width; x++) {
      const value = after.data[y * width + x] ?? 0;
      row += value;
      rowSquares += value * value;
      sums[(y + 1) * stride + x + 1] = (sums[y * stride + x + 1] ?? 0) + row;
      squares[(y + 1) * stride + x + 1] = (squares[y * stride + x + 1] ?? 0) + rowSquares;
    }
  }
  const box = (table: Float64Array, x: number, y: number) =>
    (table[(y + ph) * stride + x + pw] ?? 0) -
    (table[y * stride + x + pw] ?? 0) -
    (table[(y + ph) * stride + x] ?? 0) +
    (table[y * stride + x] ?? 0);

  // The windows looked at: around the coarse shift, inside the frame. Their top left in `after`.
  const reachX = Math.round(width * PATCH_SEARCH);
  const reachY = Math.round(height * PATCH_SEARCH);
  const aimX = left + Math.round(coarse.dx * width);
  const aimY = top + Math.round(coarse.dy * height);
  const fromX = Math.max(0, aimX - reachX);
  const toX = Math.min(width - pw, aimX + reachX);
  const fromY = Math.max(0, aimY - reachY);
  const toY = Math.min(height - ph, aimY + reachY);
  if (fromX > toX || fromY > toY) return { ok: false, match: 0 };
  const columns = toX - fromX + 1;
  // NaN until worked out: the search looks at every other place first, then at every place around the best of those.
  const scores = new Float64Array(columns * (toY - fromY + 1)).fill(Number.NaN);
  const norm = Math.sqrt(spread);
  const scoreAt = (wx: number, wy: number): number => {
    const index = (wy - fromY) * columns + (wx - fromX);
    const known = scores[index] ?? 0;
    if (!Number.isNaN(known)) return known;
    const windowSum = box(sums, wx, wy);
    const windowSpread = box(squares, wx, wy) - (windowSum * windowSum) / count;
    let score = 0;
    if (windowSpread > 1e-12) {
      // The patch's mean is 0, so the window's mean drops out of the product.
      let product = 0;
      for (let y = 0; y < ph; y++) {
        const from = (wy + y) * width + wx;
        const at = y * pw;
        for (let x = 0; x < pw; x++) product += (patch[at + x] ?? 0) * (after.data[from + x] ?? 0);
      }
      score = product / (norm * Math.sqrt(windowSpread));
    }
    scores[index] = score;
    return score;
  };
  let best = -Infinity;
  let bestX = fromX;
  let bestY = fromY;
  const consider = (wx: number, wy: number) => {
    const score = scoreAt(wx, wy);
    if (score > best) {
      best = score;
      bestX = wx;
      bestY = wy;
    }
  };
  // Every other place (the match of a textured patch is a few pixels wide), the far edges included.
  for (const wy of everyOther(fromY, toY)) {
    for (const wx of everyOther(fromX, toX)) consider(wx, wy);
  }
  // Then every place around the best of those.
  const coarseX = bestX;
  const coarseY = bestY;
  for (let wy = Math.max(fromY, coarseY - 2); wy <= Math.min(toY, coarseY + 2); wy++) {
    for (let wx = Math.max(fromX, coarseX - 2); wx <= Math.min(toX, coarseX + 2); wx++) {
      consider(wx, wy);
    }
  }
  if (!(best >= MIN_PATCH_MATCH)) return { ok: false, match: Math.max(0, best) };
  // On the edge of the search (or of the frame), the true place may lie beyond it.
  if (bestX === fromX || bestX === toX || bestY === fromY || bestY === toY) {
    return { ok: false, match: best };
  }
  const fineX = vertex(scoreAt(bestX - 1, bestY), best, scoreAt(bestX + 1, bestY));
  const fineY = vertex(scoreAt(bestX, bestY - 1), best, scoreAt(bestX, bestY + 1));
  return {
    ok: true,
    dx: (bestX + fineX - left) / width,
    dy: (bestY + fineY - top) / height,
    match: best,
  };
}

/** Every other whole number from `from` to `to`, both included. */
function everyOther(from: number, to: number): number[] {
  const out: number[] = [];
  for (let at = from; at < to; at += 2) out.push(at);
  out.push(to);
  return out;
}
