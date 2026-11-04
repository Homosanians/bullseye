import type { OfflineBand } from './useOfflineBands';
import { CAMERA_OFFLINE_LABEL } from './useOfflineBands';

/** What happened in a gap, one line of its details: a stretch and its words in the past tense. */
export interface GapDetail {
  startMs: number;
  endMs: number;
  /** "Server restarted", "Camera disconnected". */
  words: string;
}

/** The length of time the bands cover together, inside `fromMs` to `toMs`. */
function unionLength(bands: readonly OfflineBand[]): number {
  const sorted = [...bands].sort((a, b) => a.startMs - b.startMs);
  let total = 0;
  let from = -Infinity;
  let to = -Infinity;
  for (const band of sorted) {
    if (band.startMs > to) {
      if (to > from) total += to - from;
      from = band.startMs;
      to = band.endMs;
    } else {
      to = Math.max(to, band.endMs);
    }
  }
  if (to > from) total += to - from;
  return total;
}

const longest = (bands: readonly OfflineBand[]): OfflineBand | undefined =>
  bands.reduce<OfflineBand | undefined>(
    (best, band) =>
      best === undefined || band.endMs - band.startMs > best.endMs - best.startMs ? band : best,
    undefined,
  );

/**
 * The one label of a gap whose causes overlap (several labels stacked "feels
 * wrong"): the cause that explains the whole gap. A camera disconnect that covers it wins over the
 * server's stops inside it; the server's words win only where no camera band is in the gap; else
 * the kind that covers more of it (the camera's, or the server's longest stop).
 */
export function gapLabel(bands: readonly OfflineBand[]): {
  label: string;
  kind: OfflineBand['kind'];
} {
  const startMs = Math.min(...bands.map((band) => band.startMs));
  const endMs = Math.max(...bands.map((band) => band.endMs));
  const cameras = bands.filter((band) => band.kind === 'camera');
  const servers = bands.filter((band) => band.kind === 'bullseye');
  const server = longest(servers);
  const camera = { label: CAMERA_OFFLINE_LABEL, kind: 'camera' as const };
  if (cameras.some((band) => band.startMs <= startMs && band.endMs >= endMs)) return camera;
  if (server === undefined) return camera;
  const serverWords = { label: server.label, kind: 'bullseye' as const };
  if (cameras.length === 0) return serverWords;
  return unionLength(cameras) >= unionLength(servers) ? camera : serverWords;
}

/**
 * The bands as gaps: bands that overlap or touch are one gap, drawn as one band with one label
 * (`gapLabel`) and the list of what happened in it (`details`), oldest first. A band alone is its
 * own gap, with itself as its one detail. Newest first, as the bands come.
 */
export function mergeGaps(bands: readonly OfflineBand[]): OfflineBand[] {
  const sorted = [...bands].sort((a, b) => a.startMs - b.startMs);
  const gaps: OfflineBand[][] = [];
  let endMs = -Infinity;
  for (const band of sorted) {
    const last = gaps[gaps.length - 1];
    if (last !== undefined && band.startMs <= endMs) {
      last.push(band);
      endMs = Math.max(endMs, band.endMs);
    } else {
      gaps.push([band]);
      endMs = band.endMs;
    }
  }
  const out = gaps.map((gap): OfflineBand => {
    const details = gap.map((band) => ({
      startMs: band.startMs,
      endMs: band.endMs,
      words: band.detail,
    }));
    const [only] = gap;
    if (gap.length === 1 && only !== undefined) return { ...only, details };
    const { label, kind } = gapLabel(gap);
    return {
      id: gap.map((band) => band.id).join('+'),
      startMs: Math.min(...gap.map((band) => band.startMs)),
      endMs: Math.max(...gap.map((band) => band.endMs)),
      label,
      kind,
      detail: label,
      details,
    };
  });
  return out.sort((a, b) => b.startMs - a.startMs);
}
