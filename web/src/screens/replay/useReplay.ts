import { useCallback, useContext, useEffect, useRef, useState } from 'react';
import { ApiError, NetworkError } from '../../api/client';
import { useApi } from '../../api/context';
import { isReplayTraceMessage } from '../../api/shapes';
import {
  PROBLEM_AI_UNAVAILABLE,
  PROBLEM_FORBIDDEN,
  PROBLEM_REPLAY_BUSY,
  PROBLEM_REPLAY_TOO_LONG,
  PROBLEM_VALIDATION,
  type ReplayEndInfo,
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
  /** How it ended, as the box said. */
  end?: ReplayEndInfo;
  error: ReplayError | null;
  /** The records so far; a new trace for each replay. */
  trace: ReplayTrace;
  /** Grows with every batch, so a screen redraws. */
  version: number;
  start(request: ReplayRequest): void;
  cancel(): void;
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
      return { reason: error.status === 404 ? 'no_recording' : 'unknown' };
  }
}

interface Active {
  generation: number;
  replayId: string | null;
  socket: WebSocketLike | null;
  /** Set once the box said the end, or the replay was cancelled here: a close then is not a drop. */
  over: boolean;
}

interface View {
  state: ReplayState;
  started?: ReplayStarted;
  info?: ReplayStartInfo;
  end?: ReplayEndInfo;
  error: ReplayError | null;
  trace: ReplayTrace;
  version: number;
}

const idle = (): View => ({ state: 'idle', error: null, trace: new ReplayTrace(), version: 0 });

export function useReplay(cameraId: string): Replay {
  const api = useApi();
  const factory = useContext(LiveSocketContext);
  const [view, setView] = useState<View>(idle);
  const active = useRef<Active | null>(null);
  const generation = useRef(0);

  /** Stops the replay running now, if one is: its socket closes and the box is told (a failed DELETE changes nothing here). */
  const stop = useCallback(() => {
    const current = active.current;
    active.current = null;
    generation.current += 1;
    if (!current || current.over) return false;
    current.over = true;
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
      const mine: Active = {
        generation: generation.current,
        replayId: null,
        socket: null,
        over: false,
      };
      active.current = mine;
      const current = () => active.current === mine && generation.current === mine.generation;
      setView({ state: 'starting', error: null, trace: new ReplayTrace(), version: 0 });

      api.startReplay(cameraId, request).then(
        (started) => {
          if (!current()) {
            // Cancelled or gone before the box answered: free the box at once.
            api.cancelReplay(cameraId, started.replayId).catch(() => undefined);
            return;
          }
          mine.replayId = started.replayId;
          const trace = new ReplayTrace(started.stream, started.offsetMs);
          setView({ state: 'running', started, error: null, trace, version: 0 });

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
            if (!isReplayTraceMessage(parsed) || parsed.replayId !== started.replayId) return;
            const { start: info, records, reachedMs, end } = parsed;
            if (records !== undefined || reachedMs !== undefined)
              trace.add(records ?? [], reachedMs);
            if (end !== undefined) {
              mine.over = true;
              active.current = null;
              socket.close();
            }
            setView((before) => ({
              ...before,
              ...(info ? { info } : {}),
              ...(end
                ? {
                    end,
                    state: end.state === 'done' || end.state === 'cancelled' ? end.state : 'failed',
                    error:
                      end.state === 'done' || end.state === 'cancelled'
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

  return {
    ...view,
    busy: view.state === 'starting' || view.state === 'running',
    start,
    cancel,
  };
}
