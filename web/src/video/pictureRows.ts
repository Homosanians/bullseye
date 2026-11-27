import { MODEL_TEST_MAX_PIXELS, MODEL_TEST_MAX_SIDE } from '../api/types';

/** A picture's pixels as the AI host takes them: packed BGR rows, from the canvas's RGBA. */
export function toBgr(
  rgba: Uint8ClampedArray,
  width: number,
  height: number,
): Uint8Array<ArrayBuffer> {
  const bgr = new Uint8Array(width * height * 3);
  for (let pixel = 0, out = 0; pixel < width * height; pixel++, out += 3) {
    bgr[out] = rgba[pixel * 4 + 2] ?? 0;
    bgr[out + 1] = rgba[pixel * 4 + 1] ?? 0;
    bgr[out + 2] = rgba[pixel * 4] ?? 0;
  }
  return bgr;
}

/** The size a picture is tested at: its own, or smaller to fit the AI host's limits, keeping its shape. */
export function testSize(width: number, height: number): { width: number; height: number } {
  const scale = Math.min(
    1,
    MODEL_TEST_MAX_SIDE / Math.max(width, height),
    Math.sqrt(MODEL_TEST_MAX_PIXELS / (width * height)),
  );
  return {
    width: Math.max(1, Math.floor(width * scale)),
    height: Math.max(1, Math.floor(height * scale)),
  };
}
