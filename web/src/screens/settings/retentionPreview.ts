import {
  allocateBudgets,
  type CameraSharing,
  type QualitySplit,
  type ShareCamera,
} from '../../api/retentionShare';
import type { StreamEstimate } from '../../api/types';

/** The share the main stream is given when nothing else says (`retention.high_quality_share`). */
export const DEFAULT_SHARE = 30;

/** What the preview is asked: the slider, the box's two modes and the cameras that are set apart from them. */
export interface PreviewOptions {
  /** The slider: `retention.high_quality_share`. */
  share: number;
  sharing: CameraSharing;
  split: QualitySplit;
  /** A camera's own share when it is set apart from the slider. */
  shareOf?: (cameraId: string) => number | undefined;
  /** A camera's own split when it is set apart from the box's. */
  splitOf?: (cameraId: string) => QualitySplit | undefined;
  /** Cameras whose footage takes no part in the sharing (deleted cameras). */
  leaveOut?: ReadonlySet<string>;
}

/** One camera's share of the space as the recorder divides it, and the rates it was divided by. */
export interface SharedBudgets {
  cameras: readonly ShareCamera[];
  budgets: ReadonlyMap<string, { main: number; sub: number }>;
}

/**
 * The space the cameras share (their reported budgets added up) divided again as the recorder divides it (decision
 * 46), for the share, the sharing and the split asked. A camera that takes no part in the sharing (switched off, or
 * deleted: `leaveOut`) is left out of the pool and of the division. The one helper of `reallocate`
 * (retentionNumbers.ts), so the timeline divides the space as the recorder does.
 */
export function sharedBudgets(
  streams: readonly StreamEstimate[],
  options: PreviewOptions,
): SharedBudgets {
  const cameras = new Map<string, StreamEstimate[]>();
  let pool = 0;
  for (const stream of streams) {
    if (stream.settled || options.leaveOut?.has(stream.cameraId) === true) continue;
    pool += stream.budgetBytes;
    cameras.set(stream.cameraId, [...(cameras.get(stream.cameraId) ?? []), stream]);
  }
  const rate = (stream: StreamEstimate | undefined) =>
    stream === undefined ? null : (stream.bytesPerDay ?? 0);
  const shareCameras: ShareCamera[] = [];
  for (const [id, own] of cameras) {
    const main = own.find((stream) => stream.stream === 'main');
    const sub = own.find((stream) => stream.stream === 'sub');
    const rates = [main, sub].filter((stream) => stream !== undefined);
    shareCameras.push({
      id,
      main: rate(main),
      sub: rate(sub),
      hasRate: rates.every((stream) => stream.bytesPerDay != null && stream.bytesPerDay > 0),
      share: options.shareOf?.(id) ?? options.share,
      split: options.splitOf?.(id) ?? options.split,
    });
  }
  return { cameras: shareCameras, budgets: allocateBudgets(shareCameras, pool, options.sharing) };
}

/** The most days `retention.max_days` takes (`RetentionLimits.MaxCapDays`). */
export const AGE_LIMIT_MAX_DAYS = 3650;

/**
 * About how many bytes the fixed days would delete at once: for each stream, the footage older than its days, at the rate the
 * stream writes (what the recorder measured), no more than the stream holds. Streams with no rate are left out, so it is a
 * figure to say "about" of.
 */
export function footageOlderThan(
  streams: readonly StreamEstimate[],
  mainDays: number,
  subDays: number,
  now: number,
): number {
  let bytes = 0;
  for (const stream of streams) {
    if (stream.oldest === null || stream.bytesPerDay === null) continue;
    const age = (now - Date.parse(stream.oldest)) / 86_400_000;
    const over = age - (stream.stream === 'main' ? mainDays : subDays);
    if (over > 0) bytes += Math.min(stream.usedBytes, over * stream.bytesPerDay);
  }
  return bytes;
}
