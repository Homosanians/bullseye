import { ImageOff, Server, VideoOff, type LucideIcon } from 'lucide-react';
import type { EventClass, EventHit } from '../../api/types';
import type { EventSearchState } from './searchAddress';
import {
  CAMERA_SOURCES,
  detectionGroupOf,
  detectionGroupWords,
  isDetection,
  kindLabel,
} from '../../events/eventWords';

/*
 * The words of the Search screen. Search shows detections only: the camera's alarms, its
 * analytics, and Bullseye's own detections, one group per source ("Camera alarms", "Camera
 * analytics": `eventWords`). The server's own events and the camera's status reports are
 * diagnostics, kept for Logs and the alerts. A kind is said in plain words ("Motion", "Line
 * crossing"); where it comes from is its group, never a suffix.
 */

/**
 * A recording starts this long before an event, so that what led to it is seen: the camera's
 * `events.pre_roll`, which the server gives with each result; this is its built-in default, for a
 * server that does not.
 */
export const PREROLL_MS = 5_000;

/** The built-in `events.post_roll`: the clip runs this long past the event's end. */
export const POSTROLL_MS = 10_000;

/** The camera's effective pre-roll for a result, in ms. */
export function preRollOf(hit: Pick<EventHit, 'preRollMs'>): number {
  return hit.preRollMs ?? PREROLL_MS;
}

/** The camera's effective post-roll for a result, in ms. */
export function postRollOf(hit: Pick<EventHit, 'postRollMs'>): number {
  return hit.postRollMs ?? POSTROLL_MS;
}

export { STILL_AFTER_START_MS } from '../../search/stills';

/** A kind in plain words: "Motion", "Line crossing", "Person". */
export function kindWords(kind: string): string {
  return kindLabel(kind);
}

/**
 * The search without what an older address names that is not a detection (the server's own
 * events, a camera's status kind): what is left of it is searched, as the server does. Without
 * the server's classes, only the server's own events can be told.
 */
export function withoutDiagnostics(
  state: EventSearchState,
  classes: ReadonlyMap<string, EventClass>,
): EventSearchState {
  const sources = state.sources.filter((source) => source !== 'system');
  const types = state.types.filter((type) => {
    const dot = type.indexOf('.');
    return isDetection(classes, type.slice(0, dot), type.slice(dot + 1));
  });
  return types.length === state.types.length && sources.length === state.sources.length
    ? state
    : { ...state, sources, types };
}

/** The group of a kind in words: "Camera alarms", "Camera analytics", "Bullseye detections". */
export function kindGroupWords(source: string): string {
  return detectionGroupWords(detectionGroupOf(source));
}

/**
 * The tag a result carries after its kind: null for the camera's (its name is on the result and
 * the glyph tells alarm from analytics), the group for Bullseye's own: "Bullseye detections".
 */
export function kindTag(source: string): string | null {
  return CAMERA_SOURCES.includes(source) ? null : detectionGroupWords(detectionGroupOf(source));
}

/** The chip of a whole source an address names: "Camera alarms", "Camera analytics", "Bullseye motion". */
export function wholeSourceWords(source: string): string {
  return detectionGroupWords(detectionGroupOf(source));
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

/**
 * The object a result is about, whose kept picture may stand in for footage that is not there; null
 * for none. A feed row says itself whether a picture was kept, so one without is never asked for; elsewhere the server names the object only when one is kept.
 */
export function keptObjectOf(hit: Pick<EventHit, 'details' | 'feedRow'>): string | null {
  if (hit.feedRow !== undefined) {
    return hit.feedRow.bestFrame === undefined ? null : hit.feedRow.objectId;
  }
  return hit.details.keptPictureOf ?? null;
}

/**
 * Whether a result's picture is asked for: when it plays, and when its footage is gone (or its
 * camera never recorded) and a picture of its object is kept.
 */
export function asksPicture(access: ResultAccess, keptOf: string | null): boolean {
  return access === 'play' || (access === 'expired' && keptOf !== null);
}

/** The glyph of a result with no picture; a moment that was not recorded draws its own (`StillImage`). */
export function emptyGlyphOf(access: ResultAccess): LucideIcon {
  if (access === 'no-camera') return Server;
  return access === 'play' ? ImageOff : VideoOff;
}

/** Why a result cannot be played, in full words; null when it can. */
export function whyNoPlay(access: ResultAccess): string | null {
  if (access === 'expired') return 'The footage of this event was deleted by the retention policy.';
  if (access === 'live-only') return 'Live view only for this camera.';
  return null;
}

/** The same in a few words, for a row or a card. */
export function shortNoPlay(access: ResultAccess): string | null {
  if (access === 'expired') return 'Footage expired';
  if (access === 'live-only') return 'Live view only';
  return null;
}

/** How an event ended, when the box and not its camera ended it (`events.max_duration`); null otherwise. */
export function endedWords(event: { ended?: string }): string | null {
  return event.ended === 'cap' ? 'Ended by the limit' : null;
}

/** `45 s`, `2 min 5 s`, `1 h 3 min`; "Ongoing" (as Logs and the timeline say it) for an event that has not ended. */
export function durationWords(startMs: number, endMs: number | null): string {
  if (endMs === null) return 'Ongoing';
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
