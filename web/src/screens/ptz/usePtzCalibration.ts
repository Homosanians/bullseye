/*
 * The click-to-move calibration of the camera shown large. The box turns the camera by a known amount and is told where the old middle of the picture went, once for pan and
 * once for tilt; it stores the measured shares for the camera (`ptz.view_pan_share`, `ptz.view_tilt_share`), which the Absolute
 * move mode aims with.
 *
 * Each axis is first measured from the picture: a frame before the
 * turn, a frame once the live picture has caught up, and the shift between them (src/video/imageShift.ts). When that fails, or
 * cannot be trusted, the person measures it by hand on anything easy to recognise (owner: "if auto fails (or bad quality) then
 * manual any point"): a click on it before the turn, a click on it after.
 *
 * The session is the box's: whatever way it ends here (Done, Cancel, the view closing or changing camera), `end` is sent, which
 * puts the camera back where it started and lets go of it.
 */
import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from 'react';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  type PtzCalibrationAxis,
} from '../../api/types';
import {
  caughtUp,
  estimateShift,
  holdsStill,
  judgeShift,
  type AxisMeasurement,
  type GrayFrame,
} from '../../video/imageShift';
import { describeError } from '../errors';

/** The smallest turn "I can't find it" goes down to, as a share of the first one. */
export const MIN_SCALE = 0.1;
/** How often the live picture is read while waiting for it to hold still, before a turn and after it. */
export const CATCH_UP_EVERY_MS = 300;
/** How long the live picture is waited for, before a turn or after it; past it the person measures by hand. */
export const CATCH_UP_LIMIT_MS = 6000;

/** How often the live picture is read while it is waited for, and for how long at most (milliseconds). */
export interface CalibrationTiming {
  everyMs: number;
  limitMs: number;
}

/** The waits of the measurement from the picture: `CATCH_UP_EVERY_MS` and `CATCH_UP_LIMIT_MS`, shorter in a test. */
export const CalibrationTimingContext = createContext<CalibrationTiming>({
  everyMs: CATCH_UP_EVERY_MS,
  limitMs: CATCH_UP_LIMIT_MS,
});
/**
 * The share of the usual turn the automatic measurement asks for: about 12% of the picture rather than a quarter, so that a share
 * stored far too large still moves the picture less than `MAX_SHIFT`, short of where the correlation wraps round.
 */
export const AUTO_SCALE = 0.5;

export interface PicturePoint {
  x: number;
  y: number;
}

export type CalibrationPhase =
  /** Asking the box to start. */
  | { kind: 'starting' }
  /** Ready to turn the camera and measure the turn from the picture. */
  | { kind: 'ready'; axis: PtzCalibrationAxis }
  /** The camera turns and the turn is measured from the picture: only Cancel is left. */
  | { kind: 'measuring'; axis: PtzCalibrationAxis }
  /** The picture could not measure it: the camera goes back to the start for the person to measure it by hand. */
  | { kind: 'returning'; axis: PtzCalibrationAxis }
  /** By hand: the person clicks something easy to recognise (`at`, null until then), then turns the camera. */
  | { kind: 'mark'; axis: PtzCalibrationAxis; at: PicturePoint | null }
  /** By hand: the camera turned, and the person clicks the thing at `at` again where it is now. */
  | { kind: 'find'; axis: PtzCalibrationAxis; at: PicturePoint }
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
  /** What the last step came to, or the box's words for a failure; null when there is nothing to say. */
  message: string | null;
  /** True while a request is on its way: the buttons are pending and a click of the picture does nothing. */
  pending: boolean;
  /** True when "I can't find it" can turn the camera less again. */
  canTurnLess: boolean;
  /** Where the person marked the thing to measure on (0 to 1 from the picture's top left); null when nothing is marked. */
  mark: PicturePoint | null;
  /** True while a click of the picture counts: it marks the thing to measure on, or finds it again. */
  picking: boolean;
  /** Turns the camera for the axis being measured. */
  turn: () => void;
  /** Turns the camera half as far as the last time, from where it started. */
  turnLess: () => void;
  /** A click of the picture (0 to 1 from its top left, the whole picture). */
  pick: (point: PicturePoint) => void;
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

/** Why the picture could not measure a turn, after "Couldn't measure it from the picture: ". */
const REJECTED: Record<
  Exclude<AxisMeasurement, { ok: true }>['reason'] | 'unreadable' | 'moving' | 'refused',
  string
> = {
  unreadable: 'the picture can’t be read',
  moving: 'the picture didn’t hold still',
  refused: 'Bullseye couldn’t use what it measured',
  unclear: 'the two pictures don’t match clearly enough',
  small: 'the picture hardly moved',
  across: 'the picture moved the wrong way, or something else moved',
  far: 'the picture moved too far',
};

const rejected = (reason: keyof typeof REJECTED) =>
  `Couldn’t measure it from the picture: ${REJECTED[reason]}.`;

export const MEASURED = 'Measured from the picture.';

/** True when an error means the box's session is gone: someone else took the camera, or its lease ran out. */
const sessionGone = (error: unknown) => {
  if (!(error instanceof ApiError)) return false;
  const { type, moving } = error.problem;
  return (
    type === PROBLEM_PTZ_BUSY || (type === PROBLEM_PTZ_CALIBRATION_NOT_STARTED && moving !== true)
  );
};

const wait = (ms: number) =>
  new Promise<void>((resolve) => {
    setTimeout(resolve, ms);
  });

/**
 * `enabled` is true while the camera is the large live picture; `requested` while the address asks for its calibration. It starts
 * once per request (the address drops it on `onStarted`); `onFinished` runs after Done (the capabilities are read again). The view
 * stopping being the large live picture ends the session, as closing does. `readFrame` reads the live picture now (null when it
 * can't be read).
 */
export function usePtzCalibration(
  deviceId: string,
  enabled: boolean,
  requested: boolean,
  {
    onStarted,
    onFinished,
    readFrame,
  }: {
    onStarted?: () => void;
    onFinished?: () => void;
    readFrame?: () => GrayFrame | null;
  } = {},
): PtzCalibration {
  const api = useApi();
  const timing = useContext(CalibrationTimingContext);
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
  /**
   * The start being made: an answer to an older one (another camera, the view gone, a newer start) is ended at once. Cancel bumps
   * it too, so that a measurement under way stops sending.
   */
  const attempt = useRef(0);
  /** The last start sent, so that StrictMode's second effect does not send it again. */
  const sent = useRef(0);
  const pan = useRef<number | null>(null);
  /** False once the view has gone: a start that answers after it is ended at once. */
  const alive = useRef(true);
  const callbacks = useRef({ onStarted, onFinished, readFrame, timing });
  useEffect(() => {
    callbacks.current = { onStarted, onFinished, readFrame, timing };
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
        setPhase({ kind: 'ready', axis: 'pan' });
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
      // A Cancel bumps the attempt and settles at once; a guide opened again meanwhile is not settled by this old request.
      const mine = attempt.current;
      void request().finally(() => {
        if (attempt.current === mine) settle();
      });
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
    if (sessionGone(error) && error instanceof ApiError) {
      session.current = null;
      setPhase({
        kind: 'failed',
        restart: error.problem.type === PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
      });
    }
  }, []);

  /** Keeps the share the box measured for an axis and moves on: to tilt after pan, to the result after tilt. */
  const measured = useCallback((axis: PtzCalibrationAxis, share: number) => {
    setScale(1);
    if (axis === 'pan') {
      pan.current = share;
      setPhase({ kind: 'ready', axis: 'tilt' });
    } else {
      setPhase({ kind: 'done', pan: pan.current ?? 0, tilt: share });
    }
  }, []);

  /**
   * The measurement from the picture was refused: the person measures the axis by hand. The first click must be on the picture
   * from the start, but the camera is turned, and the box only turns it back on `end` (a second `start` keeps the start position
   * but does not move the camera; see PtzService.StartCalibrationAsync and EndCalibrationAsync). So the session is ended, which
   * returns the camera, and started again from there: the same start position, the share already measured kept. Meanwhile no
   * session is held here, so a Cancel sends nothing more, and a start that answers after it is ended at once.
   */
  const fallBack = useCallback(
    async (open: string, axis: PtzCalibrationAxis, mine: number, text: string) => {
      const current = () => alive.current && attempt.current === mine;
      session.current = null;
      setMessage(text);
      setPhase({ kind: 'returning', axis });
      try {
        await api.endPtzCalibration(open);
      } catch (error) {
        if (!current()) return;
        // The box could not move the camera back and kept the session: Close ends it again.
        session.current = open;
        setMessage(errorText(error));
        setPhase({ kind: 'failed', restart: false });
        return;
      }
      if (!current()) return;
      try {
        await api.startPtzCalibration(open);
      } catch (error) {
        if (!current()) return;
        setMessage(errorText(error));
        setPhase({ kind: 'failed', restart: false });
        return;
      }
      if (!current()) {
        api.endPtzCalibration(open).catch(() => undefined);
        return;
      }
      session.current = open;
      setPhase({ kind: 'mark', axis, at: null });
    },
    [api],
  );

  /**
   * Reads the live picture every `everyMs` of the timing until `settled` holds for the frames read so far (oldest first), for at
   * most its `limitMs`. The frame it settled on; 'unreadable' when the picture can't be read, 'moving' when it never settled,
   * and null when the measurement was left meanwhile (Cancel, the view gone).
   */
  const settledFrame = useCallback(
    async (
      settled: (frames: readonly GrayFrame[]) => boolean,
      current: () => boolean,
    ): Promise<GrayFrame | 'unreadable' | 'moving' | null> => {
      const read = () => callbacks.current.readFrame?.() ?? null;
      const first = read();
      if (first === null) return 'unreadable';
      const frames = [first];
      const { everyMs, limitMs } = callbacks.current.timing;
      for (let waited = 0; waited < limitMs; waited += everyMs) {
        await wait(everyMs);
        if (!current()) return null;
        const latest = read();
        if (latest === null) return 'unreadable';
        frames.push(latest);
        if (frames.length > 3) frames.shift();
        if (settled(frames)) return latest;
      }
      return 'moving';
    },
    [],
  );

  /**
   * Turns the camera and measures the turn from the picture. The frame before the turn is taken once the picture holds still (it
   * may still show the camera coming back from the last axis, the live picture lagging); one that can't be read, or never holds
   * still, sends nothing: the camera is still at the start, ready for the person's first click. After the turn, a picture that
   * never catches up is measured by hand too.
   */
  const measure = useCallback(
    (axis: PtzCalibrationAxis) => {
      const open = session.current;
      if (open === null) return;
      run(async () => {
        const mine = attempt.current;
        const current = () => alive.current && attempt.current === mine && session.current === open;
        setMessage(null);
        setPhase({ kind: 'measuring', axis });
        const before = await settledFrame(holdsStill, current);
        if (before === null) return;
        if (before === 'unreadable' || before === 'moving') {
          setMessage(rejected(before));
          setPhase({ kind: 'mark', axis, at: null });
          return;
        }
        try {
          await api.stepPtzCalibration(open, axis, AUTO_SCALE);
        } catch (error) {
          if (!current()) return;
          failed(error);
          if (!sessionGone(error)) setPhase({ kind: 'ready', axis });
          return;
        }
        if (!current()) return;
        const after = await settledFrame((frames) => caughtUp(before, frames), current);
        if (after === null || !current()) return;
        const verdict: AxisMeasurement | { ok: false; reason: 'unreadable' | 'moving' } =
          after === 'unreadable' || after === 'moving'
            ? { ok: false, reason: after }
            : judgeShift(estimateShift(before, after), axis);
        if (!verdict.ok) {
          await fallBack(open, axis, mine, rejected(verdict.reason));
          return;
        }
        // Where the old middle went: what was there moved by the shift.
        const point = {
          x: Math.min(1, Math.max(0, 0.5 + verdict.dx)),
          y: Math.min(1, Math.max(0, 0.5 + verdict.dy)),
        };
        try {
          const answer = await api.pointPtzCalibration(open, axis, point);
          if (!current()) return;
          setMessage(MEASURED);
          measured(axis, answer.share);
        } catch (error) {
          if (!current()) return;
          if (sessionGone(error)) {
            failed(error);
            return;
          }
          // Inverted or unclear. From the picture that is no verdict: a shift past half the picture folds round to one the other
          // way, which the box calls an inverted axis. The person measures it by hand, and the box's answer to their clicks is
          // shown as it is.
          await fallBack(open, axis, mine, rejected('refused'));
        }
      });
    },
    [api, settledFrame, failed, fallBack, measured, run],
  );

  /** Turns the camera by hand's measure (`nextScale` of the usual turn), with the thing marked at `at`. */
  const step = useCallback(
    (axis: PtzCalibrationAxis, nextScale: number, at: PicturePoint) => {
      const open = session.current;
      if (open === null) return;
      run(async () => {
        try {
          await api.stepPtzCalibration(open, axis, nextScale === 1 ? undefined : nextScale);
          if (session.current !== open) return;
          setScale(nextScale);
          setMessage(null);
          setPhase({ kind: 'find', axis, at });
        } catch (error) {
          if (session.current === open) failed(error);
        }
      });
    },
    [api, failed, run],
  );

  const turn = useCallback(() => {
    if (phase.kind === 'ready') measure(phase.axis);
    else if (phase.kind === 'mark' && phase.at !== null) step(phase.axis, 1, phase.at);
  }, [measure, phase, step]);

  const canTurnLess = phase.kind === 'find' && scale > MIN_SCALE;
  const turnLess = useCallback(() => {
    if (phase.kind !== 'find' || scale <= MIN_SCALE) return;
    step(phase.axis, Math.max(MIN_SCALE, Math.round((scale / 2) * 1000) / 1000), phase.at);
  }, [phase, scale, step]);

  /**
   * The phase on screen, for a click of the picture: the picture holds on to `pick` until its own effect runs, which may be after a
   * click on the new step, so `pick` reads the phase here rather than from its closure.
   */
  const shown = useRef(phase);
  useLayoutEffect(() => {
    shown.current = phase;
  });

  const pick = useCallback(
    (point: PicturePoint) => {
      const open = session.current;
      const now = shown.current;
      if (open === null || working.current) return;
      if (now.kind === 'mark') {
        const marked: CalibrationPhase = { kind: 'mark', axis: now.axis, at: point };
        shown.current = marked;
        setPhase(marked);
        return;
      }
      if (now.kind !== 'find') return;
      const { axis, at } = now;
      // The box is told where the old middle went: the middle moved as the marked thing did.
      const middle = { x: 0.5 + (point.x - at.x), y: 0.5 + (point.y - at.y) };
      if (middle.x < 0 || middle.x > 1 || middle.y < 0 || middle.y > 1) {
        setMessage(
          'Those two clicks are too far apart to measure. Click the same thing again, or press “I can’t find it”.',
        );
        return;
      }
      run(async () => {
        try {
          const answer = await api.pointPtzCalibration(open, axis, middle);
          if (session.current !== open) return;
          setMessage(null);
          measured(axis, answer.share);
        } catch (error) {
          if (session.current === open) failed(error);
        }
      });
    },
    [api, failed, measured, run],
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
    mark: phase.kind === 'mark' || phase.kind === 'find' ? phase.at : null,
    picking: phase.kind === 'mark' || phase.kind === 'find',
    turn,
    turnLess,
    pick,
    finish,
    cancel: close,
    restart,
  };
}
