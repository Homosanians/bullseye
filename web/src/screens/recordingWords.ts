/*
 * What the events socket says of each camera's recording: a camera started writing, or stopped. The time
 * scroller draws its newest stretch on to now while the camera records (liveEdge.ts), stops it
 * where the camera stopped, and asks for the block that holds now again when either is said.
 * One store for the page, as the live frames' (liveEdge.ts): every events socket the page holds
 * (the marks', the feed's, the logs') keeps it (`useEventStream`), so no socket is opened for it.
 */
import { useSyncExternalStore } from 'react';
import type { RecordingChange } from '../api/types';

/** The last word of one camera: recording or not, since when. */
export interface RecordingWord {
  recording: boolean;
  atMs: number;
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

/** The last word the socket said of a camera, or undefined when it said none. */
export function recordingWordOf(cameraId: string): RecordingWord | undefined {
  return words.get(cameraId);
}

/** Keeps what one message says. A word older than the one held changes nothing. */
export function noteRecording(change: RecordingChange): void {
  const atMs = Date.parse(change.at);
  if (!Number.isFinite(atMs)) return;
  const held = words.get(change.cameraId);
  if (held !== undefined && held.atMs > atMs) return;
  words.set(change.cameraId, { recording: change.state === 'started', atMs });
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
