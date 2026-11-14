/*
 * What the events socket says of each PTZ camera's follow (1k D12): a follow started or ended, for the Following badge on
 * the camera's tile, which every viewer of the camera sees, and for the name of who took a camera from a follow (the
 * follow socket's end has the reason only). One store for the page, as the recordings' (recordingWords.ts): every events
 * socket the page holds keeps it (`useEventStream`), so no socket is opened for it.
 */
import { useSyncExternalStore } from 'react';
import type { AutotrackChange } from '../../api/types';

/** The last word of a camera's follow, and when this browser heard it. */
export interface FollowWord {
  change: AutotrackChange;
  atMs: number;
  receivedMs: number;
}

const words = new Map<string, FollowWord>();
const listeners = new Set<() => void>();
let version = 0;

function publish() {
  version += 1;
  for (const listener of listeners) listener();
}

/** Listens to every word heard; the returned function stops it. */
export function subscribeFollowWords(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

const read = () => version;

/** The last word the socket said of the camera's follow, or undefined when it said none. */
export function followWordOf(cameraId: string): FollowWord | undefined {
  return words.get(cameraId);
}

/** True while the last word of the camera is a follow that started. */
export function isFollowing(cameraId: string): boolean {
  return words.get(cameraId)?.change.state === 'started';
}

/**
 * Keeps what one message says. A word older than the one held changes nothing; at the same moment a start wins over an
 * end, as a click that replaces a follow ends the old one and starts the new one together.
 */
export function noteAutotrack(change: AutotrackChange, receivedMs: number = Date.now()): void {
  const atMs = Date.parse(change.at);
  if (!Number.isFinite(atMs)) return;
  const held = words.get(change.cameraId);
  if (held !== undefined) {
    if (held.atMs > atMs) return;
    if (held.atMs === atMs && held.change.state === 'started' && change.state === 'ended') return;
  }
  words.set(change.cameraId, { change, atMs, receivedMs });
  publish();
}

/**
 * Says what this browser learned another way: the camera's follow read from the box (`GET …/ptz/follow`, by a viewer with
 * PTZ), so a follow that started before the page opened shows its badge too.
 */
export function noteFollowRead(cameraId: string, change: AutotrackChange | null): void {
  const held = words.get(cameraId);
  if (change === null) {
    if (held?.change.state !== 'started') return;
    words.delete(cameraId);
    publish();
    return;
  }
  noteAutotrack(change);
}

/**
 * The socket was down and is back: what it said may be stale (an end it missed would keep a badge on forever), so every
 * word is forgotten. A follow under way shows again with its next word, or when a viewer with PTZ reads it.
 */
export function forgetFollowWords(): void {
  if (words.size === 0) return;
  words.clear();
  publish();
}

/** Grows at every word: what a tile draws its badge again on. */
export function useFollowWordsVersion(): number {
  return useSyncExternalStore(subscribeFollowWords, read, read);
}

/** True while the camera follows, as the events socket last said; draws again on every word. */
export function useFollowing(cameraId: string): boolean {
  useFollowWordsVersion();
  return isFollowing(cameraId);
}
