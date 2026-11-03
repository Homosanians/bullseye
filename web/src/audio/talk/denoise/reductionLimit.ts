import { BINS } from './spectrum';

/**
 * The strength of AI noise removal as a limit on how far it may turn any part of the sound down
 * (as DeepFilterNet's `atten_lim_db`): bin by bin, the cleaned frame is kept where it is no more
 * than `limitDb` below the frame as it came, and raised to that floor where the model took out
 * more. A lighter limit leaves a little of the room in, which sounds less hollow than mixing the
 * uncleaned voice back. `null` is no limit: the model's own result.
 *
 * Both frames are [1,257,1,2], bin by bin, real then imaginary (`spectrum.ts`). The cleaned bin's
 * phase is kept; a bin the model took out entirely comes back as the noisy one at the floor.
 */
export function limitReduction(
  noisy: Float32Array,
  cleaned: Float32Array,
  limitDb: number | null,
): Float32Array {
  if (limitDb === null) return cleaned;
  const floor = 10 ** (-limitDb / 20);
  const floorSquared = floor * floor;
  const out = new Float32Array(BINS * 2);
  for (let k = 0; k < BINS; k += 1) {
    const nr = noisy[k * 2] ?? 0;
    const ni = noisy[k * 2 + 1] ?? 0;
    const cr = cleaned[k * 2] ?? 0;
    const ci = cleaned[k * 2 + 1] ?? 0;
    const noisyPower = nr * nr + ni * ni;
    const cleanedPower = cr * cr + ci * ci;
    if (cleanedPower >= floorSquared * noisyPower) {
      out[k * 2] = cr;
      out[k * 2 + 1] = ci;
    } else if (cleanedPower > 1e-20) {
      const scale = floor * Math.sqrt(noisyPower / cleanedPower);
      out[k * 2] = cr * scale;
      out[k * 2 + 1] = ci * scale;
    } else {
      out[k * 2] = nr * floor;
      out[k * 2 + 1] = ni * floor;
    }
  }
  return out;
}
