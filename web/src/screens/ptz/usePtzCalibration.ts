/*
 * The click-to-move calibration of the camera shown large. The box turns the camera by a known amount and is
 * told where the old middle of the picture went, once for pan and
 * once for tilt; it stores the measured shares for the camera (`ptz.view_pan_share`, `ptz.view_tilt_share`), which the Absolute
 * move mode aims with.
 *
 * Each axis is first measured from the picture: a frame before the
 * turn, a frame once the live picture has caught up, and the shift between them (src/video/imageShift.ts). When that fails, or
 * cannot be trusted, the person measures it by hand on anything easy to recognise (owner): a click on it before the turn, a click
 * on it after.
 *
 * Each axis is measured twice (one short move was too small, above all on the vertical axis, and its error
 * would grow fast). The first measurement, from the picture or by hand, gives a share; a second, larger turn
 * sized from it (the old middle about 27.5% of the picture away) is then measured from the picture once each way, and the mean is
 * kept instead (an axis that turns unevenly). When both fail, the first is kept; it never falls back to clicks a
 * second time. Each measurement refused is told to the box with the next `step` or `end`, as a code from a fixed list, for its log.
 *
 * By hand, the turn goes toward the half of the picture the marked point is in, so that the picture slides it toward the middle
 *; "Turn the other way" turns it the other way.
 *
 * The guide opens on a choice of method: Automatic is the above; By hand measures each axis by
 * two clicks on one thing, then offers the fine measurement from the picture, which the person may skip. Nothing is sent to the box
 * until a method is chosen: opening the guide holds no camera, and a click of the picture meanwhile goes nowhere (no session).
 * The result offers to calibrate again: the session is ended (the camera goes back) and the guide shows the choice once more; the
 * next start waits for that end.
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
  PROBLEM_PTZ_CALIBRATION_NO_ROOM,
  type PtzCalibrationAxis,
  type PtzCalibrationDirection,
  type PtzCalibrationRefusal,
  type PtzCalibrationRefused,
  type PtzCalibrationStep,
} from '../../api/types';
import {
  FINE_MAX_SHIFT,
  MAX_SHIFT,
  caughtUp,
  estimateShift,
  holdsStill,
  judgeShift,
  matchCentre,
  type AxisMeasurement,
  type GrayFrame,
  type ShiftEstimate,
  type ShiftPrior,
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
 * Whether the guide offers the automatic measurement (the choice, "Try automatic again", "Refine automatically"). Off: the owner,
 * 2026-10-30, after it could not measure the Dahua ("Lets make it manual then. Maybe later again will make automatic again"): the
 * pan peak stayed faint (scores 4 to 5 under the gate of 9) and the tilt's middle patch matched weakly. The code and its tests stay,
 * behind this switch; tests turn it on.
 */
export const CalibrationMethodsContext = createContext<{ automatic: boolean }>({
  automatic: false,
});
/**
 * The share of the usual turn the automatic measurement asks for: about 12% of the picture rather than a quarter, so that a share
 * stored far too large still moves the picture less than `MAX_SHIFT`, short of where the correlation wraps round.
 */
export const AUTO_SCALE = 0.5;
/**
 * The share of the usual turn the fine measurement asks for: by the share the first measurement just stored, the old middle lands
 * 27.5% of the picture away (a quarter times 1.1). The centre patch is found only up to about 39%, and a first measurement can be a
 * third too high (the Dahua's tilt: 0.88 against about 0.67), which still lands near 36%. Aiming at 30% put that case on the edge,
 * and this is nearly as precise.
 */
export const FINE_SCALE = 1.1;
/** Two measurements of one axis further apart than this share of the first are said to disagree; the second is kept all the same. */
export const DISAGREEMENT = 0.35;
/**
 * The fine measurement turns both ways and keeps the mean: the two further apart than this share of their mean
 * are said to disagree (an axis that turns unevenly, or one measurement off); the mean is kept all the same.
 */
export const DIRECTIONS_DISAGREE = 0.25;

export interface PicturePoint {
  x: number;
  y: number;
}

/** A way the camera turns, as the person sees it on the picture. */
export type ScreenWay = 'left' | 'right' | 'up' | 'down';

const OPPOSITE: Record<ScreenWay, ScreenWay> = {
  left: 'right',
  right: 'left',
  up: 'down',
  down: 'up',
};

/** True when the camera's `axis` moves the picture left and right: its pan, unless its axes are swapped (`ptz.swap_axes`). */
export const movesAcross = (axis: PtzCalibrationAxis, swapped: boolean) =>
  (axis === 'pan') !== swapped;

/** The box's direction for a way on the picture: right and up are positive. */
export const directionOf = (way: ScreenWay): PtzCalibrationDirection =>
  way === 'right' || way === 'up' ? 'positive' : 'negative';

/** The way on the picture of a box's direction on `axis`. */
export const wayOf = (
  direction: PtzCalibrationDirection,
  axis: PtzCalibrationAxis,
  swapped: boolean,
): ScreenWay =>
  movesAcross(axis, swapped)
    ? direction === 'positive'
      ? 'right'
      : 'left'
    : direction === 'positive'
      ? 'up'
      : 'down';

/**
 * The way to turn for a point marked at `at`: toward the half it is in, so the picture slides it toward the
 * middle and it stays in view.
 */
export const wayToward = (
  axis: PtzCalibrationAxis,
  swapped: boolean,
  at: PicturePoint,
): ScreenWay =>
  movesAcross(axis, swapped) ? (at.x < 0.5 ? 'left' : 'right') : at.y < 0.5 ? 'up' : 'down';

/**
 * Where a step should have moved the picture, by the share in use (as a share of it, right and down positive): a quarter of the
 * picture times `scale` and the part of the turn the camera made, against the way it turned (a turn right slides the picture left,
 * a turn up slides it down).
 */
export function priorOf(step: PtzCalibrationStep, scale: number, swapped: boolean): ShiftPrior {
  const size = 0.25 * scale * step.reached;
  const positive = step.direction === 'positive';
  return movesAcross(step.axis, swapped)
    ? { dx: positive ? -size : size, dy: 0 }
    : { dx: 0, dy: positive ? size : -size };
}

/** How the turns are measured: from the picture (clicks as the fallback), or by the person's clicks. */
export type CalibrationMethod = 'auto' | 'hand';

export type CalibrationPhase =
  /** The guide is open on the choice of method; nothing is sent to the box yet. */
  | { kind: 'choose' }
  /** Asking the box to start. */
  | { kind: 'starting' }
  /** Ready to turn the camera and measure the turn from the picture. */
  | { kind: 'ready'; axis: PtzCalibrationAxis }
  /**
   * The camera turns and the turn is measured from the picture: only Cancel is left. `stage` 1 is the first measurement, 2 the
   * fine one that follows it, once each way (`direction`).
   */
  | {
      kind: 'measuring';
      axis: PtzCalibrationAxis;
      stage: 1 | 2;
      direction?: PtzCalibrationDirection;
    }
  /** The picture could not measure it: the camera goes back to the start for the person to measure it by hand. */
  | { kind: 'returning'; axis: PtzCalibrationAxis }
  /** By hand: the person clicks something easy to recognise (`at`, null until then), then turns the camera. */
  | { kind: 'mark'; axis: PtzCalibrationAxis; at: PicturePoint | null }
  /** By hand: the camera turned (`direction`), and the person clicks the thing at `at` again where it is now. */
  | {
      kind: 'find';
      axis: PtzCalibrationAxis;
      at: PicturePoint;
      direction: PtzCalibrationDirection;
    }
  /** By hand: the clicks stored `share`; the fine measurement from the picture is offered, or skipped. */
  | { kind: 'offer'; axis: PtzCalibrationAxis; share: number }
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
  /** Starts the session, measuring by `method`. */
  choose: (method: CalibrationMethod) => void;
  /** By hand: the fine measurement from the picture, on the offer. */
  refine: () => void;
  /** By hand: the clicks' share is kept, without the fine measurement. */
  skip: () => void;
  /** From the result: the session ends (the camera goes back) and the guide shows the choice again. */
  again: () => void;
  /** True on a step by hand the automatic method fell back to: the automatic measurement can be tried again. */
  canRetry: boolean;
  /** From that step: measures the axis automatically again (the camera is back at the start; earlier axes are kept). */
  retry: () => void;
  /** True when the camera's axes are swapped: its pan moves the picture up and down. */
  swapped: boolean;
  /**
   * By hand, once a point is marked: the way "Turn the camera" turns it, toward the half the point is in; null until then (and
   * on any other step).
   */
  turnWay: ScreenWay | null;
  /** Turns the camera for the axis being measured: automatically, or by hand toward `turnWay`. */
  turn: () => void;
  /** By hand: turns the camera the other way to `turnWay`, for when that side has no room. */
  turnOther: () => void;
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

/** Why the picture could not measure a turn. */
type Rejection =
  Exclude<AxisMeasurement, { ok: true }>['reason'] | 'unreadable' | 'moving' | 'refused' | 'patch';

/** Why the picture could not measure a turn, after "Couldn't measure it from the picture: ". */
const REJECTED: Record<Rejection, string> = {
  unreadable: 'the picture can’t be read',
  moving: 'the picture didn’t hold still',
  refused: 'Bullseye couldn’t use what it measured',
  unclear: 'the two pictures don’t match clearly enough',
  small: 'the picture hardly moved',
  across: 'the picture moved the wrong way, or something else moved',
  far: 'the picture moved too far',
  offPrior: 'the picture didn’t move as the camera turned',
  patch: 'the middle of the picture couldn’t be found again',
};

/** The code the box logs for each, from its fixed list. */
const REFUSAL_CODES: Record<Rejection, PtzCalibrationRefusal> = {
  unreadable: 'unreadable',
  moving: 'not_still',
  refused: 'refused_point',
  unclear: 'low_confidence',
  small: 'too_small',
  across: 'crosswise',
  far: 'too_large',
  offPrior: 'off_prior',
  patch: 'patch_weak',
};

const rejected = (reason: Rejection) => `Couldn’t measure it automatically: ${REJECTED[reason]}.`;

/** The fine measurement failed: the first one stays. */
const keptFirst = (reason: Rejection) => `Kept the first measurement: ${REJECTED[reason]}.`;

/** The camera had no room to turn either way for the fine measurement: the first one stays. */
export const NO_ROOM_EITHER_WAY = 'Kept the first measurement: the camera had no room to turn.';

const percent = (share: number) => `${String(Math.round(share * 100))}%`;

/** The fine measurement differs from the first by more than `DISAGREEMENT`: it is kept, the person is told. */
const disagreed = (first: number, second: number) =>
  `The two measurements disagreed (${percent(first)}, then ${percent(second)}). Kept the second, the more precise one.`;

/** The two ways of the fine measurement differ by more than `DIRECTIONS_DISAGREE`: the mean is kept, the person is told. */
const waysDisagreed = (one: number, other: number, mean: number) =>
  `The two directions disagreed (${percent(one)} and ${percent(other)}). Kept the average, ${percent(mean)}.`;

export const MEASURED = 'Measured automatically.';

/** A confidence as the box takes it: 0 to 1000 (a shift with no runner-up at all is infinitely clear, which JSON can't say). */
const sentConfidence = (confidence: number) =>
  Number.isNaN(confidence) ? 0 : Math.min(1000, Math.max(0, confidence));

/** A shift as the box takes it: -1 to 1 of the picture. */
const sentShift = (shift: number) =>
  Number.isFinite(shift) ? Math.min(1, Math.max(-1, shift)) : 0;

/** A refusal for the box's log; the numbers when the measurement got that far. */
function refusalOf(
  reason: Rejection,
  axis: PtzCalibrationAxis,
  stage: 1 | 2,
  estimate?: ShiftEstimate,
  direction?: PtzCalibrationDirection,
): PtzCalibrationRefused {
  return {
    reason: REFUSAL_CODES[reason],
    axis,
    stage,
    ...(direction ? { direction } : {}),
    ...(estimate
      ? {
          confidence: sentConfidence(estimate.confidence),
          dx: sentShift(estimate.dx),
          dy: sentShift(estimate.dy),
        }
      : {}),
  };
}

/** What a measurement from the picture came to. */
type AutoResult =
  /**
   * Measured: the share the box stored (`share`, a mean when it was told one to average with) and the one this turn measured
   * (`measured`); `after` is the picture after the turn.
   */
  | { kind: 'measured'; share: number; measured: number; after: GrayFrame }
  /**
   * Refused by the page (or the box would not use it); `stepped` when the camera was turned for it and is not back yet, and `after`
   * the picture of that turn when it could be read.
   */
  | {
      kind: 'refused';
      reason: Rejection;
      stepped: boolean;
      refusal: PtzCalibrationRefused;
      after?: GrayFrame;
    }
  /** A step or point failed with the box's answer. */
  | { kind: 'failed'; error: unknown };

/** True when the box refused a step with a direction: the camera is at the end of its turn that way, and nothing moved. */
const noRoom = (error: unknown) =>
  error instanceof ApiError && error.problem.type === PROBLEM_PTZ_CALIBRATION_NO_ROOM;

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
 * `enabled` is true while the camera is the large live picture; `requested` while the address asks for its calibration. The guide
 * opens once per request, on the choice of method (the address drops the ask on `onOpened`), and the session starts on the choice;
 * `onFinished` runs after Done (the capabilities are read again). The view stopping being the large live picture ends the session,
 * as closing does. `readFrame` reads the live picture now (null when it can't be read).
 */
export function usePtzCalibration(
  deviceId: string,
  enabled: boolean,
  requested: boolean,
  {
    onOpened,
    onFinished,
    readFrame,
  }: {
    onOpened?: () => void;
    onFinished?: () => void;
    readFrame?: () => GrayFrame | null;
  } = {},
): PtzCalibration {
  const api = useApi();
  const timing = useContext(CalibrationTimingContext);
  const { automatic } = useContext(CalibrationMethodsContext);
  /** The camera the guide is open for; null when it is shut. Set in render when a request comes, so the guide holds from that render on. */
  const [openFor, setOpenFor] = useState<string | null>(null);
  const [phase, setPhase] = useState<CalibrationPhase>({ kind: 'choose' });
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [scale, setScale] = useState(1);
  /** Counts the starts asked for: the effect below sends each once (StrictMode runs effects twice). */
  const [starts, setStarts] = useState(0);
  /** The method chosen, for what the guide offers (the callbacks read `method`). */
  const [chosen, setChosen] = useState<CalibrationMethod>('auto');
  /** Counts the openings of the guide: the address drops its ask once for each. */
  const [opens, setOpens] = useState(0);
  /** The camera and the request last seen: another camera shuts the guide; a new request opens it on the choice. */
  const asked = enabled && requested;
  const [seen, setSeen] = useState({ camera: deviceId, asked: false });
  if (seen.camera !== deviceId || seen.asked !== asked) {
    const otherCamera = seen.camera !== deviceId;
    setSeen({ camera: deviceId, asked });
    if (otherCamera) setOpenFor(null);
    if (asked && (otherCamera || !seen.asked)) {
      setOpenFor(deviceId);
      setPhase({ kind: 'choose' });
      setMessage(null);
      setScale(1);
      setPending(false);
      setOpens((count) => count + 1);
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
  /** A refusal of a measurement from the picture not yet told to the box: it goes with the next `step` or `end`. */
  const waiting = useRef<PtzCalibrationRefused | null>(null);
  /** False once the view has gone: a start that answers after it is ended at once. */
  const alive = useRef(true);
  /** The method chosen for this session: read by the callbacks, whichever render made them. */
  const method = useRef<CalibrationMethod>('auto');
  /** By hand: the picture of the turn just measured by clicks, for the fine measurement offered after it. */
  const offered = useRef<GrayFrame | null>(null);
  /** Whether the camera's axes are swapped, from the box's start: which way of the picture each axis moves (`movesAcross`). */
  const swapped = useRef(false);
  const [swap, setSwap] = useState(false);
  const swappedAxes = useCallback((value: boolean) => {
    swapped.current = value;
    setSwap(value);
  }, []);
  /** The end of the last session, sent by Calibrate again: the next start waits for it, so the camera is back first. */
  const ending = useRef<Promise<unknown> | null>(null);
  /** The last opening whose ask the address dropped. */
  const dropped = useRef(0);
  const callbacks = useRef({ onOpened, onFinished, readFrame, timing });
  useEffect(() => {
    callbacks.current = { onOpened, onFinished, readFrame, timing };
  });

  // Each opening: the address drops its ask (a reload shows plain Live, with nothing held).
  useEffect(() => {
    if (opens === 0 || dropped.current === opens) return;
    dropped.current = opens;
    callbacks.current.onOpened?.();
  }, [opens]);

  const settle = useCallback(() => {
    working.current = false;
    setPending(false);
  }, []);

  /**
   * Ends the session held here, if one is, with the refusal waiting to be told to the box: the camera goes back and is let go of.
   * A failure has nobody left to tell (the box returns it when its lease runs out). Resolves once the box has answered.
   */
  const endSession = useCallback((): Promise<unknown> => {
    const open = session.current;
    session.current = null;
    attempt.current += 1;
    if (open === null) return Promise.resolve();
    const refused = waiting.current;
    waiting.current = null;
    return (
      refused === null ? api.endPtzCalibration(open) : api.endPtzCalibration(open, refused)
    ).catch(() => undefined);
  }, [api]);

  const close = useCallback(() => {
    void endSession();
    settle();
    setOpenFor(null);
    setMessage(null);
  }, [endSession, settle]);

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
    waiting.current = null;
    offered.current = null;
    // After Calibrate again, the last session's end first: the box keeps the position a start finds as the one to go back to.
    const before: Promise<unknown> = ending.current ?? Promise.resolve();
    ending.current = null;
    void before
      .then(async (): Promise<boolean> => {
        if (!alive.current || attempt.current !== mine) return false;
        swappedAxes((await api.startPtzCalibration(camera)).swapAxes);
        return true;
      })
      .then(
        (started: boolean) => {
          if (!started) return;
          if (!alive.current || attempt.current !== mine) {
            // The view closed, moved to another camera or started again meanwhile: this one goes back and is let go of.
            api.endPtzCalibration(camera).catch(() => undefined);
            return;
          }
          session.current = camera;
          settle();
          setPhase(
            method.current === 'hand'
              ? { kind: 'mark', axis: 'pan', at: null }
              : { kind: 'ready', axis: 'pan' },
          );
        },
        (error: unknown) => {
          if (!alive.current || attempt.current !== mine) return;
          settle();
          setPhase({ kind: 'failed', restart: false });
          setMessage(errorText(error));
        },
      );
  }, [api, deviceId, settle, starts, swappedAxes]);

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
      setPhase(
        method.current === 'hand'
          ? { kind: 'mark', axis: 'tilt', at: null }
          : { kind: 'ready', axis: 'tilt' },
      );
    } else {
      setPhase({ kind: 'done', pan: pan.current ?? 0, tilt: share });
    }
  }, []);

  /**
   * Turns the camera back to the start, telling the box `refused` for its log, when a measurement from the picture left it turned:
   * the box only turns it back on `end` (a second `start` keeps the start position but does not move the camera; see
   * PtzService.StartCalibrationAsync and EndCalibrationAsync). So the session is ended, which returns the camera, and started again
   * from there: the same start position, the shares already measured kept. Meanwhile no session is held here, so a Cancel sends
   * nothing more, and a start that answers after it is ended at once. False when it could not (the guide then says so) or the
   * measurement was left meanwhile.
   */
  const goBack = useCallback(
    async (
      open: string,
      axis: PtzCalibrationAxis,
      mine: number,
      refused: PtzCalibrationRefused,
    ): Promise<boolean> => {
      const current = () => alive.current && attempt.current === mine;
      session.current = null;
      setPhase({ kind: 'returning', axis });
      try {
        await api.endPtzCalibration(open, refused);
      } catch (error) {
        if (!current()) return false;
        // The box could not move the camera back and kept the session: Close ends it again.
        session.current = open;
        setMessage(errorText(error));
        setPhase({ kind: 'failed', restart: false });
        return false;
      }
      if (!current()) return false;
      try {
        swappedAxes((await api.startPtzCalibration(open)).swapAxes);
      } catch (error) {
        if (!current()) return false;
        setMessage(errorText(error));
        setPhase({ kind: 'failed', restart: false });
        return false;
      }
      if (!current()) {
        api.endPtzCalibration(open).catch(() => undefined);
        return false;
      }
      session.current = open;
      return true;
    },
    [api, swappedAxes],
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

  /** Sends a step, with the refusal waiting to be told to the box, if there is one; `direction` when the way is chosen here. */
  const sendStep = useCallback(
    (
      open: string,
      axis: PtzCalibrationAxis,
      scale: number | undefined,
      direction?: PtzCalibrationDirection,
    ) => {
      const refused = waiting.current;
      waiting.current = null;
      if (direction !== undefined) {
        return api.stepPtzCalibration(open, axis, scale, refused ?? undefined, direction);
      }
      return refused === null
        ? api.stepPtzCalibration(open, axis, scale)
        : api.stepPtzCalibration(open, axis, scale, refused);
    },
    [api],
  );

  /**
   * Turns the camera by `scale` (`AUTO_SCALE` for the first measurement, `FINE_SCALE` for the fine one), `direction` when one is
   * asked (the fine one turns both ways), and measures the turn from the picture: the whole picture's shift, looked for only around
   * where the step should have moved it (its answer: the way it turned and how much of the turn it made, `priorOf`), then where the
   * patch at its middle went (src/video/imageShift.ts), which is the old middle's new place and is sent as the point, with
   * `averageWith` when the other way measured a share first. The frame before the turn is taken once the picture holds still (it may
   * still show the camera coming back from the last turn, the live picture lagging): after `turned`, the picture of that last turn,
   * once it is no longer that one. A frame that can't be read or never holds still sends no turn. Null when the measurement was left
   * meanwhile.
   */
  const autoMeasure = useCallback(
    async (
      open: string,
      axis: PtzCalibrationAxis,
      stage: 1 | 2,
      current: () => boolean,
      turned: GrayFrame | null,
      direction?: PtzCalibrationDirection,
      averageWith?: number,
    ): Promise<AutoResult | null> => {
      let way = direction;
      const refuse = (
        reason: Rejection,
        stepped: boolean,
        estimate?: ShiftEstimate,
        after?: GrayFrame,
      ): AutoResult => ({
        kind: 'refused',
        reason,
        stepped,
        refusal: refusalOf(reason, axis, stage, estimate, way),
        ...(after ? { after } : {}),
      });
      const before = await settledFrame(
        turned === null ? holdsStill : (frames) => caughtUp(turned, frames),
        current,
      );
      if (before === null) return null;
      if (before === 'unreadable' || before === 'moving') return refuse(before, false);
      const scale = stage === 1 ? AUTO_SCALE : FINE_SCALE;
      const maxShift = stage === 1 ? MAX_SHIFT : FINE_MAX_SHIFT;
      let stepped: PtzCalibrationStep;
      try {
        stepped = await sendStep(open, axis, scale, direction);
      } catch (error) {
        return current() ? { kind: 'failed', error } : null;
      }
      way = stepped.direction;
      if (!current()) return null;
      const after = await settledFrame((frames) => caughtUp(before, frames), current);
      if (after === null || !current()) return null;
      if (after === 'unreadable' || after === 'moving') return refuse(after, true);
      const estimate = estimateShift(
        before,
        after,
        priorOf(stepped, scale, swapped.current),
        maxShift,
      );
      const along = movesAcross(axis, swapped.current) ? 'x' : 'y';
      const verdict = judgeShift(estimate, along, maxShift);
      if (!verdict.ok) return refuse(verdict.reason, true, estimate, after);
      const middle = matchCentre(before, after, estimate);
      if (!middle.ok) return refuse('patch', true, estimate, after);
      // Where the old middle went: what was at the middle moved by the patch's shift.
      const point = {
        x: Math.min(1, Math.max(0, 0.5 + middle.dx)),
        y: Math.min(1, Math.max(0, 0.5 + middle.dy)),
      };
      try {
        const answer = await api.pointPtzCalibration(
          open,
          axis,
          point,
          {
            confidence: sentConfidence(estimate.confidence),
            dx: sentShift(middle.dx),
            dy: sentShift(middle.dy),
            stage,
            coarseDx: sentShift(estimate.dx),
            coarseDy: sentShift(estimate.dy),
            direction: stepped.direction,
          },
          averageWith,
        );
        return current()
          ? { kind: 'measured', share: answer.share, measured: answer.measured, after }
          : null;
      } catch (error) {
        if (!current()) return null;
        if (sessionGone(error)) return { kind: 'failed', error };
        // Inverted or unclear. From the picture that is no verdict: a shift past half the picture folds round to one the other
        // way, which the box calls an inverted axis. The camera is still turned.
        return refuse('refused', true, { ...estimate, dx: middle.dx, dy: middle.dy }, after);
      }
    },
    [api, sendStep, settledFrame],
  );

  /**
   * The fine measurement of an axis whose first measurement stored `first`: a larger turn sized from it, once each way (owner,
   * 2026-10-30: an axis that turns unevenly, the Dahua's tilt measuring 0.61 at a small turn and 0.72 at a larger one), the second
   * sent with the first's share so that the box keeps the mean. A way the box has no room for is skipped, and a way refused from the
   * picture leaves the other; the one that measured is kept alone. `turned` is the picture of the first turn (null when it could not
   * be read). When both fail the first share stays and the person is told why; it never falls back to clicks. Runs inside the
   * request that measured the first.
   */
  const refine = useCallback(
    async (
      open: string,
      axis: PtzCalibrationAxis,
      mine: number,
      first: number,
      turned: GrayFrame | 'unreadable',
    ) => {
      const current = () => alive.current && attempt.current === mine && session.current === open;
      if (turned === 'unreadable') {
        waiting.current = refusalOf('unreadable', axis, 2);
        setMessage(keptFirst('unreadable'));
        measured(axis, first);
        return;
      }
      setMessage(null);
      let picture: GrayFrame | null = turned;
      /** What each way measured, in order: the share it measured, and the share the box kept after it. */
      const ways: { measured: number; kept: number }[] = [];
      let reason: Rejection | null = null;
      for (const direction of ['positive', 'negative'] as const) {
        setPhase({ kind: 'measuring', axis, stage: 2, direction });
        const fine = await autoMeasure(
          open,
          axis,
          2,
          current,
          picture,
          direction,
          ways[0]?.measured,
        );
        if (fine === null) return;
        if (fine.kind === 'failed') {
          // No room that way: nothing moved, and the other way is tried.
          if (noRoom(fine.error)) continue;
          failed(fine.error);
          if (!sessionGone(fine.error)) measured(axis, ways.at(-1)?.kept ?? first);
          return;
        }
        if (fine.kind === 'refused') {
          reason ??= fine.reason;
          if (fine.stepped) {
            if (!(await goBack(open, axis, mine, fine.refusal))) return;
            // The next picture before waits for the camera to be back from this turn.
            picture = fine.after ?? null;
          } else {
            waiting.current = fine.refusal;
          }
          continue;
        }
        ways.push({ measured: fine.measured, kept: fine.share });
        picture = fine.after;
      }
      const [one, other] = ways;
      if (one === undefined) {
        setMessage(reason === null ? NO_ROOM_EITHER_WAY : keptFirst(reason));
        measured(axis, first);
        return;
      }
      const kept = (other ?? one).kept;
      const fineAgainstFirst = Math.abs(kept - first) > DISAGREEMENT * first;
      if (
        other !== undefined &&
        Math.abs(one.measured - other.measured) >
          DIRECTIONS_DISAGREE * ((one.measured + other.measured) / 2)
      ) {
        setMessage(waysDisagreed(one.measured, other.measured, kept));
      } else {
        setMessage(fineAgainstFirst ? disagreed(first, kept) : MEASURED);
      }
      measured(axis, kept);
    },
    [autoMeasure, failed, goBack, measured],
  );

  /**
   * Measures an axis automatically, first by `AUTO_SCALE` toward the side with more room, then finely both ways (`refine`). When
   * the first measurement fails the person measures it by hand on anything easy to recognise, from the start: a camera turned for
   * it is turned back first (`goBack`).
   */
  const measure = useCallback(
    (axis: PtzCalibrationAxis) => {
      const open = session.current;
      if (open === null) return;
      run(async () => {
        const mine = attempt.current;
        const current = () => alive.current && attempt.current === mine && session.current === open;
        setMessage(null);
        setPhase({ kind: 'measuring', axis, stage: 1 });
        const first = await autoMeasure(open, axis, 1, current, null);
        if (first === null) return;
        if (first.kind === 'failed') {
          failed(first.error);
          if (!sessionGone(first.error)) setPhase({ kind: 'ready', axis });
          return;
        }
        if (first.kind === 'refused') {
          setMessage(rejected(first.reason));
          if (!first.stepped) {
            // Nothing was turned: the camera is at the start, ready for the person's first click. The box hears of it with the turn.
            waiting.current = first.refusal;
            setPhase({ kind: 'mark', axis, at: null });
            return;
          }
          if (await goBack(open, axis, mine, first.refusal)) {
            setPhase({ kind: 'mark', axis, at: null });
          }
          return;
        }
        await refine(open, axis, mine, first.share, first.after);
      });
    },
    [autoMeasure, failed, goBack, refine, run],
  );

  /**
   * Turns the camera by hand's measure (`nextScale` of the usual turn) the way `direction` says, with the thing marked at `at`. No
   * room that way leaves the step as it is, with the box's words: "Turn the other way" is the way out.
   */
  const step = useCallback(
    (
      axis: PtzCalibrationAxis,
      nextScale: number,
      at: PicturePoint,
      direction: PtzCalibrationDirection,
    ) => {
      const open = session.current;
      if (open === null) return;
      run(async () => {
        try {
          await sendStep(open, axis, nextScale === 1 ? undefined : nextScale, direction);
          if (session.current !== open) return;
          setScale(nextScale);
          setMessage(null);
          setPhase({ kind: 'find', axis, at, direction });
        } catch (error) {
          if (session.current === open) failed(error);
        }
      });
    },
    [failed, run, sendStep],
  );

  /** By hand, once a point is marked: toward the half it is in. */
  const turnWay =
    phase.kind === 'mark' && phase.at !== null ? wayToward(phase.axis, swap, phase.at) : null;

  const turn = useCallback(() => {
    if (phase.kind === 'ready') measure(phase.axis);
    else if (phase.kind === 'mark' && phase.at !== null) {
      const way = wayToward(phase.axis, swapped.current, phase.at);
      step(phase.axis, 1, phase.at, directionOf(way));
    }
  }, [measure, phase, step]);

  const turnOther = useCallback(() => {
    if (phase.kind !== 'mark' || phase.at === null) return;
    const way = OPPOSITE[wayToward(phase.axis, swapped.current, phase.at)];
    step(phase.axis, 1, phase.at, directionOf(way));
  }, [phase, step]);

  /**
   * The automatic method fell back to clicks: the automatic measurement is tried again for the axis. The fallback already put the
   * camera back at the start (`end`, then `start`), or never turned it, and a mark only clicked turns nothing; the refusal still
   * waiting goes with the turn. The axes already measured stay.
   */
  const canRetry = chosen === 'auto' && phase.kind === 'mark';
  const retry = useCallback(() => {
    if (phase.kind === 'mark') measure(phase.axis);
  }, [measure, phase]);

  const canTurnLess = phase.kind === 'find' && scale > MIN_SCALE;
  const turnLess = useCallback(() => {
    if (phase.kind !== 'find' || scale <= MIN_SCALE) return;
    // The same way as the turn before: the other way could push the marked point out of the picture.
    step(
      phase.axis,
      Math.max(MIN_SCALE, Math.round((scale / 2) * 1000) / 1000),
      phase.at,
      phase.direction,
    );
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
        const mine = attempt.current;
        // The picture of the turn, for the fine measurement that follows: it waits for the picture to be no longer this one.
        const turned = callbacks.current.readFrame?.() ?? null;
        let share: number;
        try {
          share = (await api.pointPtzCalibration(open, axis, middle)).share;
        } catch (error) {
          if (session.current === open) failed(error);
          return;
        }
        if (session.current !== open) return;
        if (method.current === 'hand' && !automatic) {
          // Manual only (the automatic measurement is switched off): the clicks' share is kept, as a Skip would.
          setMessage(null);
          measured(axis, share);
          return;
        }
        if (method.current === 'hand') {
          // By hand the fine measurement is offered, not run: the person may skip it.
          offered.current = turned;
          setMessage(null);
          setPhase({ kind: 'offer', axis, share });
          return;
        }
        await refine(open, axis, mine, share, turned ?? 'unreadable');
      });
    },
    [api, automatic, failed, measured, refine, run],
  );

  /** By hand: the fine measurement from the picture, as after a measurement by hand in the automatic method. */
  const refineOffered = useCallback(() => {
    const open = session.current;
    const now = shown.current;
    if (open === null || now.kind !== 'offer') return;
    const turned = offered.current;
    offered.current = null;
    run(() => refine(open, now.axis, attempt.current, now.share, turned ?? 'unreadable'));
  }, [refine, run]);

  /** By hand: the clicks' share is kept; nothing is sent. */
  const skip = useCallback(() => {
    const now = shown.current;
    if (working.current || now.kind !== 'offer') return;
    offered.current = null;
    setMessage(null);
    measured(now.axis, now.share);
  }, [measured]);

  /** Starts a session measuring by `picked`, from the choice. */
  const choose = useCallback((picked: CalibrationMethod) => {
    if (working.current) return;
    method.current = picked;
    setChosen(picked);
    setPhase({ kind: 'starting' });
    setMessage(null);
    setScale(1);
    setPending(true);
    setStarts((count) => count + 1);
  }, []);

  // Manual only: the choice is not shown; the guide goes straight to By hand when it opens and again after Calibrate again (once
  // the end it waits for has answered, so the camera is back at the start).
  useEffect(() => {
    if (!automatic && openFor !== null && phase.kind === 'choose' && !pending) choose('hand');
  }, [automatic, openFor, phase.kind, pending, choose]);

  /**
   * From the result: the session ends (the camera goes back to the start) and the guide shows the choice again, its buttons
   * pending until the box has answered the end, so that the next start finds the camera back.
   */
  const again = useCallback(() => {
    if (working.current) return;
    const ended = endSession();
    ending.current = ended;
    const mine = attempt.current;
    pan.current = null;
    offered.current = null;
    working.current = true;
    setPending(true);
    setScale(1);
    setMessage(null);
    setPhase({ kind: 'choose' });
    void ended.then(() => {
      if (attempt.current === mine) settle();
    });
  }, [endSession, settle]);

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
    choose,
    refine: refineOffered,
    skip,
    again,
    canRetry,
    retry,
    swapped: swap,
    turnWay,
    turn,
    turnOther,
    turnLess,
    pick,
    finish,
    cancel: close,
    restart,
  };
}
