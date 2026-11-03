/*
 * The newest stretch of the timeline while a camera is live. The box's
 * coverage is a snapshot: it reaches the last fragment written when it was asked, and the
 * scroller asks again only when its window moves on to the next minute, so the line stood up to a
 * minute short of now. The live picture is evidence of its own: while a tile of the camera
 * receives frames, footage is being written up to now. That evidence draws the line on from the
 * box's last end to now, until the box's next answer, which is the truth wherever they differ.
 */
import { useSyncExternalStore } from 'react';
import type { Coverage, StreamRole } from '../api/types';
import { unionCoverage } from './gridCoverage';
import type { LoadedCoverage } from './nextFootage';

/**
 * How far before its ask the box's last footage of a stream may end and still say the stream was
 * being recorded then: the fragment in progress (a group of pictures, longer on a smart codec)
 * is written only when it ends. A stream whose footage ended earlier was not recording, and the
 * live picture does not make it so.
 */
export const LIVE_EDGE_SLACK_MS = 15_000;

/** The view around the scroller (the player's jumps, the control bar) hears of the live edge in steps this long. */
export const LIVE_EDGE_SHARE_MS = 5_000;

/** While frames arrive a stream is live from `sinceMs`; `untilMs` is when they stopped, or null. */
export interface LiveFrames {
  sinceMs: number;
  untilMs: number | null;
}

interface Held extends LiveFrames {
  /** The tiles of the camera that receive frames now. */
  tiles: number;
}

const heard = new Map<string, Held>();
const listeners = new Set<() => void>();
let version = 0;

function publish() {
  version += 1;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

const read = () => version;

/** What the live tiles of a camera say of its frames, or undefined when none has played. */
export function liveFramesOf(deviceId: string): LiveFrames | undefined {
  return heard.get(deviceId);
}

/**
 * One live tile's word on its camera's frames: `receiving(true)` while its picture plays,
 * `receiving(false)` when it stops (idempotent). Several tiles of one camera count once: the
 * camera is live while any of them receives.
 */
export function liveFramesMark(deviceId: string, nowMs: () => number = Date.now) {
  let on = false;
  return {
    receiving(yes: boolean) {
      if (yes === on) return;
      on = yes;
      const held = heard.get(deviceId);
      const at = nowMs();
      if (yes) {
        if (held === undefined) heard.set(deviceId, { sinceMs: at, untilMs: null, tiles: 1 });
        else {
          // Frames again after a break: the stretch starts over (what lies between is the box's to say).
          if (held.tiles === 0 && held.untilMs !== null && held.untilMs < at) held.sinceMs = at;
          held.tiles += 1;
          held.untilMs = null;
        }
      } else if (held !== undefined) {
        held.tiles = Math.max(0, held.tiles - 1);
        if (held.tiles === 0) held.untilMs = at;
      }
      publish();
    },
  };
}

/** For tests: nothing heard of any camera. */
export function resetLiveFrames(): void {
  heard.clear();
  publish();
}

/** Grows when a camera's frames start or stop: what the scroller draws again on. */
export function useLiveFramesVersion(): number {
  return useSyncExternalStore(subscribe, read, read);
}

/** Where the live picture says a stream's footage reaches, past the box's last end; null when it does not say. */
function liveEnd(
  lastEndMs: number,
  askedMs: number,
  frames: LiveFrames | undefined,
  nowMs: number,
): number | null {
  if (frames === undefined) return null;
  // The stream was being recorded when the box was asked ...
  if (lastEndMs < askedMs - LIVE_EDGE_SLACK_MS) return null;
  // ... and frames have come since about then, with no break the box has not seen.
  if (frames.sinceMs > lastEndMs + LIVE_EDGE_SLACK_MS) return null;
  const end = Math.min(nowMs, frames.untilMs ?? nowMs);
  return end > lastEndMs ? end : null;
}

/** One camera's coverage, each stream drawn on to where its live frames say. */
function edgedCoverage(
  coverage: Coverage,
  askedMs: number,
  frames: LiveFrames | undefined,
  nowMs: number,
): Coverage {
  if (frames === undefined) return coverage;

  const streams = coverage.streams.map((stream) => {
    const last = stream.ranges.at(-1);
    if (last === undefined) return stream;
    const end = liveEnd(Date.parse(last.end), askedMs, frames, nowMs);
    if (end === null) return stream;

    return {
      ...stream,
      ranges: [...stream.ranges.slice(0, -1), { ...last, end: new Date(end).toISOString() }],
    };
  });
  return streams.some((stream, at) => stream !== coverage.streams[at])
    ? { ...coverage, streams }
    : coverage;
}

/**
 * The coverage held, with the newest stretch drawn on to `nowMs` where a live picture of the
 * camera (each camera of the grid) receives frames: from the end of the box's answer, never over
 * it. Without `askedMs` (when the window was asked), nothing is added.
 */
export function withLiveEdge(
  loaded: LoadedCoverage,
  nowMs: number,
  grid?: readonly { id: string; streams: readonly StreamRole[] }[],
  framesOf: (deviceId: string) => LiveFrames | undefined = liveFramesOf,
): LoadedCoverage {
  const askedMs = loaded.askedMs;
  if (askedMs === undefined) return loaded;
  if (loaded.each === undefined) {
    const value = edgedCoverage(loaded.value, askedMs, framesOf(loaded.deviceId), nowMs);
    return value === loaded.value ? loaded : { ...loaded, value, toMs: reach(loaded, value) };
  }

  const each = loaded.each.map((one) => {
    const value = edgedCoverage(one.value, askedMs, framesOf(one.deviceId), nowMs);
    if (value === one.value) return one;

    return { ...one, value, toMs: reach(one, value) };
  });
  if (each.every((one, at) => one === loaded.each?.[at])) return loaded;
  const rolesOf = new Map(grid?.map((camera) => [camera.id, camera.streams]));
  const value = unionCoverage(
    each.map((one) => ({
      id: one.deviceId,
      roles: rolesOf.get(one.deviceId) ?? one.value.streams.map((stream) => stream.role),
      coverage: one.value,
    })),
  );
  return { ...loaded, value, each, toMs: Math.max(loaded.toMs, ...each.map((one) => one.toMs)) };
}

/** The end of the range held: at least as far as the footage drawn. */
function reach(loaded: LoadedCoverage, value: Coverage): number {
  const ends = value.streams.flatMap((stream) => {
    const last = stream.ranges.at(-1);
    return last === undefined ? [] : [Date.parse(last.end)];
  });
  return Math.max(loaded.toMs, ...ends);
}
