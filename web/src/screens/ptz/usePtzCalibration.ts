/*
 * The click-to-move calibration of the camera shown large. The box turns the camera by a known amount; the person clicks where the old middle of the picture went, once for pan
 * and once for tilt; the box stores the measured shares for the camera (`ptz.view_pan_share`, `ptz.view_tilt_share`), which the
 * Absolute move mode aims with.
 *
 * The session is the box's: whatever way it ends here (Done, Cancel, the view closing or changing camera), `end` is sent, which
 * puts the camera back where it started and lets go of it.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  type PtzCalibrationAxis,
} from '../../api/types';
import { describeError } from '../errors';

/** The smallest turn "I can't find it" goes down to, as a share of the first one. */
export const MIN_SCALE = 0.1;

export type CalibrationPhase =
  /** Asking the box to start. */
  | { kind: 'starting' }
  /** The person notes what is under the cross before the camera turns. */
  | { kind: 'note'; axis: PtzCalibrationAxis }
  /** The camera turned: the person clicks where that thing is now. */
  | { kind: 'find'; axis: PtzCalibrationAxis }
  /** Both shares are measured and stored. */
  | { kind: 'done'; pan: number; tilt: number }
  /**
   * The box would not start, or the session is gone: someone else took the camera (only Close is left), or the box's lease ran
   * out (restart: Start again is offered).
   */
  | { kind: 'failed'; restart: boolean };

export interface PtzCalibration {
  /** True from the request until the guide is closed. */
  active: boolean;
  phase: CalibrationPhase;
  /** What the last request came to when it failed, in the box's words; null when there is nothing to say. */
  message: string | null;
  /** True while a request is on its way: the buttons are pending and a click of the picture does nothing. */
  pending: boolean;
  /** True when "I can't find it" can turn the camera less again. */
  canTurnLess: boolean;
  /** Turns the camera for the axis being measured. */
  turn: () => void;
  /** Turns the camera half as far as the last time, from where it started. */
  turnLess: () => void;
  /** A click of the picture (0 to 1 from its top left, the whole picture): where the old middle is now. */
  pick: (point: { x: number; y: number }) => void;
  /** Done: the session ends and the guide closes. */
  finish: () => void;
  /** Cancel (or Close): the camera goes back, the session ends and the guide closes. */
  cancel: () => void;
  /** Starts again from the camera's position now, after the box's session ran out. */
  restart: () => void;
}

const errorText = (error: unknown) => {
  const text = describeError(error);
  return text.detail ? `${text.title}. ${text.detail}` : text.title;
};

/**
 * `enabled` is true while the camera is the large live picture; `requested` while the address asks for its calibration. It starts
 * once per request (the address drops it on `onStarted`); `onFinished` runs after Done (the capabilities are read again). The view
 * stopping being the large live picture ends the session, as closing does.
 */
export function usePtzCalibration(
  deviceId: string,
  enabled: boolean,
  requested: boolean,
  { onStarted, onFinished }: { onStarted?: () => void; onFinished?: () => void } = {},
): PtzCalibration {
  const api = useApi();
  /** The camera the guide is open for; null when it is shut. Set in render when a request comes, so the guide holds from that render on. */
  const [openFor, setOpenFor] = useState<string | null>(null);
  const [phase, setPhase] = useState<CalibrationPhase>({ kind: 'starting' });
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [scale, setScale] = useState(1);
  /** Counts the starts asked for: the effect below sends each once (StrictMode runs effects twice). */
  const [starts, setStarts] = useState(0);
  /** The camera and the request last seen: another camera shuts the guide; a new request opens it and asks for a start. */
  const asked = enabled && requested;
  const [seen, setSeen] = useState({ camera: deviceId, asked: false });
  if (seen.camera !== deviceId || seen.asked !== asked) {
    const otherCamera = seen.camera !== deviceId;
    setSeen({ camera: deviceId, asked });
    if (otherCamera) setOpenFor(null);
    if (asked && (otherCamera || !seen.asked)) {
      setOpenFor(deviceId);
      setPhase({ kind: 'starting' });
      setMessage(null);
      setScale(1);
      setPending(true);
      setStarts((count) => count + 1);
    }
  }
  // Playback, or the camera no longer shown large: the guide shuts (the effect below ends the session).
  if (!enabled && openFor !== null) {
    setOpenFor(null);
    setPending(false);
  }
  const active = enabled && openFor === deviceId;

  /** True while a request is on its way: a second press, or a click of the picture, does nothing. */
  const working = useRef(false);
  /** The camera a session of the box is open for; null when none is. */
  const session = useRef<string | null>(null);
  /** The start being made: an answer to an older one (another camera, the view gone, a newer start) is ended at once. */
  const attempt = useRef(0);
  /** The last start sent, so that StrictMode's second effect does not send it again. */
  const sent = useRef(0);
  const pan = useRef<number | null>(null);
  /** False once the view has gone: a start that answers after it is ended at once. */
  const alive = useRef(true);
  const callbacks = useRef({ onStarted, onFinished });
  useEffect(() => {
    callbacks.current = { onStarted, onFinished };
  });

  const settle = useCallback(() => {
    working.current = false;
    setPending(false);
  }, []);

  const close = useCallback(() => {
    const open = session.current;
    session.current = null;
    attempt.current += 1;
    settle();
    setOpenFor(null);
    setMessage(null);
    if (open !== null) {
      // The camera goes back and is let go of; a failure has nobody left to tell (the box returns it when its lease runs out).
      api.endPtzCalibration(open).catch(() => undefined);
    }
  }, [api, settle]);

  // The view gone half-way: the camera goes back and is let go of.
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      const open = session.current;
      session.current = null;
      working.current = false;
      if (open !== null) api.endPtzCalibration(open).catch(() => undefined);
    };
  }, [api]);

  // Another camera half-way: the last one goes back and is let go of (its guide shut in render).
  const lastCamera = useRef(deviceId);
  useEffect(() => {
    if (lastCamera.current === deviceId) return;
    lastCamera.current = deviceId;
    const open = session.current;
    session.current = null;
    attempt.current += 1;
    working.current = false;
    if (open !== null) api.endPtzCalibration(open).catch(() => undefined);
  }, [api, deviceId]);

  // Each start asked for, once.
  useEffect(() => {
    if (starts === 0 || sent.current === starts) return;
    sent.current = starts;
    const camera = deviceId;
    const mine = ++attempt.current;
    working.current = true;
    pan.current = null;
    api.startPtzCalibration(camera).then(
      () => {
        if (!alive.current || attempt.current !== mine) {
          // The view closed, moved to another camera or started again meanwhile: this one goes back and is let go of.
          api.endPtzCalibration(camera).catch(() => undefined);
          return;
        }
        session.current = camera;
        settle();
        setPhase({ kind: 'note', axis: 'pan' });
        callbacks.current.onStarted?.();
      },
      (error: unknown) => {
        if (!alive.current || attempt.current !== mine) return;
        settle();
        setPhase({ kind: 'failed', restart: false });
        setMessage(errorText(error));
        callbacks.current.onStarted?.();
      },
    );
  }, [api, deviceId, settle, starts]);

  // Playback, or the camera no longer shown large: the session ends as on Cancel (the guide shut in render).
  useEffect(() => {
    if (enabled) return;
    const open = session.current;
    session.current = null;
    attempt.current += 1;
    working.current = false;
    if (open !== null) api.endPtzCalibration(open).catch(() => undefined);
  }, [api, enabled]);

  /** Runs a request with the buttons pending; a second one while it is on its way does nothing. */
  const run = useCallback(
    (request: () => Promise<void>) => {
      if (working.current) return;
      working.current = true;
      setPending(true);
      void request().finally(settle);
    },
    [settle],
  );

  /**
   * A failed step or point. Someone else took the camera (ptz-busy) or the box's lease ran out (ptz-calibration-not-started): the
   * session is gone, so nothing is sent to end it. A step still moving the camera, unclear and inverted leave the camera turned
   * for another click or "I can't find it".
   */
  const failed = useCallback((error: unknown) => {
    setMessage(errorText(error));
    if (!(error instanceof ApiError)) return;
    const { type, moving } = error.problem;
    if (
      type === PROBLEM_PTZ_BUSY ||
      (type === PROBLEM_PTZ_CALIBRATION_NOT_STARTED && moving !== true)
    ) {
      session.current = null;
      setPhase({ kind: 'failed', restart: type === PROBLEM_PTZ_CALIBRATION_NOT_STARTED });
    }
  }, []);

  const step = useCallback(
    (axis: PtzCalibrationAxis, nextScale: number) => {
      const open = session.current;
      if (open === null) return;
      run(async () => {
        try {
          await api.stepPtzCalibration(open, axis, nextScale === 1 ? undefined : nextScale);
          if (session.current !== open) return;
          setScale(nextScale);
          setMessage(null);
          setPhase({ kind: 'find', axis });
        } catch (error) {
          if (session.current === open) failed(error);
        }
      });
    },
    [api, failed, run],
  );

  const turn = useCallback(() => {
    if (phase.kind === 'note') step(phase.axis, 1);
  }, [phase, step]);

  const canTurnLess = phase.kind === 'find' && scale > MIN_SCALE;
  const turnLess = useCallback(() => {
    if (phase.kind !== 'find' || scale <= MIN_SCALE) return;
    step(phase.axis, Math.max(MIN_SCALE, Math.round((scale / 2) * 1000) / 1000));
  }, [phase, scale, step]);

  const pick = useCallback(
    (point: { x: number; y: number }) => {
      const open = session.current;
      if (open === null || phase.kind !== 'find') return;
      const axis = phase.axis;
      run(async () => {
        try {
          const answer = await api.pointPtzCalibration(open, axis, point);
          if (session.current !== open) return;
          setMessage(null);
          if (axis === 'pan') {
            pan.current = answer.share;
            setScale(1);
            setPhase({ kind: 'note', axis: 'tilt' });
          } else {
            setPhase({ kind: 'done', pan: pan.current ?? 0, tilt: answer.share });
          }
        } catch (error) {
          if (session.current === open) failed(error);
        }
      });
    },
    [api, failed, phase, run],
  );

  const finish = useCallback(() => {
    close();
    callbacks.current.onFinished?.();
  }, [close]);

  /** Start again, after the box let the session go. */
  const restart = useCallback(() => {
    if (working.current) return;
    setPhase({ kind: 'starting' });
    setMessage(null);
    setScale(1);
    setPending(true);
    setStarts((count) => count + 1);
  }, []);

  return {
    active,
    phase,
    message,
    pending,
    canTurnLess,
    turn,
    turnLess,
    pick,
    finish,
    cancel: close,
    restart,
  };
}
