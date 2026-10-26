import type { EventClass, EventHit } from '../../api/types';
import {
  CAMERA_GROUP,
  CAMERA_SOURCES,
  CAMERA_STATUS_GROUP,
  cameraPartWords,
  classOf,
  groupOf,
  groupTag,
  groupWords,
  kindLabel,
  sourceWords,
} from '../../events/eventWords';

/*
 * The words of the Search screen. A kind is said in plain words ("Motion", "Restart"); where it
 * comes from is its group (Camera, Camera status, Server: `eventWords`), never a suffix.
 */

/** A recording starts this long before an event, so that what led to it is seen. */
export const PREROLL_MS = 5_000;

/** An event's still is asked this long after its start (or at the middle of a shorter event; Task 7's `stillMomentOf`). */
export const STILL_AFTER_START_MS = 2_000;

/** A kind in plain words: "Motion", "Line crossing", "Processor load". */
export function kindWords(kind: string): string {
  return kindLabel(kind);
}

/** The group of a kind in words: "Camera", "Camera status", "Server". */
export function kindGroupWords(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): string {
  return groupWords(groupOf(source, classOf(classes, source, kind)));
}

/** The tag a result carries after its kind: null for the camera's alarms, "Camera status" or "Server" otherwise. */
export function kindTag(
  classes: ReadonlyMap<string, EventClass>,
  source: string,
  kind: string,
): string | null {
  return groupTag(groupOf(source, classOf(classes, source, kind)));
}

/**
 * The chip of a whole source an address names: "Server" for the server's own. An older address
 * may name one of the camera's two wire sources as a whole: "Camera: alarms" (with its status
 * reports, which share that source) or "Camera: analytics".
 */
export function wholeSourceWords(source: string): string {
  if (!CAMERA_SOURCES.includes(source)) return sourceWords(source);
  const part = `${groupWords(CAMERA_GROUP)}: ${cameraPartWords(source).toLowerCase()}`;
  return source === 'onvif_profile_t' ? `${part} and ${groupWords(CAMERA_STATUS_GROUP)}` : part;
}

/** What can be done with a result's footage. */
export type ResultAccess = 'play' | 'expired' | 'live-only' | 'no-camera';

/**
 * A result about no camera (a server event) has no picture and no Play, whatever footage state the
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
