/*
 * The mock's follows (1k Task 10), between the mocked box (`mockPtz.ts`, its follow routes) and its sockets
 * (src/video/mockLive.ts): a camera's follow socket hears the followed person's box and the end, and every events
 * socket hears the follow's start and end (`{"type":"autotrack"}`), as on the box. Mock-only, as mock.ts is: the
 * screens' code never imports it. One registry for the page, as the replay's (`mockReplay.ts`).
 */
import type { AutotrackChange, FollowEndReason, PtzFollowBox, PtzFollowMessage } from './types';

/** What a follow socket of one camera hears. */
type FollowListener = (message: PtzFollowMessage) => void;

const followSockets = new Map<string, Set<FollowListener>>();
const changeListeners = new Set<(change: AutotrackChange) => void>();
/** Each mocked box's way to end a follow from outside (a test's lost target, someone else taking the camera). */
const enders = new Set<(cameraId: string, reason: FollowEndReason, by?: string) => boolean>();

/** The follow under way per camera, for the box messages the follow socket sends while it lasts, and its start. */
const running = new Map<
  string,
  { trackId: string; label: string; box: PtzFollowBox; started: AutotrackChange }
>();

/** Each follow under way as its start, for an events socket that has just opened (as the box sends them). */
export function runningFollowStarts(): AutotrackChange[] {
  return [...running.values()].map((follow) => follow.started);
}

/** A follow socket of the camera listens; the returned function stops it. */
export function listenToFollow(cameraId: string, listener: FollowListener): () => void {
  const set = followSockets.get(cameraId) ?? new Set<FollowListener>();
  set.add(listener);
  followSockets.set(cameraId, set);
  return () => {
    set.delete(listener);
  };
}

/** An events socket listens to the follows' starts and ends; the returned function stops it. */
export function listenToAutotrack(listener: (change: AutotrackChange) => void): () => void {
  changeListeners.add(listener);
  return () => {
    changeListeners.delete(listener);
  };
}

/** Says a follow's start or end on every events socket, as the box's `{"type":"autotrack"}` message. */
export function emitMockAutotrack(change: AutotrackChange): void {
  for (const listener of changeListeners) listener(change);
}

/** The follow under way on the camera (for the follow socket's box messages); undefined when none is. */
export function runningFollow(
  cameraId: string,
): { trackId: string; label: string; box: PtzFollowBox } | undefined {
  return running.get(cameraId);
}

/** Says one message to every follow socket of the camera. */
export function sayToFollow(cameraId: string, message: PtzFollowMessage): void {
  for (const listener of followSockets.get(cameraId) ?? []) listener(message);
}

/** The mocked box started a follow: the events sockets hear of it, and the follow socket sends its boxes from now. */
export function mockFollowStarted(
  cameraId: string,
  follow: { trackId: string; label: string; box: PtzFollowBox },
  by: string | null,
): void {
  const started: AutotrackChange = {
    cameraId,
    state: 'started',
    trackId: follow.trackId,
    label: follow.label,
    startedBy: 'person',
    ...(by === null ? {} : { by }),
    at: new Date().toISOString(),
  };
  running.set(cameraId, { ...follow, started });
  emitMockAutotrack(started);
}

/**
 * The mocked box ended a follow. A follow a new click replaced (`replaced`) sends no end on its follow socket: the
 * new one goes on there, as on the box. The events sockets hear of every end.
 */
/**
 * The cameras a follow left where they were (Stop, a take-over, the camera gone): a filter's rule waits until the camera is
 * sent home, as on the box (1k D13). A browser test says it of a camera with `window.__mockWaitForReturn`.
 */
const waiting = new Set<string>();

/** True while a filter's rule on the camera waits for the camera to come back. */
export function mockWaitingForReturn(cameraId: string): boolean {
  return waiting.has(cameraId);
}

/** The camera was left where a follow ended: its rule waits for it to come back. */
export function mockWaitForReturn(cameraId: string): void {
  waiting.add(cameraId);
}

/** The camera went home: its rule may start again. */
export function mockBackAtReturn(cameraId: string): void {
  waiting.delete(cameraId);
}

export function mockFollowEnded(
  cameraId: string,
  reason: FollowEndReason,
  by: string | null,
  replaced = false,
): void {
  const follow = running.get(cameraId);
  if (follow === undefined) return;
  running.delete(cameraId);
  if (reason === 'stopped' || reason === 'taken_over' || reason === 'camera_gone')
    waiting.add(cameraId);
  if (!replaced) sayToFollow(cameraId, { type: 'end', reason });
  emitMockAutotrack({
    cameraId,
    state: 'ended',
    trackId: follow.trackId,
    label: follow.label,
    startedBy: 'person',
    reason,
    ...(by === null ? {} : { by }),
    at: new Date().toISOString(),
  });
}

/** A mocked box offers its way to end a follow from outside. */
export function registerFollowEnder(
  end: (cameraId: string, reason: FollowEndReason, by?: string) => boolean,
): () => void {
  enders.add(end);
  return () => {
    enders.delete(end);
  };
}

/**
 * Ends the camera's follow as the box would for a reason of its own (a browser test's `window.__mockFollowEnd`): the
 * target lost, the longest follow reached, or `taken_over` by someone named. False when nothing was followed.
 */
export function endMockFollow(cameraId: string, reason: FollowEndReason, by?: string): boolean {
  let ended = false;
  for (const end of enders) ended = end(cameraId, reason, by) || ended;
  return ended;
}
