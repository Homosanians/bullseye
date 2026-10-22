import type { RecordedSegment, TimeRange } from '../api/types';

/*
 * Which file plays when. Every segment file starts its own time at zero, so the player is told,
 * before each file, where on its timeline the file belongs: the file's start minus the start of
 * the first file played. The player's time is then wall-clock time minus that origin, across
 * files and across holes. All of this is arithmetic, and all of it is here.
 */

export interface Placed {
  segment: RecordedSegment;
  startMs: number;
  endMs: number;
}

/** How far an end may be from the next start for two segments to be taken as written one after the other. */
const CHAIN_TOLERANCE_MS = 50;

/**
 * Segments in time order, each cut where the next one begins, so no moment is played twice.
 *
 * Where footage overlaps (a camera whose fast clock was found after a first stretch stamped ahead of
 * the clock; a clock step at a reconnect), the later-written footage is the right one. The index does not
 * say what was written when, but segments written one after the other join end to start, so they are grouped
 * into such chains, and a chain that began later was written later: it wins where chains overlap. An earlier
 * segment that begins inside later footage is left out; one that runs into it is cut where it begins.
 */
export function place(segments: RecordedSegment[]): Placed[] {
  const sorted = segments
    .map((segment) => {
      const startMs = Date.parse(segment.start);
      return { segment, startMs, endMs: startMs + segment.durationMs };
    })
    .filter((item) => Number.isFinite(item.startMs) && item.endMs > item.startMs)
    .sort((a, b) => a.startMs - b.startMs);

  const chains: Placed[][] = [];
  const chainOf = new Map<Placed, number>();
  for (const item of sorted) {
    let index = -1;
    for (let i = chains.length - 1; i >= 0; i -= 1) {
      const end = chains[i]?.at(-1)?.endMs;
      if (end !== undefined && Math.abs(end - item.startMs) <= CHAIN_TOLERANCE_MS) {
        index = i;
        break;
      }
    }
    if (index < 0) {
      chains.push([]);
      index = chains.length - 1;
    }
    chains[index]?.push(item);
    chainOf.set(item, index);
  }

  // Only neighbours in time can overlap, so each item looks at the few around it, not at all of them.
  const longest = sorted.reduce((most, item) => Math.max(most, item.endMs - item.startMs), 0);
  const kept: Placed[] = [];
  sorted.forEach((item, at) => {
    const mine = chainOf.get(item) ?? 0;
    let endMs = item.endMs;
    let covered = false;
    for (let i = at - 1; i >= 0; i -= 1) {
      const other = sorted[i];
      if (!other || other.startMs < item.startMs - longest) break;
      if ((chainOf.get(other) ?? 0) > mine && other.endMs > item.startMs) covered = true;
    }
    for (let i = at + 1; i < sorted.length; i += 1) {
      const other = sorted[i];
      if (!other || other.startMs >= endMs) break;
      if ((chainOf.get(other) ?? 0) > mine) {
        if (other.startMs <= item.startMs) covered = true;
        else endMs = other.startMs;
      }
    }
    if (!covered) kept.push({ ...item, endMs });
  });

  const placed: Placed[] = [];
  for (const item of kept) {
    const last = placed.at(-1);
    if (last && item.startMs === last.startMs) continue;
    if (last && item.startMs < last.endMs) last.endMs = item.startMs;
    placed.push(item);
  }
  return placed;
}

/**
 * Where playback begins for a click: in the segment that holds the moment, or at the start of
 * the next footage when the click fell in a hole or before everything. Null after the last footage.
 */
export function startAt(placed: Placed[], clickMs: number): { index: number; atMs: number } | null {
  for (const [index, item] of placed.entries()) {
    if (clickMs < item.startMs) return { index, atMs: item.startMs };
    if (clickMs < item.endMs) return { index, atMs: clickMs };
  }
  return null;
}

/** The `timestampOffset` for a file: its start, in seconds from the origin of this playback. */
export function offsetSeconds(segmentStartMs: number, originMs: number): number {
  return (segmentStartMs - originMs) / 1000;
}

/** The index of the next file to fetch when everything up to `fetchedThroughMs` is in hand, or null at the end. */
export function nextToFetch(placed: Placed[], fetchedThroughMs: number): number | null {
  const index = placed.findIndex((item) => item.endMs > fetchedThroughMs);
  return index < 0 ? null : index;
}

export function timeToX(timeMs: number, fromMs: number, toMs: number, width: number): number {
  if (toMs <= fromMs) return 0;
  return Math.min(width, Math.max(0, ((timeMs - fromMs) / (toMs - fromMs)) * width));
}

export function xToTime(x: number, fromMs: number, toMs: number, width: number): number {
  if (width <= 0) return fromMs;
  return Math.round(fromMs + (Math.min(width, Math.max(0, x)) / width) * (toMs - fromMs));
}

/** A time range as two numbers. */
export interface Span {
  startMs: number;
  endMs: number;
}

export function toSpans(ranges: readonly TimeRange[]): Span[] {
  return ranges
    .map((range) => ({ startMs: Date.parse(range.start), endMs: Date.parse(range.end) }))
    .filter((span) => Number.isFinite(span.startMs) && span.endMs > span.startMs)
    .sort((a, b) => a.startMs - b.startMs);
}

/** The parts of `spans` that `minus` does not cover. Both in time order. */
export function subtract(spans: readonly Span[], minus: readonly Span[]): Span[] {
  const out: Span[] = [];
  for (const span of spans) {
    let start = span.startMs;
    for (const cut of minus) {
      if (cut.endMs <= start || cut.startMs >= span.endMs) continue;
      if (cut.startMs > start) out.push({ startMs: start, endMs: cut.startMs });
      start = Math.max(start, cut.endMs);
    }
    if (start < span.endMs) out.push({ startMs: start, endMs: span.endMs });
  }
  return out;
}

/** What lies around a moment in one stream's coverage. */
export interface Around {
  /** True when footage exists at the moment. */
  inside: boolean;
  /** Where the footage before the moment ends; null when there is none (before the oldest). */
  previousEndMs: number | null;
  /** Where the next footage after the moment starts; null when there is none. */
  nextStartMs: number | null;
}

export function around(spans: readonly Span[], timeMs: number): Around {
  let previousEndMs: number | null = null;
  for (const span of spans) {
    if (timeMs < span.startMs) return { inside: false, previousEndMs, nextStartMs: span.startMs };
    if (timeMs < span.endMs) return { inside: true, previousEndMs, nextStartMs: null };
    previousEndMs = span.endMs;
  }
  return { inside: false, previousEndMs, nextStartMs: null };
}

const CONTAINERS = new Set(['moov', 'trak', 'mdia', 'minf', 'stbl']);
const hex = (value: number) => value.toString(16).toUpperCase().padStart(2, '0');

/**
 * The codec string of an MP4 init segment, as a source buffer wants it. H.264 is read from the
 * avcC box (profile, compatibility, level). H.265 is built from the hvcC box the way the server
 * builds it from the SPS (H265Sps.CodecString): profile space and profile, the compatibility
 * flags bit-reversed in hex, tier and level, then each constraint byte up to the last that is
 * not zero. Null when the bytes are not an init segment this reads.
 */
export function codecOfInit(bytes: ArrayBuffer): string | null {
  const view = new DataView(bytes);
  const type = (at: number) =>
    String.fromCharCode(
      view.getUint8(at),
      view.getUint8(at + 1),
      view.getUint8(at + 2),
      view.getUint8(at + 3),
    );

  function find(start: number, end: number): string | null {
    let at = start;
    while (at + 8 <= end) {
      const size = view.getUint32(at);
      const name = type(at + 4);
      if (size < 8 || at + size > end) return null;
      if (CONTAINERS.has(name)) {
        const inner = find(at + 8, at + size);
        if (inner !== null) return inner;
      } else if (name === 'stsd') {
        // Version and flags, then the entry count.
        return find(at + 16, at + size);
      } else if (name === 'avc1' || name === 'avc3' || name === 'hvc1' || name === 'hev1') {
        // A visual sample entry: 78 bytes of fields, then its boxes.
        const config = find(at + 8 + 78, at + size);
        return config === null ? null : `${name}${config}`;
      } else if (name === 'avcC' && size >= 12) {
        return `.${hex(view.getUint8(at + 9))}${hex(view.getUint8(at + 10))}${hex(view.getUint8(at + 11))}`;
      } else if (name === 'hvcC' && size >= 21) {
        const general = view.getUint8(at + 9);
        const space = ['', 'A', 'B', 'C'][general >> 6] ?? '';
        const tier = (general & 0x20) !== 0 ? 'H' : 'L';
        const compatibility = view.getUint32(at + 10);
        let reversed = 0;
        for (let bit = 0; bit < 32; bit++) reversed |= ((compatibility >>> bit) & 1) << (31 - bit);
        const constraints: number[] = [];
        for (let index = 0; index < 6; index++) constraints.push(view.getUint8(at + 14 + index));
        while (constraints.length > 0 && constraints.at(-1) === 0) constraints.pop();
        const level = view.getUint8(at + 20);
        return `.${space}${general & 0x1f}.${(reversed >>> 0).toString(16).toUpperCase()}.${tier}${level}${constraints.map((byte) => `.${hex(byte)}`).join('')}`;
      }
      at += size;
    }
    return null;
  }

  try {
    return find(0, view.byteLength);
  } catch {
    return null;
  }
}
