import { FRAME_HEIGHT, FRAME_WIDTH, type GrayFrame } from '../video/imageShift';

/*
 * Synthetic pictures for the picture-shift tests: a textured scene (a sum of random waves, so that it can be sampled at any
 * fraction of a pixel), views of it at an offset, and noise. Seeded, so that a test sees the same pictures each run.
 */

/** A small seeded random generator (mulberry32), 0 to 1. */
export function seeded(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/**
 * A scene that can be read at any point (pixels), 0..1: smooth value noise in several octaves (cells of 3 to 24 pixels), so that
 * it has detail at every scale, as a real picture does, and a shift of a fraction of a pixel means something.
 */
export function texturedScene(seed: number): (x: number, y: number) => number {
  const random = seeded(seed);
  const size = 1024;
  const octaves = [3, 6, 12, 24].map((cell, index) => ({
    cell,
    amplitude: [0.6, 0.8, 1, 1][index] ?? 1,
    lattice: Float32Array.from({ length: size * size }, () => random() - 0.5),
  }));
  const smooth = (t: number) => t * t * (3 - 2 * t);
  const wrap = (n: number) => ((n % size) + size) % size;
  return (x, y) => {
    let value = 0;
    for (const { cell, amplitude, lattice } of octaves) {
      const gx = x / cell;
      const gy = y / cell;
      const x0 = Math.floor(gx);
      const y0 = Math.floor(gy);
      const tx = smooth(gx - x0);
      const ty = smooth(gy - y0);
      const at = (i: number, j: number) => lattice[wrap(j) * size + wrap(i)] ?? 0;
      const top = at(x0, y0) + (at(x0 + 1, y0) - at(x0, y0)) * tx;
      const bottom = at(x0, y0 + 1) + (at(x0 + 1, y0 + 1) - at(x0, y0 + 1)) * tx;
      value += amplitude * (top + (bottom - top) * ty);
    }
    return 0.5 + 0.25 * value;
  };
}

/**
 * The frame a camera looking at `scene` sees with the top left of its picture at (`left`, `top`) of the scene, plus noise of
 * `noise` (standard deviation, 0..1). A camera that turns right looks further right: what it saw moves left in the picture.
 */
export function viewOf(
  scene: (x: number, y: number) => number,
  left: number,
  top: number,
  { noise = 0, seed = 1, width = FRAME_WIDTH, height = FRAME_HEIGHT } = {},
): GrayFrame {
  const random = seeded(seed);
  const data = new Float32Array(width * height);
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      data[y * width + x] = scene(left + x, top + y) + noise * gaussian(random);
    }
  }
  return { width, height, data };
}

/** Pure noise of the frame size, 0.5 ± about 0.2. */
export function noiseFrame(seed: number, width = FRAME_WIDTH, height = FRAME_HEIGHT): GrayFrame {
  const random = seeded(seed);
  return {
    width,
    height,
    data: Float32Array.from({ length: width * height }, () => 0.5 + 0.2 * gaussian(random)),
  };
}

/** One flat grey frame. */
export function flatFrame(value = 0.5, width = FRAME_WIDTH, height = FRAME_HEIGHT): GrayFrame {
  return { width, height, data: new Float32Array(width * height).fill(value) };
}

function gaussian(random: () => number): number {
  const u = Math.max(1e-12, random());
  return Math.sqrt(-2 * Math.log(u)) * Math.cos(2 * Math.PI * random());
}

/**
 * As `viewOf`, through a wide lens with barrel distortion: a point `d` pixels from the frame's middle shows what lies
 * `d · (1 + k · (d / r)²)` from it in the scene, `r` being half the frame's width, so the edges are squeezed. The camera's middle
 * looks at (`left` + width / 2, `top` + height / 2) of the scene.
 */
export function distortedViewOf(
  scene: (x: number, y: number) => number,
  left: number,
  top: number,
  k: number,
  { noise = 0, seed = 1, width = FRAME_WIDTH, height = FRAME_HEIGHT } = {},
): GrayFrame {
  const random = seeded(seed);
  const data = new Float32Array(width * height);
  const cx = width / 2;
  const cy = height / 2;
  const r = width / 2;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const dx = x - cx;
      const dy = y - cy;
      const stretch = 1 + (k * (dx * dx + dy * dy)) / (r * r);
      data[y * width + x] =
        scene(left + cx + dx * stretch, top + cy + dy * stretch) + noise * gaussian(random);
    }
  }
  return { width, height, data };
}

/**
 * Where, in pixels from the middle along one axis, a lens of `distortedViewOf` shows a point `along` pixels from the middle in the
 * scene, on the axis through the middle: the `d` with `d · (1 + k · (d / r)²) = along`.
 */
export function distortedPlace(along: number, k: number, r = FRAME_WIDTH / 2): number {
  let d = along;
  for (let i = 0; i < 50; i++) {
    const f = d * (1 + (k * d * d) / (r * r)) - along;
    const slope = 1 + (3 * k * d * d) / (r * r);
    d -= f / slope;
  }
  return d;
}

/**
 * A scene that repeats across: posts of a fence every `period` pixels (a quarter of it wide), over faint texture (`texture` its
 * strength), with a few unique blobs in the part of the scene the tests look at (x 400 to 1100, y 300 to 556). The whole-picture
 * correlation finds a peak at every multiple of the period, nearly alike, as a real fence or a row of posts gives (2026-10-30: the
 * Dahua's pan refused as `low_confidence` though the peak it found was right).
 */
export function postsScene(
  seed: number,
  { period = 56, texture = 0.04 } = {},
): (x: number, y: number) => number {
  const faint = texturedScene(seed);
  const random = seeded(seed + 1000);
  const blobs = Array.from({ length: 5 }, () => ({
    x: 420 + random() * 660,
    y: 320 + random() * 216,
    r: 5 + random() * 6,
    v: random() < 0.5 ? -0.2 : 0.2,
  }));
  return (x, y) => {
    const phase = ((x % period) + period) % period;
    // A post with soft edges (two pixels each side), so that a fraction of a pixel still means something.
    const edge = Math.min(phase, period / 4 - phase);
    const post = phase < period / 4 ? 0.3 * Math.min(1, Math.max(0, edge / 2 + 0.5)) : 0;
    let value = 0.35 + post + texture * (faint(x, y) - 0.5) * 4;
    for (const blob of blobs) {
      if ((x - blob.x) ** 2 + (y - blob.y) ** 2 < blob.r * blob.r) value += blob.v;
    }
    return value;
  };
}
