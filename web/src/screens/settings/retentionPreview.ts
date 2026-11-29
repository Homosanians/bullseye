import {
  allocateBudgets,
  type CameraSharing,
  type QualitySplit,
  type ShareCamera,
} from '../../api/retentionShare';
import type { StreamEstimate } from '../../api/types';

/** The share the main stream is given when nothing else says (`retention.high_quality_share`). */
export const DEFAULT_SHARE = 30;

export interface HistoryPreview {
  /** Days of high quality (main stream) footage the disk holds, over all cameras; null while estimating. */
  high: number | null;
  /** The same for low quality (sub stream). */
  low: number | null;
}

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
 * deleted: `leaveOut`) is left out of the pool and of the division. The one helper of `previewHistory` and of
 * `reallocate` (retentionNumbers.ts), so the preview and the timeline divide the space alike.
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

/**
 * What the disk would hold for the share, the sharing and the split asked: the totals across cameras of
 * `sharedBudgets`, all the space given to main streams over all they write a day, and the same for sub streams. One
 * without a rate counts the mean of the others when the space is divided but has no days of its own; when no camera
 * has a rate there is nothing to say (`null`), which the screen reads as "estimating".
 */
export function previewHistory(
  streams: readonly StreamEstimate[],
  options: PreviewOptions,
): HistoryPreview {
  const { cameras, budgets } = sharedBudgets(streams, options);
  let highBudget = 0;
  let highRate = 0;
  let lowBudget = 0;
  let lowRate = 0;
  for (const camera of cameras) {
    if (!camera.hasRate) continue;
    const given = budgets.get(camera.id);
    if (!given) continue;
    if (camera.main !== null && camera.main > 0) {
      highBudget += given.main;
      highRate += camera.main;
    }
    if (camera.sub !== null && camera.sub > 0) {
      lowBudget += given.sub;
      lowRate += camera.sub;
    }
  }
  return {
    high: highRate > 0 ? highBudget / highRate : null,
    low: lowRate > 0 ? lowBudget / lowRate : null,
  };
}

/** What an age limit does to a camera: the days its space has room for, and whether the limit cuts them. */
export interface AgeLimitEffect {
  days: number;
  capped: boolean;
}

/** The most days `retention.max_days` takes (`RetentionLimits.MaxCapDays`). */
export const AGE_LIMIT_MAX_DAYS = 3650;

/**
 * The age limit against a camera's estimate (`retention.max_days` under the automatic retention): the
 * limit is the only age that strategy knows, for every stream, so it cuts the camera's longest history
 * when that is longer. The estimate is the room the camera's space has (the budgets know no limit),
 * compared as it is shown, so "about 7 days" is never "capped at 7 days". Null with no limit, a limit
 * the server would refuse, or no estimate yet.
 */
export function ageLimitEffect(
  preview: HistoryPreview | null,
  cap: number | null,
): AgeLimitEffect | null {
  if (preview === null || cap === null) return null;
  if (!Number.isInteger(cap) || cap < 1 || cap > AGE_LIMIT_MAX_DAYS) return null;
  const known = [preview.high, preview.low].filter((days): days is number => days !== null);
  if (known.length === 0) return null;
  const days = Math.max(...known);
  return { days, capped: shownDays(days) > cap };
}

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

/** Days as a person reads them: "5 hours", "1 day", "4.2 days", "38 days". */
export function formatHistory(days: number): string {
  if (days < 1) {
    const hours = Math.max(1, Math.round(days * 24));
    return `${hours} ${hours === 1 ? 'hour' : 'hours'}`;
  }
  const value = shownDays(days);
  return `${value} ${value === 1 ? 'day' : 'days'}`;
}

/** Days of one day or more as `formatHistory` shows them: whole from 10 on, else to a tenth. */
function shownDays(days: number): number {
  return days >= 10 ? Math.round(days) : Math.round(days * 10) / 10;
}
