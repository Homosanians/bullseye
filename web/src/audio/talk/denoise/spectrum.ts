/**
 * The short-time spectrum GTCRN works on (Rong et al., ICASSP 2024; `stream/gtcrn_stream.py` in
 * the authors' repository): 16 kHz, frames of 512 samples every 256 (16 ms), a square-root
 * periodic Hann window on the way in and again on the way out. At half overlap the two windows
 * multiply to a Hann window, whose overlapping copies add up to exactly 1, so the overlap-add
 * gives the input back unchanged when the spectrum is left alone.
 */

/** A read of a typed array at an index known to be inside it (the loops below stay in range). */
type Samples = Float32Array | Float64Array | Uint32Array;
const at = (array: Samples, index: number): number => array[index] as number;

/** Samples in one frame of the spectrum. */
export const FFT_SIZE = 512;
/** Samples between frames: each new 16 ms of voice makes one frame. */
export const HOP = 256;
/** One-sided bins of a frame: 0 Hz to 8 kHz. */
export const BINS = FFT_SIZE / 2 + 1;

/** The square root of a periodic Hann window of `size`, as `torch.hann_window(size).pow(0.5)`. */
export function sqrtHann(size: number): Float32Array {
  const window = new Float32Array(size);
  for (let n = 0; n < size; n += 1) {
    window[n] = Math.sqrt(0.5 - 0.5 * Math.cos((2 * Math.PI * n) / size));
  }
  return window;
}

/**
 * An in-place radix-2 complex FFT of a power-of-two `size`: `forward` for the spectrum, `inverse`
 * for the signal back (scaled by 1/size, as `torch.istft` does).
 */
export function createFft(size: number) {
  if (size < 2 || (size & (size - 1)) !== 0)
    throw new Error(`FFT size ${String(size)} is not a power of two`);
  const levels = Math.log2(size);
  const reversed = new Uint32Array(size);
  for (let i = 0; i < size; i += 1) {
    let r = 0;
    for (let bit = 0; bit < levels; bit += 1) r |= ((i >> bit) & 1) << (levels - 1 - bit);
    reversed[i] = r;
  }
  const cos = new Float64Array(size / 2);
  const sin = new Float64Array(size / 2);
  for (let k = 0; k < size / 2; k += 1) {
    cos[k] = Math.cos((2 * Math.PI * k) / size);
    sin[k] = Math.sin((2 * Math.PI * k) / size);
  }

  const transform = (re: Float64Array, im: Float64Array, sign: 1 | -1) => {
    for (let i = 0; i < size; i += 1) {
      const j = at(reversed, i);
      if (j > i) {
        const tr = at(re, i);
        re[i] = at(re, j);
        re[j] = tr;
        const ti = at(im, i);
        im[i] = at(im, j);
        im[j] = ti;
      }
    }
    for (let half = 1; half < size; half *= 2) {
      const step = size / (half * 2);
      for (let start = 0; start < size; start += half * 2) {
        for (let k = 0; k < half; k += 1) {
          const wr = at(cos, k * step);
          const wi = sign * at(sin, k * step);
          const a = start + k;
          const b = a + half;
          const br = at(re, b);
          const bi = at(im, b);
          const ar = at(re, a);
          const ai = at(im, a);
          const xr = br * wr - bi * wi;
          const xi = br * wi + bi * wr;
          re[b] = ar - xr;
          im[b] = ai - xi;
          re[a] = ar + xr;
          im[a] = ai + xi;
        }
      }
    }
  };

  return {
    /** e^(-i…): the spectrum of the signal in `re`/`im`. */
    forward: (re: Float64Array, im: Float64Array) => {
      transform(re, im, -1);
    },
    /** e^(+i…) and 1/size: the signal of the spectrum in `re`/`im`. */
    inverse: (re: Float64Array, im: Float64Array) => {
      transform(re, im, 1);
      for (let i = 0; i < size; i += 1) {
        re[i] = at(re, i) / size;
        im[i] = at(im, i) / size;
      }
    },
  };
}

/**
 * The streaming spectrum: `analyse` takes each new hop of 256 samples and gives the frame of the
 * last 512 (the hop before and this one), as the model's `mix` input [1,257,1,2]: bin by bin, real
 * then imaginary. `synthesise` takes the model's frame back and gives 256 samples of voice, which
 * are the input delayed by exactly one hop (256 samples, 16 ms) when the frame is unchanged.
 */
export function createSpectrum() {
  const window = sqrtHann(FFT_SIZE);
  const fft = createFft(FFT_SIZE);
  const last = new Float32Array(FFT_SIZE);
  const re = new Float64Array(FFT_SIZE);
  const im = new Float64Array(FFT_SIZE);
  // The second half of the last frame back, waiting for the next frame's first half.
  const tail = new Float64Array(HOP);

  return {
    /** @param hop 256 new samples. */
    analyse(hop: Float32Array): Float32Array {
      if (hop.length !== HOP) throw new Error(`a hop is ${String(HOP)} samples`);
      last.copyWithin(0, HOP);
      last.set(hop, HOP);
      for (let n = 0; n < FFT_SIZE; n += 1) {
        re[n] = at(last, n) * at(window, n);
        im[n] = 0;
      }
      fft.forward(re, im);
      const frame = new Float32Array(BINS * 2);
      for (let k = 0; k < BINS; k += 1) {
        frame[k * 2] = at(re, k);
        frame[k * 2 + 1] = at(im, k);
      }
      return frame;
    },
    /** @param frame [1,257,1,2]: bin by bin, real then imaginary. */
    synthesise(frame: Float32Array): Float32Array {
      if (frame.length !== BINS * 2) throw new Error(`a frame is ${String(BINS * 2)} numbers`);
      for (let k = 0; k < BINS; k += 1) {
        re[k] = at(frame, k * 2);
        im[k] = at(frame, k * 2 + 1);
      }
      // The other half of the spectrum mirrors this one: the signal is real.
      for (let k = 1; k < FFT_SIZE / 2; k += 1) {
        re[FFT_SIZE - k] = at(re, k);
        im[FFT_SIZE - k] = -at(im, k);
      }
      // The ends of a one-sided spectrum of a real signal have no imaginary part.
      im[0] = 0;
      im[FFT_SIZE / 2] = 0;
      fft.inverse(re, im);
      const out = new Float32Array(HOP);
      for (let n = 0; n < HOP; n += 1) {
        out[n] = at(tail, n) + at(re, n) * at(window, n);
        tail[n] = at(re, n + HOP) * at(window, n + HOP);
      }
      return out;
    },
  };
}
