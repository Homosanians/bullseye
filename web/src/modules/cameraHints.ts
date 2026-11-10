import type { TFunction } from 'i18next';

/*
 * What a module says about a camera it runs on (1f Task 19): each module's folder may have a
 * `cameraHint.ts` exporting `KEYFRAME_CEILING_SECONDS` and `keyframeHint`, when its reads come a
 * keyframe gap late. The core names no module: the Modules page asks here by the module's id (its
 * folder) and finds a hint or none.
 */
interface CameraHintModule {
  KEYFRAME_CEILING_SECONDS?: number;
  keyframeHint?: (t: TFunction<'core'>, cameras: readonly string[]) => string;
}

export interface KeyframeHint {
  ceilingSeconds: number;
  words: (t: TFunction<'core'>, cameras: readonly string[]) => string;
}

const HINTS: Readonly<Record<string, KeyframeHint>> = Object.fromEntries(
  Object.entries(import.meta.glob<CameraHintModule>('./*/cameraHint.ts', { eager: true })).flatMap(
    ([file, module]) => {
      const id = /^\.\/([^/]+)\//.exec(file)?.[1];
      return id && module.KEYFRAME_CEILING_SECONDS !== undefined && module.keyframeHint
        ? [[id, { ceilingSeconds: module.KEYFRAME_CEILING_SECONDS, words: module.keyframeHint }]]
        : [];
    },
  ),
);

/** A module's keyframe hint; null when it has none. */
export function keyframeHintOf(module: string): KeyframeHint | null {
  return HINTS[module] ?? null;
}
