/**
 * The denoising worker of a talk (`denoiseWorker.ts`), as its own module so that a build without
 * it can put `noDenoiseWorker.ts` in its place: the design system's page, which must not carry
 * ONNX Runtime's 14 MB.
 */
export function startDenoiseWorker(): Worker {
  return new Worker(new URL('./denoiseWorker.ts', import.meta.url), { type: 'module' });
}
