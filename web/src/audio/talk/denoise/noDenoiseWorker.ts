/**
 * `startDenoiseWorker.ts` for the design system's page (vite.design-system.config.ts): no AI noise
 * removal there, so a test with it on says it could not start and goes on without it.
 */
export function startDenoiseWorker(): Worker {
  throw new Error('AI noise removal is not part of this build');
}
