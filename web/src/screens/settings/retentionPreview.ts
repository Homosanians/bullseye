import type { StreamEstimate } from '../../api/types';

/** The share the main stream is given when nothing else says (`retention.high_quality_share`). */
export const DEFAULT_SHARE = 30;

export interface HistoryPreview {
  /** Days of high quality (main stream) footage the disk holds, over all cameras; null while estimating. */
  high: number | null;
  /** The same for low quality (sub stream). */
  low: number | null;
}

/**
 * What the disk would hold at a given share of each camera's space for the main stream: the
 * cameras' budgets and measured rates, as the recorder reports them, worked out again for the
 * share. The totals across cameras: all the space given to main streams over all they write a
 * day, and the same for sub streams. A camera that takes no part in the sharing (switched off),
 * or has no measured rate yet, is left out; when no camera has a rate, there is nothing to say
 * (`null`), which the screen reads as "estimating".
 *
 * `shareOf` gives a camera's own share when it is set apart from the slider; without it every
 * camera has the share asked for.
 */
export function previewHistory(
  streams: readonly StreamEstimate[],
  share: number,
  shareOf?: (cameraId: string) => number | undefined,
): HistoryPreview {
  const cameras = new Map<string, StreamEstimate[]>();
  for (const stream of streams) {
    if (stream.settled) continue;
    cameras.set(stream.cameraId, [...(cameras.get(stream.cameraId) ?? []), stream]);
  }
  let highBudget = 0;
  let highRate = 0;
  let lowBudget = 0;
  let lowRate = 0;
  for (const [cameraId, own] of cameras) {
    const main = own.find((stream) => stream.stream === 'main');
    const sub = own.find((stream) => stream.stream === 'sub');
    const total = own.reduce((sum, stream) => sum + stream.budgetBytes, 0);
    const mine = shareOf?.(cameraId) ?? share;
    // A camera that records one stream gives it all its space, whatever the share.
    const mainShare = main && sub ? mine / 100 : 1;
    if (main?.bytesPerDay != null && main.bytesPerDay > 0) {
      highBudget += total * mainShare;
      highRate += main.bytesPerDay;
    }
    if (sub?.bytesPerDay != null && sub.bytesPerDay > 0) {
      lowBudget += total * (main ? 1 - mine / 100 : 1);
      lowRate += sub.bytesPerDay;
    }
  }
  return {
    high: highRate > 0 ? highBudget / highRate : null,
    low: lowRate > 0 ? lowBudget / lowRate : null,
  };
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
  const value = days >= 10 ? Math.round(days) : Math.round(days * 10) / 10;
  return `${value} ${value === 1 ? 'day' : 'days'}`;
}
