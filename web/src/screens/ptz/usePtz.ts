/*
 * The PTZ of the camera shown large: what it can do (read when the view opens), whether the controls are shown
 * (kept for the browser), who else holds the camera, and the held move with its Stops.
 *
 * Everything that must stop the camera stops it here: the window losing the focus, the tab being hidden, the page
 * going away, the view closing or changing camera. The pad and the buttons add their own (pointer up and cancel,
 * lost capture, blur).
 */
import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  PROBLEM_CAMERA_UNREACHABLE,
  PROBLEM_PTZ_BUSY,
  type PtzCapabilities,
  type PtzMoveRequest,
  type PtzNudgeRequest,
  type PtzOffer,
  type Settings,
} from '../../api/types';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { describeError } from '../errors';
import { forgetCachedCaps, readCachedCaps, writeCachedCaps } from './capsCache';
import { useResumeChecks } from './resumeChecks';
import { PtzHold } from './ptzHold';

const SHOWN_KEY = 'bullseye.ptzShown';
const OPEN_KEY = 'bullseye.ptzPresetsOpen';

/** Whether this browser left the presets window open: null when it never said (or storage is not there). */
function readOpen(): boolean | null {
  try {
    const stored = window.localStorage.getItem(OPEN_KEY);
    return stored === null ? null : stored === '1';
  } catch {
    return null;
  }
}

function writeOpen(open: boolean): void {
  try {
    window.localStorage.setItem(OPEN_KEY, open ? '1' : '0');
  } catch {
    // Not kept; it is open or shut for this visit.
  }
}

/** The capabilities are read again this often while the camera is held by someone else. */
export const BLOCKED_POLL_MS = 4000;
/** How long the target ring of a click to move stays on the picture. */
export const TARGET_MS = 900;
/**
 * A person is steering for this long after this tab's last PTZ command (a held move is resent every RESEND_MS, so a hold
 * counts throughout): the picture plays with low latency meanwhile (mse.ts, PTZ_EDGE_SECONDS). Long enough to look and
 * steer again without the cushion going and coming back between two presses.
 */
export const STEERING_LINGER_MS = 5000;
/** How long the pad stays off when the server does not say. */
const BLOCKED_DEFAULT_S = 5;

/** What this page last chose, for a browser whose storage refuses: the choice then lasts until the page is closed. */
let remembered = false;
const listeners = new Set<() => void>();

function readShown(): boolean {
  try {
    return window.localStorage.getItem(SHOWN_KEY) === '1';
  } catch {
    return remembered;
  }
}

function writeShown(shown: boolean): void {
  remembered = shown;
  try {
    window.localStorage.setItem(SHOWN_KEY, shown ? '1' : '0');
  } catch {
    // Not kept for the next visit.
  }
  for (const listener of listeners) listener();
}

/** Every tile reads the one choice: turning PTZ on for one camera shows it on the next that is picked. */
function subscribeShown(onChange: () => void): () => void {
  listeners.add(onChange);
  window.addEventListener('storage', onChange);
  return () => {
    listeners.delete(onChange);
    window.removeEventListener('storage', onChange);
  };
}

/** Who has the camera, when a request answered `ptz-busy`; null for any other failure. */
export function busyOf(
  error: unknown,
): { heldBy: string | null; seconds: number; sameUser: boolean } | null {
  if (!(error instanceof ApiError) || error.problem.type !== PROBLEM_PTZ_BUSY) return null;
  const seconds = error.problem.retryAfterSeconds;
  return {
    heldBy: error.problem.heldBy ?? null,
    seconds: typeof seconds === 'number' && seconds > 0 ? seconds : BLOCKED_DEFAULT_S,
    sameUser: error.problem.sameUser === true,
  };
}

export const UNAVAILABLE_NOTICE = 'PTZ unavailable: the server did not answer';
/** Another person holds the camera. */
export const BUSY_NOTICE = 'Another user is controlling this camera';

/**
 * What a 409 `ptz-busy` says, by who holds the camera: "another user" only for another person, never for the box's own work,
 * a rule, the person's own PTZ test or their own other tab.
 */
export function busyNotice(heldBy: string | null, sameUser = false): string {
  switch (heldBy) {
    case 'person':
      return sameUser ? 'You are controlling this camera in another tab' : BUSY_NOTICE;
    case 'rule':
      return 'A rule is controlling this camera';
    case 'test':
      return 'The PTZ test is running on this camera';
    case 'action':
      return 'Another PTZ action is still running on this camera';
    case 'system':
      return 'The server is moving this camera';
    default:
      return 'This camera is busy';
  }
}

const BUSY_NOTICES = new Set(
  [null, 'person', 'rule', 'test', 'action', 'system'].flatMap((by) => [
    busyNotice(by),
    busyNotice(by, true),
  ]),
);

/** The control the person chose for the camera (`ptz.pad`), and the speed of a held button (`ptz.button_speed`). */
export interface PtzPrefs {
  pad: 'joystick' | 'buttons';
  buttonSpeed: number;
  /** The camera may follow: `autotrack.enabled` and `detection.enabled` both on. */
  autotrack: boolean;
}

export const DEFAULT_PREFS: PtzPrefs = {
  pad: 'joystick',
  buttonSpeed: 0.5,
  autotrack: false,
};

/** The camera's two settings as the box merged them (its own, else the global, else the default); a reading that fails is the default. */
export function prefsOf(settings: Settings): PtzPrefs {
  const pad = settings.values.find((entry) => entry.path === 'ptz.pad')?.value;
  const speed = settings.values.find((entry) => entry.path === 'ptz.button_speed')?.value;
  const on = (path: string) => settings.values.find((entry) => entry.path === path)?.value === true;
  return {
    autotrack: on('autotrack.enabled') && on('detection.enabled'),
    pad: pad === 'buttons' ? 'buttons' : 'joystick',
    buttonSpeed:
      typeof speed === 'number' && Number.isFinite(speed)
        ? Math.min(1, Math.max(0.1, speed))
        : DEFAULT_PREFS.buttonSpeed,
  };
}

export interface PtzControl {
  /** What the camera can do; null when it has no PTZ, the user may not move it, or it is not read yet. */
  caps: PtzCapabilities | null;
  offer: PtzOffer | null;
  shown: boolean;
  setShown: (shown: boolean) => void;
  /** The presets window is open (desktop: docked beside the picture; phone: a sheet). The Presets button of the bar toggles it. */
  panelOpen: boolean;
  setPanelOpen: (open: boolean) => void;
  /** True while someone else (a person, a rule or the box) holds the camera: the pad is off. */
  blocked: boolean;
  /** The latest thing worth saying about a command that failed or was not verified; null when there is none. */
  /** True after a command the camera did not answer, until one is taken again: a small icon, never a line of text. */
  unreachable: boolean;
  notice: string | null;
  setNotice: (text: string | null) => void;
  hold: PtzHold;
  /**
   * The pad to show: the person's choice for this camera, and the buttons whatever it was for a camera that takes steps only
   * (it has no continuous move for a joystick to send).
   */
  pad: 'joystick' | 'buttons';
  /** The speed of a held button, 0.1 to 1. */
  buttonSpeed: number;
  /** Taps the camera one small step in a direction (-1, 0 or 1 on each axis); says what came of it, or why not, as a centring does. */
  nudge: (direction: PtzNudgeRequest) => void;
  /** Click-to-center on a point of the picture (0 to 1 from its top left); `client` is where on the screen, for the target ring. */
  centerAt: (point: { x: number; y: number }, client?: { x: number; y: number }) => void;
  /** Click to move: while on, a single click or tap of the picture centres the camera there. */
  clickToMove: boolean;
  setClickToMove: (on: boolean) => void;
  /** The ring shown for a moment where the picture was clicked to move the camera (screen coordinates); null when there is none. */
  target: { x: number; y: number; id: number } | null;
  /** Shows the ring at a point of the screen, as a click to move does (a click to follow shows it too). */
  showTarget: (client: { x: number; y: number }) => void;
  /** The camera may follow: autotrack and detection are on for it. The Follow toggle is offered only then. */
  followable: boolean;
  /** Follow: while on, a single click or tap of the picture follows what is there. It turns Click to move off, and back. */
  followMode: boolean;
  setFollowMode: (on: boolean) => void;
  /** Sends the camera to its home position; says what came of it, or why not, as a click to center does. */
  goHome: () => void;
  /**
   * The camera has no way home and Bullseye moved it (or it was switched off away from home): it stays away, its zones paused, until a person says
   * it is home or its idle time has passed with no move. Read with the capabilities, again when this tab's steering ends, after a preset and after a follow ends (`reload`).
   */
  positionUnknown: boolean;
  /**
   * With `positionUnknown`: when (this browser's `Date.now()`) Bullseye resumes the camera's zones by itself, from the box's `zonesResumeInMs` as it
   * answered; null when nothing will (no idle time, or a camera only a person can say is home). The capabilities are read again once it has passed.
   */
  zonesResumeAt: number | null;
  /** The camera has a privacy mask, so it offers no pad, zoom or click to move: Live says why instead. */
  masked: boolean;
  /** "It's home, resume zones": counts the camera home again on this person's word; nothing moves. */
  confirmHome: () => void;
  /** True while "It's home, resume zones" is on its way: the button is busy. */
  confirmingHome: boolean;
  /** The capabilities again (after a self-test). */
  reload: () => void;
  /** Reports a failed command: a 409 `ptz-busy` blocks the pad, anything else is the notice. */
  fail: (error: unknown) => void;
  /** The device this is for. */
  deviceId: string;
  /** While on (a click-to-move calibration holds the camera), no Stop or let-go is sent, whatever closes or blurs. */
  setCalibrating: (on: boolean) => void;
  /**
   * True while the person steers the camera by hand from this tab: a move, a step, a click to move or home, and for
   * STEERING_LINGER_MS after the last one. The live picture then plays with low latency. Nothing else turns it on:
   * a follow, a preset, a rule, the box's own moves or another user's.
   */
  steering: boolean;
}

/** A camera the pad can move: what makes `usePtz` offer PTZ. */
function movable(caps: PtzCapabilities | null): boolean {
  return caps !== null && caps.hasPtz && (caps.offer.move || caps.offer.nudge);
}

/**
 * Whether the camera has PTZ for this user, read only (the capabilities, kept or asked once): for
 * one camera's phone row in Playback, which keeps PTZ's slot, empty, so that nothing moves from
 * live. Nothing is shown or moved.
 */
export function usePtzOffered(deviceId: string, enabled: boolean): boolean {
  const api = useApi();
  const [answer, setAnswer] = useState<{ id: string; offered: boolean } | null>(null);
  const kept = useMemo(() => enabled && movable(readCachedCaps(deviceId)), [deviceId, enabled]);
  useEffect(() => {
    if (!enabled) return undefined;
    let current = true;
    api.getPtzCapabilities(deviceId).then(
      (read) => {
        if (!current) return;
        writeCachedCaps(deviceId, read);
        setAnswer({ id: deviceId, offered: movable(read) });
      },
      () => {
        if (current) setAnswer({ id: deviceId, offered: false });
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled]);
  if (!enabled) return false;
  return answer?.id === deviceId ? answer.offered : kept;
}

/**
 * `enabled` is true only for the large picture in Live; elsewhere nothing is read and nothing is shown.
 */
export function usePtz(deviceId: string, enabled: boolean): PtzControl {
  const api = useApi();
  // What the box answered since the view opened, and for which camera (`caps: null`: it refused); an answer for another camera is
  // never shown. Until it has, what was read of this camera before, in this tab, shows at once, also on the first paint after a
  // reload (the controls came 5 to 10 s after the picture).
  const [answer, setAnswer] = useState<{ id: string; caps: PtzCapabilities | null } | null>(null);
  const kept = useMemo(() => (enabled ? readCachedCaps(deviceId) : null), [deviceId, enabled]);
  const caps = answer === null || answer.id !== deviceId ? kept : answer.caps;
  const shown = useSyncExternalStore(subscribeShown, readShown);
  const [blockedUntil, setBlockedUntil] = useState<number | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [unreachable, setUnreachable] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [prefs, setPrefs] = useState<PtzPrefs>(DEFAULT_PREFS);
  const [confirmingHome, setConfirmingHome] = useState(false);
  /** When the zones resume, on this browser's clock: anchored as the box's answer came (a kept answer has none). */
  const [zonesResumeAt, setZonesResumeAt] = useState<number | null>(null);

  // The pad is there for a camera that moves continuously (the joystick and the held buttons) or one that takes steps (the buttons).
  // Kept as an expression (not `movable`): it narrows `caps` for what follows.
  const usable = caps !== null && caps.hasPtz && (caps.offer.move || caps.offer.nudge);

  useEffect(() => {
    if (!enabled) return;
    let current = true;
    // Stale while revalidate: what is kept shows now, and the answer replaces it only where it differs.
    api.getPtzCapabilities(deviceId).then(
      (read) => {
        if (!current) return;
        writeCachedCaps(deviceId, read);
        const now = Date.now();
        const inMs = read.zonesResumeInMs;
        // Still due (Bullseye's idle check has not run yet): the same moment, so its re-reads go on counting.
        setZonesResumeAt((was) =>
          typeof inMs !== 'number'
            ? null
            : inMs <= 0 && was !== null && was <= now
              ? was
              : now + inMs,
        );
        setAnswer((was) =>
          was?.id === deviceId &&
          was.caps !== null &&
          JSON.stringify(was.caps) === JSON.stringify(read)
            ? was
            : { id: deviceId, caps: read },
        );
        setNotice((was) => (was === UNAVAILABLE_NOTICE ? null : was));
      },
      (error: unknown) => {
        if (!current) return;
        // 403 (a viewer), 404 and the like: no controls, and nothing kept. A box that does not answer keeps what was read last, and says so.
        if (error instanceof ApiError) {
          forgetCachedCaps(deviceId);
          setAnswer({ id: deviceId, caps: null });
        } else setNotice(UNAVAILABLE_NOTICE);
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled, attempt]);
  // The person's choice of pad and the speed of its buttons, as the box merges them for this camera. A reading that fails is the joystick.
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    api.getCameraSettings(deviceId).then(
      (settings) => {
        if (current) setPrefs(prefsOf(settings));
      },
      () => {
        if (current) setPrefs(DEFAULT_PREFS);
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled]);
  // Another camera, or the view closing: nothing of the last one stays.
  useEffect(
    () => () => {
      setPrefs(DEFAULT_PREFS);
      setAnswer(null);
      setBlockedUntil(null);
      setNotice(null);
      setUnreachable(false);
    },
    [deviceId, enabled],
  );

  const fail = useCallback((error: unknown) => {
    const busy = busyOf(error);
    if (busy !== null) {
      setBlockedUntil(Date.now() + busy.seconds * 1000);
      setNotice(busyNotice(busy.heldBy, busy.sameUser));
      return;
    }
    if (error instanceof ApiError && error.problem.type === PROBLEM_CAMERA_UNREACHABLE) {
      // Said by an icon with a tooltip, not by a line on the picture.
      setUnreachable(true);
      return;
    }

    const message = describeError(error);
    setNotice(message.detail ? `${message.title}. ${message.detail}` : message.title);
  }, []);
  const failRef = useRef(fail);
  useEffect(() => {
    failRef.current = fail;
  }, [fail]);

  // This tab's own commands, and only those, are steering (see `PtzControl.steering`): one timer, rearmed by each.
  const [steered, setSteered] = useState(false);
  const steerTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const noteSteering = useCallback(() => {
    setSteered(true);
    if (steerTimer.current !== null) clearTimeout(steerTimer.current);
    steerTimer.current = setTimeout(() => {
      steerTimer.current = null;
      setSteered(false);
    }, STEERING_LINGER_MS);
  }, []);
  useEffect(
    () => () => {
      if (steerTimer.current !== null) clearTimeout(steerTimer.current);
      steerTimer.current = null;
      setSteered(false);
    },
    [deviceId, enabled],
  );

  const hold = useMemo(
    () =>
      new PtzHold({
        move: (request: PtzMoveRequest, signal) => api.movePtz(deviceId, request, signal),
        stop: (letGo) => api.stopPtz(deviceId, letGo),
      }),
    [api, deviceId],
  );
  useEffect(() => {
    hold.onMove(noteSteering);
  }, [hold, noteSteering]);
  useEffect(() => {
    hold.onFailure((error) => {
      failRef.current(error);
    });
    hold.onSuccess(() => {
      setUnreachable(false);
    });
  }, [hold]);

  // Every way out of a held move: the view closes or changes camera, the window loses the focus, the tab is
  // hidden, the page goes. The Stop is sent now, and not after anything.
  useEffect(() => {
    if (!enabled) return;
    const stop = () => {
      hold.release({ now: true });
    };
    const onVisibility = () => {
      if (document.visibilityState === 'hidden') hold.release({ now: true });
    };
    window.addEventListener('blur', stop);
    window.addEventListener('pagehide', stop);
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      window.removeEventListener('blur', stop);
      window.removeEventListener('pagehide', stop);
      document.removeEventListener('visibilitychange', onVisibility);
      hold.release({ now: true });
    };
  }, [hold, enabled]);

  const blocked = blockedUntil !== null;
  // While someone else has the camera: the capabilities are read again every few seconds (no tight loop), and
  // the pad comes back when the time the server gave is up. A new refusal blocks it again.
  useEffect(() => {
    if (blockedUntil === null) return;
    const poll = setInterval(() => {
      setAttempt((count) => count + 1);
    }, BLOCKED_POLL_MS);
    const free = setTimeout(
      () => {
        setBlockedUntil(null);
        setNotice((was) => (was !== null && BUSY_NOTICES.has(was) ? null : was));
      },
      Math.max(0, blockedUntil - Date.now()),
    );
    return () => {
      clearInterval(poll);
      clearTimeout(free);
    };
  }, [blockedUntil]);

  // Blocked, shown off or no PTZ: whatever is held stops.
  const active = enabled && usable && shown && !blocked;
  useEffect(() => {
    if (!active) hold.release({ now: true });
  }, [active, hold]);

  const setShown = useCallback((next: boolean) => {
    writeShown(next);
  }, []);

  // A desktop shows the presets with the controls unless this browser left them shut; a phone keeps them behind their button.
  const phone = useMediaQuery(PHONE_QUERY);
  const [panelOpen, setPanelOpenState] = useState(() => !phone && (readOpen() ?? true));
  const setPanelOpen = useCallback(
    (open: boolean) => {
      setPanelOpenState(open);
      if (!phone) writeOpen(open);
    },
    [phone],
  );

  const [clickToMove, setClickToMoveState] = useState(false);
  const [followMode, setFollowModeState] = useState(false);
  // The two picture modes exclude each other: turning one on turns the other off.
  const setClickToMove = useCallback((on: boolean) => {
    setClickToMoveState(on);
    if (on) setFollowModeState(false);
  }, []);
  const setFollowMode = useCallback((on: boolean) => {
    setFollowModeState(on);
    if (on) setClickToMoveState(false);
  }, []);
  const [target, setTarget] = useState<{ x: number; y: number; id: number } | null>(null);
  const targetId = useRef(0);
  useEffect(() => {
    if (target === null) return;
    const gone = setTimeout(() => {
      setTarget(null);
    }, TARGET_MS);
    return () => {
      clearTimeout(gone);
    };
  }, [target]);
  // Another camera, or the view closing: click to move is off again.
  useEffect(
    () => () => {
      setClickToMoveState(false);
      setFollowModeState(false);
      setTarget(null);
    },
    [deviceId, enabled],
  );
  const showTarget = useCallback((client: { x: number; y: number }) => {
    targetId.current += 1;
    setTarget({ ...client, id: targetId.current });
  }, []);

  const centerAt = useCallback(
    (point: { x: number; y: number }, client?: { x: number; y: number }) => {
      if (client) showTarget(client);
      noteSteering();
      api.centerPtz(deviceId, point).then(
        (result) => {
          setUnreachable(false);
          // A click moves the camera: what kind of move it was is no news after every click. Only a move that did not happen, or that the box checked and did
          // not see, is said (a newer one taking its place is not news either).
          const worthSaying = !result.superseded && (!result.ok || result.seenTurning === false);
          setNotice(worthSaying ? result.note || null : null);
          // A click turned by a pulse may have changed what the box offers (its steps seen ignored, or nothing turning it): the offer is read again.
          if (result.method === 'pulse') setAttempt((count) => count + 1);
        },
        (error: unknown) => {
          failRef.current(error);
        },
      );
    },
    [api, deviceId, showTarget, noteSteering],
  );

  const nudge = useCallback(
    (direction: PtzNudgeRequest) => {
      noteSteering();
      api.nudgePtz(deviceId, direction).then(
        () => {
          setUnreachable(false);
        },
        (error: unknown) => {
          failRef.current(error);
        },
      );
    },
    [api, deviceId, noteSteering],
  );

  /** True while a go home is on its way: a second press (or the key repeating) does nothing. */
  const goingHome = useRef(false);
  const goHome = useCallback(() => {
    if (goingHome.current) return;
    goingHome.current = true;
    noteSteering();
    api.goPtzHome(deviceId).then(
      (result) => {
        goingHome.current = false;
        setUnreachable(false);
        setNotice(result.ok && result.verified ? null : result.note || null);
        // Whether the camera's position is known again comes with the capabilities.
        setAttempt((count) => count + 1);
      },
      (error: unknown) => {
        goingHome.current = false;
        failRef.current(error);
        setAttempt((count) => count + 1);
      },
    );
  }, [api, deviceId, noteSteering]);

  /** The capabilities again: stable, so that an effect may call it when something it depends on changes. */
  const reload = useCallback(() => {
    setAttempt((count) => count + 1);
  }, []);

  const confirmHome = useCallback(() => {
    setConfirmingHome(true);
    api.confirmPtzHome(deviceId).then(
      () => {
        setConfirmingHome(false);
        setAttempt((count) => count + 1);
      },
      (error: unknown) => {
        setConfirmingHome(false);
        failRef.current(error);
      },
    );
  }, [api, deviceId]);

  // A camera with no way home never follows, whatever its settings say (`AutotrackDefault`).
  const noWayHome = caps?.noWayHome === true;
  const autotrack = prefs.autotrack && !noWayHome;

  // Once moved, a camera with no way home is position unknown: read again when this tab's steering ends, so that Live says so once the steering linger is over.
  const steeredBefore = useRef(false);
  useEffect(() => {
    if (steeredBefore.current && !steered && noWayHome) setAttempt((count) => count + 1);
    steeredBefore.current = steered;
  }, [steered, noWayHome]);

  // Said from the box's own answer only, never a kept one: a kept "away" may long be over, and has no countdown.
  const answered = answer !== null && answer.id === deviceId;
  const stuck =
    enabled &&
    answered &&
    caps !== null &&
    (usable || caps.switchedOff === true) &&
    caps.positionUnknown === true;
  // Once the zones should have resumed, Bullseye is asked again, also after a failed read, a few times at most: then the
  // status says "Zones paused" (a state always ends; never a countdown stuck at its end).
  const gaveUp = useResumeChecks(stuck, zonesResumeAt, reload);

  return {
    caps: enabled && usable ? caps : null,
    offer: enabled && usable ? caps.offer : null,
    shown,
    setShown,
    panelOpen,
    setPanelOpen,
    blocked,
    notice,
    unreachable,
    setNotice,
    hold,
    // A camera that cannot move continuously has no joystick: it gets the buttons whatever was chosen.
    pad: caps !== null && !caps.offer.move ? 'buttons' : prefs.pad,
    buttonSpeed: prefs.buttonSpeed,
    nudge,
    centerAt,
    clickToMove: clickToMove && enabled && usable && caps.offer.center && shown,
    setClickToMove,
    target,
    showTarget,
    // A camera nothing turns cannot follow (2026-11-15): the box says so with `offer.follow`; an older box leaves it out.
    followable: enabled && usable && autotrack && caps.offer.follow !== false,
    followMode:
      followMode && enabled && usable && autotrack && caps.offer.follow !== false && shown,
    setFollowMode,
    goHome,
    // Also a camera whose PTZ controls were switched off away from home and could not be taken there: nothing to move, but its zones wait for this word.
    positionUnknown: stuck,
    zonesResumeAt: stuck && !gaveUp ? zonesResumeAt : null,
    masked: enabled && caps !== null && caps.hasPtz && caps.masked === true,
    confirmHome,
    confirmingHome,
    reload,
    fail,
    deviceId,
    setCalibrating: (on: boolean) => {
      hold.mute(on);
    },
    steering: steered && active,
  };
}
