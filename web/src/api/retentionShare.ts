/**
 * How the automatic retention divides the space limit, the arithmetic of the recorder's
 * `SpaceBudgets` on plain numbers. The Retention page uses it to work the estimates out again while the
 * handle moves, and the mock recorder uses it to report figures; neither decides what is deleted.
 */

export type CameraSharing = 'equal_time' | 'equal_space';
export type QualitySplit = 'time' | 'space';

export interface ShareCamera {
  id: string;
  /** Bytes a day of the main stream; null when the camera does not write one. */
  main: number | null;
  /** Bytes a day of the sub stream; null when the camera does not write one. */
  sub: number | null;
  /** False while the camera has under an hour of data: it counts the mean of the others. */
  hasRate: boolean;
  /** `retention.high_quality_share` for this camera, 10 to 90. */
  share: number;
  split: QualitySplit;
}

export interface Allocation {
  main: number;
  sub: number;
}

/**
 * The bytes of the pool given to each stream of each camera (not rounded: the recorder rounds down to whole bytes).
 *
 * Every camera wants, per day of low quality history: with a split by time the main rate times its share
 * (main is kept for that part of the days) plus the sub rate; with a split by space the sub rate over the sub
 * stream's part of the space; a camera with one stream wants that stream's rate. Under equal time every camera gets
 * `pool / the sum of the wants` days; under equal space every camera gets `pool / n` bytes.
 */
export function allocateBudgets(
  cameras: readonly ShareCamera[],
  pool: number,
  sharing: CameraSharing,
): Map<string, Allocation> {
  const result = new Map<string, Allocation>();
  if (cameras.length === 0) return result;
  const mean = (values: number[]) =>
    values.length > 0 ? values.reduce((sum, value) => sum + value, 0) / values.length : null;
  const knownMain = cameras.flatMap((camera) =>
    camera.hasRate && camera.main !== null ? [camera.main] : [],
  );
  const knownSub = cameras.flatMap((camera) =>
    camera.hasRate && camera.sub !== null ? [camera.sub] : [],
  );
  const meanMain = mean(knownMain) ?? mean(knownSub) ?? 1;
  const meanSub = mean(knownSub) ?? meanMain;
  const wants = cameras.map((camera) => {
    const main = camera.main === null ? 0 : camera.hasRate ? camera.main : meanMain;
    const sub = camera.sub === null ? 0 : camera.hasRate ? camera.sub : meanSub;
    const share = camera.share / 100;
    const both = camera.main !== null && camera.sub !== null;
    if (both && camera.split === 'time') return { camera, main: main * share, sub };
    if (both) return { camera, main: (sub * share) / (1 - share), sub };
    return { camera, main, sub };
  });
  const sum = wants.reduce((total, want) => total + want.main + want.sub, 0);
  for (const want of wants) {
    const cost = want.main + want.sub;
    const scale =
      pool <= 0 || sum <= 0 || cost <= 0
        ? 0
        : sharing === 'equal_space'
          ? pool / wants.length / cost
          : pool / sum;
    result.set(want.camera.id, {
      main: want.main * scale,
      sub: want.sub * scale,
    });
  }
  return result;
}
