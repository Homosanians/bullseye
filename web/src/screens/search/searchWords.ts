import type { EventHit } from '../../api/types';
import { kindLabel } from '../logLabels';

/*
 * The words of the Search screen. The source and the kind are told apart wherever they are shown:
 * a "Person" of the camera's alarms is not the "Person" of its analytics, and no label pools them.
 */

/** A recording starts this long before an event, so that what led to it is seen. */
export const PREROLL_MS = 5_000;

/** An event's still is asked this long after its start (or at the middle of a shorter event; Task 7's `stillMomentOf`). */
export const STILL_AFTER_START_MS = 2_000;

const SOURCE_WORDS: Readonly<Record<string, string>> = {
  onvif_profile_t: 'Camera alarms',
  onvif_profile_m: 'Camera analytics',
  system: 'Box',
};

export function sourceWords(source: string): string {
  return SOURCE_WORDS[source] ?? source;
}

/** A kind in plain words; a camera's own kind (`vendor.RuleEngine/CellMotion`) says where it comes from. */
export function kindWords(source: string, kind: string): string {
  const words = kindLabel(kind);
  return source !== 'system' && kind.startsWith('vendor.') ? `${words} (from the camera)` : words;
}

/** What can be done with a result's footage. */
export type ResultAccess = 'play' | 'expired' | 'live-only' | 'no-camera';

/**
 * A result about no camera (a box event) has no picture and no Play, whatever footage state the
 * server gave it. Otherwise the footage state decides; `unknown` (the recorder did not answer)
 * still offers Play.
 */
export function accessOf(hit: Pick<EventHit, 'event' | 'footage'>): ResultAccess {
  if (hit.event.cameraId === null) return 'no-camera';
  if (hit.footage === 'expired') return 'expired';
  if (hit.footage === 'not-allowed') return 'live-only';
  return 'play';
}

/** Why a result cannot be played, in full words; null when it can. */
export function whyNoPlay(access: ResultAccess): string | null {
  if (access === 'expired') return 'Footage of this time was removed by retention.';
  if (access === 'live-only') return 'You can watch this camera live only.';
  return null;
}

/** The same in a few words, for a row or a card. */
export function shortNoPlay(access: ResultAccess): string | null {
  if (access === 'expired') return 'Footage removed';
  if (access === 'live-only') return 'Live view only';
  return null;
}

/** `45 s`, `2 min 5 s`, `1 h 3 min`; "Happening now" for an event that has not ended. */
export function durationWords(startMs: number, endMs: number | null): string {
  if (endMs === null) return 'Happening now';
  const seconds = Math.max(0, Math.round((endMs - startMs) / 1000));
  if (seconds < 60) return `${String(seconds)} s`;
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) {
    const rest = seconds % 60;
    return rest === 0 ? `${String(minutes)} min` : `${String(minutes)} min ${String(rest)} s`;
  }
  const hours = Math.floor(minutes / 60);
  const left = minutes % 60;
  return left === 0 ? `${String(hours)} h` : `${String(hours)} h ${String(left)} min`;
}
