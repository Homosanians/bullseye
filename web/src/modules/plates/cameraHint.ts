import type { TFunction } from 'i18next';

/*
 * The plates module's hint on a camera it runs on (1f Task 1): a read arrives
 * about one keyframe gap after the frame, so a camera whose main stream has keyframes further apart
 * than this reads late. `web/src/modules/cameraHints.ts` finds it by file; the core names no module.
 */

/** The longest keyframe gap the plates read is timely with: the owner's "1–2 s". */
export const KEYFRAME_CEILING_SECONDS = 2;

/** The quiet hint for the cameras over it, each with its gap ("Gate (4 s)"). */
export function keyframeHint(t: TFunction<'core'>, cameras: readonly string[]): string {
  return t('plates.keyframeHint', { cameras: cameras.join(', ') });
}
