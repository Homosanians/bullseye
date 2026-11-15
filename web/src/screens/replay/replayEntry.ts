import { createContext, useContext } from 'react';

/** A span of the player's recording, in the player's time. */
export interface ReplaySpan {
  fromMs: number;
  toMs: number;
}

/**
 * Where an analysis replay can start: the one-camera view in Playback provides it for an
 * administrator (`ChangeSystemSettings`, admins only), and the clip bar and the events window of
 * that camera offer "Analysis replay" through it. No provider, no entry.
 */
export interface ReplayEntry {
  /** The camera shown large: the only camera a replay starts for here. */
  cameraId: string;
  /** The longest span a replay takes (`analysis.replay_max_seconds`). */
  maxSeconds: number;
  /** Opens the panel for the span and starts its replay. */
  open: (span: ReplaySpan) => void;
}

export const ReplayEntryContext = createContext<ReplayEntry | null>(null);

/** The entry for this camera, or null where no replay starts. */
export function useReplayEntry(cameraId: string | null | undefined): ReplayEntry | null {
  const entry = useContext(ReplayEntryContext);
  return entry !== null && entry.cameraId === cameraId ? entry : null;
}

/** True when the span is longer than a replay takes. */
export function overCap(span: ReplaySpan, maxSeconds: number): boolean {
  return span.toMs - span.fromMs > maxSeconds * 1000;
}

/**
 * An event's span for a replay: its start to its end; an event longer than a replay takes, its
 * first `maxSeconds`; an event still open, up to now.
 */
export function eventSpan(
  startMs: number,
  endMs: number | null,
  maxSeconds: number,
  nowMs: number,
): ReplaySpan {
  const longest = startMs + maxSeconds * 1000;
  // An event of no length still replays a second of footage, but never footage after now.
  const toMs = Math.min(Math.max(Math.min(endMs ?? nowMs, longest), startMs + 1000), nowMs);
  return { fromMs: startMs, toMs };
}
