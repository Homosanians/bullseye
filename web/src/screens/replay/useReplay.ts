import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError, NetworkError } from '../../api/client';
import { useApi } from '../../api/context';
import { readReplayTraceMessage } from '../../api/shapes';
import {
  PROBLEM_AI_UNAVAILABLE,
  PROBLEM_FORBIDDEN,
  PROBLEM_REPLAY_BUSY,
  PROBLEM_REPLAY_TOO_LONG,
  PROBLEM_VALIDATION,
  type ReplayEndInfo,
  type ReplayProgressInfo,
  type ReplayRequest,
  type ReplayStarted,
  type ReplayStartInfo,
} from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import type { WebSocketLike } from '../../video/liveStream';
import { ReplayTrace } from './replayTrace';

/*
 * One analysis replay of one camera: start it, bind the replay's own events socket right after the
 * 201 (the box drops a replay no socket binds within 10 s), fill the trace in as its batches come,
 * and cancel it when asked, when another replay starts, or when the screen goes away. The socket
 * does not reconnect: a replay cannot resume, so a drop ends it as failed (`connection`).
 */

export type ReplayState = 'idle' | 'starting' | 'running' | 'done' | 'failed' | 'cancelled';

/** Why the box refused to start a replay, as codes the panel words. */
export const REPLAY_REFUSALS = [
  'replay_too_long',
  'replay_busy',
  'ai_unavailable',
  'no_recording',
  // "Main stream at full size" asked, and the main stream was not recorded for the span.
  'none',
  'validation',
  'forbidden',
  'network',
  'unknown',
] as const;

/**
 * Why a replay did not finish: a refusal (`REPLAY_REFUSALS`) or how it ended (`REPLAY_END_REASONS`),
 * with what the panel says beside it.
 */
export interface ReplayError {
  reason: string;
  /** With `replay_busy`: who is replaying now. */
  replayingUser?: string;
  /** With `replay_too_long`: the longest span. */
  maxSeconds?: number;
}

export interface Replay {
  state: ReplayState;
  /** True while a replay starts or runs (the Replay button waits). */
  busy: boolean;
  /** The 201: the stream, the offset, the notes and the values it runs with. */
  started?: ReplayStarted;
  /** The first message: the decoded size and the model. */
  info?: ReplayStartInfo;
  /**
   * What a running replay waits for before its first footage (its own model loading, the detector
   * busy with live cameras), as the box last said; gone once the footage comes.
   */
  progress?: ReplayProgressInfo;
  /** How it ended, as the box said. */
  end?: ReplayEndInfo;
  /**
   * Why it did not start, did not finish, or finished without reading all of the span: a done
   * replay with a reason (footage gone, not written, busy being read) keeps that reason here.
   */
  error: ReplayError | null;
  /** Done, but part of the span could not be read (`error` says why): never a clean finish. */
  partlyRead: boolean;
  /** The records so far; a new trace for each replay. */
  trace: ReplayTrace;
  /** Grows with every batch, so a screen redraws. */
  version: number;
  start: (request: ReplayRequest) => void;
  cancel: () => void;
}

/** A refusal of `POST devices/{id}/replay` as its code. */
export function refusalOf(error: unknown): ReplayError {
  if (error instanceof NetworkError) return { reason: 'network' };
  if (!(error instanceof ApiError)) return { reason: 'unknown' };
  const { problem } = error;
  switch (problem.type) {
    case PROBLEM_REPLAY_TOO_LONG:
      return {
        reason: 'replay_too_long',
        ...(problem.maxSeconds !== undefined ? { maxSeconds: problem.maxSeconds } : {}),
      };
    case PROBLEM_REPLAY_BUSY:
      return {
        reason: 'replay_busy',
        ...(problem.replayingUser !== undefined ? { replayingUser: problem.replayingUser } : {}),
      };
    case PROBLEM_AI_UNAVAILABLE:
      return { reason: 'ai_unavailable' };
    case PROBLEM_VALIDATION:
      return { reason: 'validation' };
    case PROBLEM_FORBIDDEN:
      return { reason: 'forbidden' };
    default:
      if (problem.reason === 'none') return { reason: 'none' };
      return { reason: error.status === 404 ? 'no_recording' : 'unknown' };
  }
}

interface Active {
  generation: number;
  /** Aborts the start while the box has not answered: a panel closed then frees the box at once. */
  starting: AbortController | null;
  replayId: string | null;
  socket: WebSocketLike | null;
  /** Set once the box said the end, or the replay was cancelled here: a close then is not a drop. */
  over: boolean;
}

interface View {
  /** The camera the replay is of: another camera's view reads as idle. */
  cameraId: string;
  state: ReplayState;
  started?: ReplayStarted;
  info?: ReplayStartInfo;
  progress?: ReplayProgressInfo;
  end?: ReplayEndInfo;
  error: ReplayError | null;
  trace: ReplayTrace;
  version: number;
}

const idle = (cameraId: string): View => ({
  cameraId,
  state: 'idle',
  error: null,
  trace: new ReplayTrace(),
  version: 0,
});

/** A done replay's end with a reason: a part of the span was not read. */
const partly = (end: ReplayEndInfo | undefined) => end?.state === 'done' && end.reason !== '';

export function useReplay(cameraId: string): Replay {
  const api = useApi();
  const factory = useContext(LiveSocketContext);
  const [view, setView] = useState<View>(() => idle(cameraId));
  const active = useRef<Active | null>(null);
  const generation = useRef(0);

  /** Stops the replay running now, if one is: its socket closes and the box is told (a failed DELETE changes nothing here). */
  const stop = useCallback(() => {
    const current = active.current;
    active.current = null;
    generation.current += 1;
    if (!current || current.over) return false;
    current.over = true;
    // Still starting: the request is called off, so the box releases the replay at once rather than
    // holding it until its start ends (it has no id yet to cancel).
    current.starting?.abort();
    current.socket?.close();
    if (current.replayId !== null) {
      api.cancelReplay(cameraId, current.replayId).catch(() => undefined);
    }
    return true;
  }, [api, cameraId]);

  const start = useCallback(
    (request: ReplayRequest) => {
      // "Replay again" while one runs: this user's own replay would answer busy.
      stop();
      const starting = new AbortController();
      const mine: Active = {
        generation: generation.current,
        starting,
        replayId: null,
        socket: null,
        over: false,
      };
      active.current = mine;
      const current = () => active.current === mine && generation.current === mine.generation;
      setView({ cameraId, state: 'starting', error: null, trace: new ReplayTrace(), version: 0 });

      api.startReplay(cameraId, request, starting.signal).then(
        (started) => {
          mine.starting = null;
          if (!current()) {
            // Cancelled or gone before the box answered: free the box at once.
            api.cancelReplay(cameraId, started.replayId).catch(() => undefined);
            return;
          }
          mine.replayId = started.replayId;
          const trace = new ReplayTrace(started.stream, started.offsetMs);
          setView({ cameraId, state: 'running', started, error: null, trace, version: 0 });

          const create = factory ?? ((address: string) => new WebSocket(address) as WebSocketLike);
          const socket = create(api.replaySocketUrl(started.replayId));
          mine.socket = socket;
          socket.onmessage = (message) => {
            if (!current() || typeof message.data !== 'string') return;
            let parsed: unknown;
            try {
              parsed = JSON.parse(message.data);
            } catch {
              return;
            }
            // Only this replay's messages; any other type is not for this socket.
            const read = readReplayTraceMessage(parsed);
            if (read?.replayId !== started.replayId) return;
            const { start: info, records, reachedMs, end, progress } = read;
            // A word of what the replay waits for carries no footage.
            if (progress === undefined && (records !== undefined || reachedMs !== undefined))
              trace.add(records ?? [], reachedMs);
            if (end !== undefined) {
              mine.over = true;
              active.current = null;
              socket.close();
            }
            setView((before) => ({
              ...before,
              ...(info ? { info, progress: undefined } : {}),
              ...(progress && !before.info ? { progress } : {}),
              ...(end
                ? {
                    end,
                    state: end.state === 'done' || end.state === 'cancelled' ? end.state : 'failed',
                    error:
                      end.state === 'cancelled' || (end.state === 'done' && end.reason === '')
                        ? null
                        : { reason: end.reason },
                  }
                : {}),
              version: trace.version,
            }));
          };
          socket.onclose = () => {
            if (!current() || mine.over) return;
            mine.over = true;
            active.current = null;
            setView((before) => ({
              ...before,
              state: 'failed',
              error: { reason: 'connection' },
            }));
          };
        },
        (error: unknown) => {
          mine.starting = null;
          if (!current()) return;
          active.current = null;
          setView((before) => ({ ...before, state: 'failed', error: refusalOf(error) }));
        },
      );
    },
    [api, cameraId, factory, stop],
  );

  const cancel = useCallback(() => {
    if (stop()) setView((before) => ({ ...before, state: 'cancelled' }));
  }, [stop]);

  // Leaving the screen, or another camera: the replay running now stops. Nothing has started at
  // mount, so StrictMode's extra unmount and mount changes nothing.
  useEffect(() => () => void stop(), [stop]);

  // Another camera: its replay starts from nothing, never with the last camera's trace.
  const fresh = useMemo(() => idle(cameraId), [cameraId]);
  const shown = view.cameraId === cameraId ? view : fresh;

  return {
    ...shown,
    busy: shown.state === 'starting' || shown.state === 'running',
    partlyRead: partly(shown.end),
    start,
    cancel,
  };
}
