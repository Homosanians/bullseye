/*
 * What the events socket says of each camera's recording: a camera started
 * writing, or stopped. The time
 * scroller draws its newest stretch on to now while the camera records (liveEdge.ts), stops it
 * where the camera stopped, and asks for the block that holds now again when either is said.
 * One store for the page, as the live frames' (liveEdge.ts): every events socket the page holds
 * (the marks', the feed's, the logs') keeps it (`useEventStream`), so no socket is opened for it.
 */
import { useSyncExternalStore } from 'react';
import { STREAM_ROLES, type RecordingChange, type StreamRole } from '../api/types';

/**
 * The last word of one stream of a camera: recording or not, when the box saw it (`atMs`, the
 * box's clock: it orders the words), and when this browser heard it (`receivedMs`, this browser's
 * clock: what the live edge and the asks compare it with, so a box clock that runs ahead or behind
 * changes nothing).
 */
export interface RecordingWord {
  recording: boolean;
  atMs: number;
  receivedMs: number;
}

const words = new Map<string, RecordingWord>();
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

const keyOf = (cameraId: string, role: StreamRole) => `${cameraId}|${role}`;

/** The last word the socket said of one stream of a camera, or undefined when it said none. */
export function recordingWordOf(cameraId: string, role: StreamRole): RecordingWord | undefined {
  return words.get(keyOf(cameraId, role));
}

/** When this browser last heard a word of any stream of a camera (0: none). */
export function lastWordMs(cameraId: string): number {
  return Math.max(
    0,
    ...STREAM_ROLES.map((role) => recordingWordOf(cameraId, role)?.receivedMs ?? 0),
  );
}

/** Keeps what one message says, heard at `receivedMs`. A word older than the one held changes nothing. */
export function noteRecording(change: RecordingChange, receivedMs: number = Date.now()): void {
  const atMs = Date.parse(change.at);
  if (!Number.isFinite(atMs)) return;
  const key = keyOf(change.cameraId, change.role);
  const held = words.get(key);
  if (held !== undefined && held.atMs > atMs) return;
  words.set(key, { recording: change.state === 'started', atMs, receivedMs });
  publish();
}

/** For tests: nothing said of any camera. */
export function resetRecordingWords(): void {
  words.clear();
  publish();
}

/** Grows at every word: what the scroller draws again on. */
export function useRecordingWordsVersion(): number {
  return useSyncExternalStore(subscribe, read, read);
}
