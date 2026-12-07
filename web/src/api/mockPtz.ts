/*
 * The mock control plane's PTZ: two cameras that have it and behave as real ones do. `yard` reports
 * where it points and goes to a position, so its presets are positions Bullseye keeps; `orchard` has fixed
 * slots that drop the name they are given and reports no position, so its presets are slots of the camera and
 * it cannot remove one. Every other camera has no PTZ. Pure state, so the mock router stays a router.
 *
 * Nothing is real: the moves change a made-up position, the presets are made up, and the self-test takes
 * no time. What is real is the shape of the answers and the rules: only what passed the test is offered,
 * a lease held by someone else is a 409, and every action says what was seen.
 */
import {
  PROBLEM_AUTOTRACK_NOTHING_THERE,
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_CALIBRATION_INVERTED,
  PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  PROBLEM_PTZ_CALIBRATION_NO_ROOM,
  PROBLEM_PTZ_CALIBRATION_UNCLEAR,
  PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
  PROBLEM_PTZ_PRESET_IN_USE,
  PROBLEM_PTZ_SLOT_TAKEN,
  PROBLEM_PTZ_UNSUPPORTED,
  PROBLEM_VALIDATION,
  type FieldError,
  type PtzAction,
  type PtzCalibrationAxis,
  type PtzCalibrationDirection,
  type PtzCalibrationPoint,
  type PtzCalibrationPointRequest,
  type PtzCalibrationStart,
  type PtzCalibrationStep,
  type PtzCalibrationStepRequest,
  type PtzCapabilities,
  type PtzCenterRequest,
  type PtzDeleted,
  type PtzMoveRequest,
  type PtzNudgeRequest,
  type PtzOffer,
  type PtzPoint,
  type PtzPreset,
  type PtzPresets,
  type PtzFollow,
  type PtzFollowBox,
  type PtzFollowRequest,
  type PtzFollowState,
  type PtzResponse,
  type PtzRewritten,
  type PtzSelfTest,
  type PtzZoomRequest,
} from './types';
import {
  mockBackAtReturn,
  mockFollowEnded,
  mockFollowStarted,
  registerFollowEnder,
} from './mockFollow';

/** An answer: the body, or a problem to be sent as one. */
export type PtzOutcome<Body> =
  | { kind: 'ok'; body: Body }
  | {
      kind: 'problem';
      status: number;
      title: string;
      type: string;
      detail?: string;
      errors?: FieldError[];
      extras?: Record<string, unknown>;
    };

const done = <Body>(body: Body): PtzOutcome<Body> => ({ kind: 'ok', body });

const refuse = (
  status: number,
  type: string,
  title: string,
  detail?: string,
  extras?: Record<string, unknown>,
): PtzOutcome<never> => ({ kind: 'problem', status, type, title, detail, extras });

/**
 * How a mocked PTZ camera behaves: `positions` reports where it points, `slots` keeps presets in slots; `pulses` (2026-11-15) answers its steps and
 * does not turn, so click to move and autotrack turn it by short timed turns; `fixed` has no pan or tilt move at all (it zooms).
 */
type Behaviour = 'positions' | 'slots' | 'pulses' | 'fixed';

/** Who may hold a camera, as the box says it in `heldBy`. */
export type MockHolder = 'person' | 'rule' | 'system' | 'test' | 'action';

const HELD_TITLES: Record<MockHolder, string> = {
  person: 'Someone else is controlling this camera',
  rule: 'A rule is controlling this camera',
  system: 'The server is moving this camera',
  test: 'The PTZ test is running on this camera',
  action: 'Another PTZ action is running on this camera',
};

interface Held {
  by: MockHolder;
  untilMs: number;
}

interface State {
  behaviour: Behaviour;
  tested: boolean;
  testedAt: string | null;
  position: { pan: number; tilt: number; zoom: number };
  presets: PtzPreset[];
  nextToken: number;
  home: PtzPoint | null;
  held: Held | null;
  /** The seconds after which the camera goes home; the mock only shows it in the "uses" of the home position. */
  returnHomeAfter: number;
  /** The person's axis corrections for the camera, which the box applies before a move is sent. */
  axes: MockAxes;
  /** Every move or nudge the camera was told, after the corrections, for a test to read. */
  told: { pan: number; tilt: number; zoom: number; kind: 'move' | 'nudge' }[];
  /** The shares saved for the camera (`ptz.view_pan_share`, `ptz.view_tilt_share`); null is the built-in one. */
  shares: Record<PtzCalibrationAxis, number | null>;
  /** The click-to-move calibration under way: where the camera started, and the turn of the last step. */
  calibration: {
    start: State['position'];
    step: { axis: PtzCalibrationAxis; turn: number } | null;
  } | null;
  /** When the response measurement ran; null until it has. Its speeds are read with the shares of the moment, as the box does. */
  responseMeasuredAt: string | null;
  /** The preset a follow goes back to (`autotrack.return_preset`); null is home. Shown in the uses of the preset. */
  returnPreset: string | null;
  /** The follow under way; null when nothing is followed. A person's command ends it, as a take-over does on the box. */
  follow: (PtzFollow & { startedAt: string; box: PtzFollowBox }) | null;
  /** The next track id the mocked tracker gives. */
  nextTrack: number;
  /** The camera's steps were seen not to turn it (a `pulses` camera, until "Try steps again" and the next click finds it again). */
  stepsIgnored: boolean;
}

/**
 * Where the mocked picture of a PTZ camera has someone to follow: a person standing in the middle. A click in the box, or within a
 * tenth of the picture of it (as the box picks the nearest), follows them; anywhere else is nothing there.
 */
export const MOCK_FOLLOW_TARGET: Readonly<PtzFollowBox & { label: string }> = {
  x: 0.42,
  y: 0.3,
  width: 0.16,
  height: 0.6,
  label: 'person',
};

/** The shares the box assumes for a camera never calibrated: its widest picture spans this much of the absolute range. */
export const BUILT_IN_SHARES: Readonly<Record<PtzCalibrationAxis, number>> = {
  pan: 0.25,
  tilt: 0.15,
};

/**
 * What the mocked `yard` really sees: its widest picture spans 41% of its pan range and 27% of its tilt range, so a click with
 * the built-in shares misses until it is calibrated. Both ranges are -1..1.
 */
export const MOCK_TRUE_SHARES: Readonly<Record<PtzCalibrationAxis, number>> = {
  pan: 0.41,
  tilt: 0.27,
};

/** The width of the mocked cameras' absolute pan and tilt ranges (-1..1). */
const RANGE = 2;

/**
 * Where the old middle of the picture lands after a calibration step, for a test: the camera turns by `0.25 × share × scale` of
 * its range with the share it assumes, and the picture moves the other way (a pan right moves what was seen left, a tilt up moves
 * it down) by the turn over the true share.
 */
export function calibrationLanding(
  axis: PtzCalibrationAxis,
  assumed: number,
  scale = 1,
  direction: PtzCalibrationDirection = 'positive',
): { x: number; y: number } {
  const sign = direction === 'positive' ? 1 : -1;
  const offset = (sign * 0.25 * assumed * scale) / MOCK_TRUE_SHARES[axis];
  return axis === 'pan' ? { x: 0.5 - offset, y: 0.5 } : { x: 0.5, y: 0.5 + offset };
}

/**
 * The way the camera's own axis turns for a direction as the person sees it (true: toward its maximum), as the box works it out:
 * the camera's pan is fed by left and right unless the axes are swapped, and the inversion of the axis that feeds it flips it. Its
 * own inverse.
 */
export function cameraWay(axes: MockAxes, axis: PtzCalibrationAxis, positive: boolean): boolean {
  const leftRight = (axis === 'pan') !== axes.swap;
  return positive !== (leftRight ? axes.invertPan : axes.invertTilt);
}

export interface MockAxes {
  swap: boolean;
  invertPan: boolean;
  invertTilt: boolean;
}

/** What the box sends for what was asked (the inversions are the person's own directions, the swap comes last). */
export function applyAxes(
  axes: MockAxes,
  pan: number,
  tilt: number,
): { pan: number; tilt: number } {
  const turnedPan = axes.invertPan ? -pan : pan;
  const turnedTilt = axes.invertTilt ? -tilt : tilt;
  return axes.swap ? { pan: turnedTilt, tilt: turnedPan } : { pan: turnedPan, tilt: turnedTilt };
}

const NODE = {
  continuousPanTilt: true,
  continuousZoom: true,
  relativePanTilt: true,
  relativeFov: true,
  relativeZoom: true,
  maxPresets: 16,
  homeClaimed: true,
} as const;

const NO_OFFER: PtzOffer = {
  move: false,
  zoom: false,
  center: false,
  presets: false,
  savePreset: false,
  saveStorage: null,
  removePreset: false,
  goHome: false,
  setHome: false,
  homeKind: null,
  selfTest: false,
  nudge: false,
};

/**
 * A camera whose PTZ controls are switched off (`ptz.enabled`), as the box answers it: it counts as fixed, offers nothing, and says it
 * reports PTZ.
 */
export function switchedOffCaps(caps: PtzCapabilities): PtzCapabilities {
  return { ...caps, hasPtz: false, switchedOff: true, offer: NO_OFFER, steps: null };
}

function point(position: State['position'], reports: boolean): PtzPoint {
  return reports ? { ...position } : { pan: null, tilt: null, zoom: null };
}

function seed(behaviour: Behaviour): State {
  const slots = behaviour !== 'positions';
  return {
    behaviour,
    tested: false,
    testedAt: null,
    position: { pan: 0.1, tilt: 0, zoom: 0 },
    presets: [
      slot('1', slots ? 'Preset001' : 'Door', { pan: 0.6, tilt: -0.2, zoom: 0.2 }, !slots),
      slot('2', slots ? 'Preset002' : 'Gate', { pan: -0.5, tilt: 0.2, zoom: 0 }, !slots),
    ],
    nextToken: 3,
    home: null,
    held: null,
    returnHomeAfter: 0,
    axes: { swap: false, invertPan: false, invertTilt: false },
    told: [],
    shares: { pan: null, tilt: null },
    calibration: null,
    responseMeasuredAt: null,
    returnPreset: null,
    follow: null,
    nextTrack: 1,
    stepsIgnored: behaviour === 'pulses',
  };
}

function slot(token: string, name: string, at: PtzPoint | null, withPosition: boolean): PtzPreset {
  return {
    key: `slot:${token}`,
    name,
    kind: 'camera',
    token,
    missing: false,
    cameraName: null,
    position: withPosition ? at : null,
    lastSeen: null,
    isHome: false,
  };
}

export interface MockPtz {
  /** Cameras with the lock held by someone else, for a test of the 409. */
  hold: (deviceId: string, by: MockHolder, seconds: number) => void;
  /** Sets the seconds the camera goes home after, as the setting would. */
  setReturnHomeAfter: (deviceId: string, seconds: number) => void;
  /** Sets the axis corrections, as the settings would. */
  setAxes: (deviceId: string, axes: Partial<MockAxes>) => void;
  /** What the camera was told since the mock began (after the corrections): for a test. */
  told: (
    deviceId: string,
  ) => readonly { pan: number; tilt: number; zoom: number; kind: 'move' | 'nudge' }[];
  capabilities: (deviceId: string) => PtzCapabilities;
  move: (deviceId: string, request: PtzMoveRequest) => PtzOutcome<PtzAction>;
  stop: (deviceId: string) => PtzOutcome<PtzAction>;
  center: (deviceId: string, request: PtzCenterRequest) => PtzOutcome<PtzAction>;
  zoom: (deviceId: string, request: PtzZoomRequest) => PtzOutcome<PtzAction>;
  nudge: (deviceId: string, request: PtzNudgeRequest) => PtzOutcome<PtzAction>;
  presets: (deviceId: string) => PtzOutcome<PtzPresets>;
  /** Saves; on a slot camera in `slot` when given (a slot it lists is a 409), else in the next free one. */
  save: (deviceId: string, name: string, slot?: string | null) => PtzOutcome<PtzAction>;
  rename: (deviceId: string, key: string, name: string) => PtzOutcome<PtzPresets>;
  remove: (deviceId: string, key: string, force: boolean) => PtzOutcome<PtzDeleted>;
  /** Saves where the camera points over the preset; a preset that something uses is a 409 unless `force`. */
  rewrite: (deviceId: string, key: string, force: boolean) => PtzOutcome<PtzRewritten>;
  go: (deviceId: string, key: string) => PtzOutcome<PtzAction>;
  goHome: (deviceId: string) => PtzOutcome<PtzAction>;
  /** Live's "It's home, resume zones": counted home on a person's word; nothing moves. */
  confirmHome: (deviceId: string) => PtzOutcome<PtzAction>;
  setHome: (deviceId: string, force: boolean) => PtzOutcome<PtzAction>;
  selfTest: (deviceId: string, consent: unknown) => PtzOutcome<PtzSelfTest>;
  /** Sets the shares saved for the camera, as the settings would (null: the built-in one). */
  setShares: (deviceId: string, shares: Partial<Record<PtzCalibrationAxis, number | null>>) => void;
  calibrationStart: (deviceId: string) => PtzOutcome<PtzCalibrationStart>;
  calibrationStep: (
    deviceId: string,
    request: PtzCalibrationStepRequest,
  ) => PtzOutcome<PtzCalibrationStep>;
  /** Measures the share from the click; the router saves it in the camera's setting. */
  calibrationPoint: (
    deviceId: string,
    request: PtzCalibrationPointRequest,
  ) => PtzOutcome<PtzCalibrationPoint>;
  calibrationEnd: (deviceId: string) => PtzOutcome<undefined>;
  /** Measures how the camera answers (autotrack): a camera that does not report where it points is refused; an uncalibrated axis gets no speeds. */
  measureResponse: (deviceId: string) => PtzOutcome<PtzResponse>;
  /** Sets the preset a follow goes back to, as `autotrack.return_preset` would (null: home). */
  setReturnPreset: (deviceId: string, key: string | null) => void;
  /** What the response measurement found of continuous moves: null when it has not run (or the camera has no PTZ). */
  continuousMeasured: (deviceId: string) => boolean | null;
  /** Follows the person at the point (`MOCK_FOLLOW_TARGET`); 422 nothing there elsewhere. Someone else's hold is a 409. */
  follow: (deviceId: string, request: PtzFollowRequest) => PtzOutcome<PtzFollow>;
  /** Ends the follow; the camera stays where it is. */
  stopFollow: (deviceId: string) => PtzOutcome<undefined>;
  followState: (deviceId: string) => PtzOutcome<PtzFollowState>;
  /** "Try steps again": forgets that the camera's steps were seen not to turn it; the capabilities now. */
  resetSteps: (deviceId: string) => PtzOutcome<PtzCapabilities>;
}

/** The ids of the mock cameras that have a PTZ, and how each behaves. */
export const MOCK_PTZ_CAMERAS: Readonly<Record<string, Behaviour>> = {
  yard: 'positions',
  orchard: 'slots',
  gantry: 'pulses',
  dune: 'fixed',
};

export function createMockPtz(
  now: () => number = () => Date.now(),
  /** The signed-in person's name, for who started a follow and who took the camera from one. */
  person: () => string | null = () => null,
): MockPtz {
  const cameras = new Map<string, State>(
    Object.entries(MOCK_PTZ_CAMERAS).map(([id, behaviour]) => [id, seed(behaviour)]),
  );
  // A browser test ends a follow as the box would for a reason of its own (src/api/mockFollow.ts).
  registerFollowEnder((cameraId, reason, by) => {
    const state = cameras.get(cameraId);
    if (state?.follow == null) return false;
    state.follow = null;
    mockFollowEnded(cameraId, reason, by ?? null);
    return true;
  });

  const busy = (state: State): PtzOutcome<never> | null => {
    if (state.held === null) return null;
    const seconds = Math.ceil((state.held.untilMs - now()) / 1000);
    if (seconds <= 0) {
      state.held = null;
      return null;
    }
    return refuse(
      409,
      PROBLEM_PTZ_BUSY,
      HELD_TITLES[state.held.by],
      `Try again in ${seconds} second${seconds === 1 ? '' : 's'}, or when they let go.`,
      { heldBy: state.held.by, retryAfterSeconds: seconds, sameUser: state.held.by === 'test' },
    );
  };

  const noPtz = () =>
    refuse(
      422,
      PROBLEM_PTZ_UNSUPPORTED,
      'This camera has no PTZ',
      'It offers no PTZ service, or none of its profiles has a PTZ configuration.',
    );

  const reports = (state: State) => state.behaviour === 'positions';

  const notStarted = () =>
    refuse(
      409,
      PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
      'No calibration was started',
      'Start the calibration again from the camera’s PTZ settings.',
    );

  /**
   * The measured response, its speeds worked out with the shares saved now (a picture a second at full velocity on a quarter-range view), so a calibration
   * made after the measurement shows at once; null until it has run.
   */
  function responseOf(state: State): PtzResponse | null {
    return state.responseMeasuredAt === null ? null : responseAt(state, state.responseMeasuredAt);
  }

  function responseAt(state: State, measuredAt: string): PtzResponse {
    const speeds = (share: number | null) =>
      share === null
        ? []
        : [0.2, 0.4, 0.6, 0.8, 1].map((velocity) => ({
            velocity,
            imageSpeed: Math.round(((velocity * 0.25) / share) * 1000) / 1000,
          }));
    const uncalibrated = [
      state.shares.pan === null ? 'pan' : null,
      state.shares.tilt === null ? 'tilt' : null,
    ]
      .filter((axis) => axis !== null)
      .join(' and ');
    return {
      measuredAt,
      stepDelayMs: 600,
      stepTimeMs: 700,
      continuousDelayMs: 550,
      panSpeeds: speeds(state.shares.pan),
      tiltSpeeds: speeds(state.shares.tilt),
      // Continuous only with a table of speeds to drive it by, as the box says: an uncalibrated axis has none yet.
      panContinuous: state.shares.pan !== null,
      tiltContinuous: state.shares.tilt !== null,
      // The mock camera's zoom curve: its picture fully zoomed in is 8.2 times narrower than at its widest.
      zoomNarrowsUpTo: 8.2,
      missing: uncalibrated
        ? {
            calibration: `Calibrate the view in this camera's PTZ settings (${uncalibrated}). The speeds of continuous moves are worked out from it; no new measurement is needed.`,
          }
        : {},
    };
  }

  /** What passed the test, for the capabilities and for what is offered. */
  function caps(state: State): PtzCapabilities {
    const full = state.behaviour === 'positions';
    const tested = state.tested;
    const canReportPosition = tested && full;
    const canSavePreset = tested;
    const canRemovePreset = tested && full;
    const homeWorks = tested && full;
    const savesPositions = canReportPosition;
    // No position and no working home, as the box decides it: no home in Bullseye and no follow.
    const noWayHome = tested && !canReportPosition && !homeWorks;
    const reasons: Record<string, string> = {};
    if (tested && !full) {
      reasons.canReportPosition = 'The camera does not tell where it points.';
      reasons.canAbsolute =
        'Going to a position can only be checked on a camera that reports where it points.';
      reasons.canRemovePreset = "This camera doesn't allow removing presets.";
      reasons.homeWorks =
        'Going home can only be checked on a camera that reports where it points.';
    }
    const turns = state.behaviour !== 'fixed';
    const offer: PtzOffer = {
      move: turns,
      zoom: true,
      center: turns,
      presets: true,
      savePreset: tested,
      saveStorage: !tested ? null : savesPositions ? 'position' : 'camera',
      // Unknown is "try": only a test that measured a no turns removing off.
      removePreset: !tested || canRemovePreset,
      goHome: homeWorks || (savesPositions && state.home !== null),
      setHome: homeWorks || savesPositions,
      homeKind: homeWorks ? 'camera' : savesPositions ? 'stored' : null,
      selfTest: true,
      nudge: true,
      centerApproximate: state.stepsIgnored,
      follow: turns && !noWayHome,
      followZoom: turns && !noWayHome,
    };
    return {
      hasPtz: true,
      tested,
      testedAt: state.testedAt,
      canMove: true,
      canReportPosition,
      canAbsolute: canReportPosition,
      canSavePreset,
      canRemovePreset,
      canMoveDiagonally: true,
      homeWorks,
      noWayHome,
      reasons,
      leftoverTestPreset: tested && !full ? '9' : null,
      offer,
      node:
        state.behaviour === 'fixed'
          ? {
              ...NODE,
              continuousPanTilt: false,
              relativePanTilt: false,
              relativeFov: false,
              absolute: false,
            }
          : { ...NODE, absolute: full },
      home: { supported: offer.goHome, settable: offer.setHome },
      moveModes: !turns ? [] : full ? ['fov', 'absolute'] : ['fov'],
      response: responseOf(state),
      steps: {
        route: !turns ? 'none' : state.stepsIgnored ? 'pulses' : 'steps',
        steps: state.stepsIgnored ? 'ignored' : 'unknown',
        pulses: state.stepsIgnored ? 'works' : 'unknown',
        seenBy: state.stepsIgnored ? 'picture' : null,
        at: state.stepsIgnored ? new Date(now() - 3_600_000).toISOString() : null,
        learnedFrom: null,
      },
    };
  }

  const action = (fields: Partial<PtzAction>): PtzAction => ({
    ok: true,
    verified: false,
    note: '',
    preset: null,
    position: null,
    superseded: false,
    method: null,
    ...fields,
  });

  function withCamera<Body>(
    deviceId: string,
    run: (state: State) => PtzOutcome<Body>,
    lock = false,
  ): PtzOutcome<Body> {
    const state = cameras.get(deviceId);
    if (!state) return noPtz();
    if (lock) {
      const held = busy(state);
      if (held) return held;
      // A person's command takes the camera: a follow under way ends, and the camera stays where they move it.
      if (state.follow !== null) {
        state.follow = null;
        mockFollowEnded(deviceId, 'taken_over', person());
      }
    }
    return run(state);
  }

  function invalidFields(errors: FieldError[]): PtzOutcome<never> {
    return {
      kind: 'problem',
      status: 422,
      type: PROBLEM_VALIDATION,
      title: 'The request cannot be used as it is',
      errors,
    };
  }

  const cleanName = (name: unknown): string | null =>
    typeof name === 'string' && name.trim().length > 0 && name.trim().length <= 80
      ? name.trim()
      : null;

  const clamp = (value: number, low: number, high: number) => Math.min(high, Math.max(low, value));

  const uses = (state: State, key: string) => {
    const list: { kind: string; description: string }[] = [];
    if (key === 'pos:home') {
      list.push({ kind: 'home', description: "It is this camera's home position." });
      if (state.returnHomeAfter > 0) {
        list.push({
          kind: 'return-home',
          description: `The camera goes home after ${state.returnHomeAfter} seconds without control, and goes here.`,
        });
      }
    }
    if (state.returnPreset === key) {
      list.push({
        kind: 'autotrack-return',
        description:
          'Autotrack brings the camera back here when a followed target is lost or a follow ends.',
      });
    }
    return list;
  };

  /** How far the point is from the mocked person's box, in shares of the picture (0 inside it). */
  const offTarget = (x: number, y: number) => {
    const target = MOCK_FOLLOW_TARGET;
    const dx = Math.max(target.x - x, 0, x - (target.x + target.width));
    const dy = Math.max(target.y - y, 0, y - (target.y + target.height));
    return Math.hypot(dx, dy);
  };

  return {
    hold: (deviceId, by, seconds) => {
      const state = cameras.get(deviceId);
      if (state) state.held = { by, untilMs: now() + seconds * 1000 };
    },
    setReturnPreset: (deviceId, key) => {
      const state = cameras.get(deviceId);
      if (state) state.returnPreset = key;
    },
    continuousMeasured: (deviceId) => {
      // What the measurement found, whatever the calibration (as the box reads it): the mocked camera that can be measured takes
      // continuous moves at distinct speeds on both axes.
      const state = cameras.get(deviceId);
      return !state || state.responseMeasuredAt === null ? null : true;
    },
    follow: (deviceId, request) =>
      withCamera(deviceId, (state) => {
        const errors: FieldError[] = [];
        if (!(request.x >= 0 && request.x <= 1)) {
          errors.push({
            path: 'x',
            message: 'x is a point of the picture, 0 to 1 from the left.',
          });
        }
        if (!(request.y >= 0 && request.y <= 1)) {
          errors.push({
            path: 'y',
            message: 'y is a point of the picture, 0 to 1 from the top.',
          });
        }
        if (errors.length > 0) return invalidFields(errors);
        const held = busy(state);
        if (held) return held;
        if (offTarget(request.x, request.y) > 0.1) {
          return refuse(
            422,
            PROBLEM_AUTOTRACK_NOTHING_THERE,
            'Nothing to follow there',
            'Click on a person or a vehicle in the picture.',
          );
        }
        const { label, ...box } = MOCK_FOLLOW_TARGET;
        const trackId = `track-${state.nextTrack++}`;
        // The pick first, as on the box: a follow under way is left as it is when the pick fails, and replaced by this one
        // when it succeeds (its follow socket goes on with the new target, with no end between).
        if (state.follow !== null) mockFollowEnded(deviceId, 'stopped', person(), true);
        state.follow = { trackId, label, startedAt: new Date(now()).toISOString(), box };
        mockFollowStarted(deviceId, { trackId, label, box }, person());
        return done({ trackId, label });
      }),
    resetSteps: (deviceId) =>
      withCamera(deviceId, (state) => {
        state.stepsIgnored = false;
        return done(caps(state));
      }),
    stopFollow: (deviceId) =>
      withCamera(deviceId, (state) => {
        if (state.follow !== null) {
          state.follow = null;
          mockFollowEnded(deviceId, 'stopped', person());
        }
        return done(undefined);
      }),
    followState: (deviceId) =>
      withCamera(deviceId, (state) =>
        done(
          state.follow === null
            ? {
                state: 'idle',
                trackId: null,
                label: null,
                startedBy: null,
                userName: null,
                startedAt: null,
                box: null,
              }
            : {
                state: 'following',
                trackId: state.follow.trackId,
                label: state.follow.label,
                startedBy: 'person',
                userName: null,
                startedAt: state.follow.startedAt,
                box: state.follow.box,
              },
        ),
      ),
    setReturnHomeAfter: (deviceId, seconds) => {
      const state = cameras.get(deviceId);
      if (state) state.returnHomeAfter = seconds;
    },
    setAxes: (deviceId, axes) => {
      const state = cameras.get(deviceId);
      if (state) state.axes = { ...state.axes, ...axes };
    },
    told: (deviceId) => cameras.get(deviceId)?.told ?? [],
    capabilities: (deviceId) => {
      const state = cameras.get(deviceId);
      return state
        ? caps(state)
        : {
            hasPtz: false,
            tested: false,
            testedAt: null,
            canMove: false,
            canReportPosition: false,
            canAbsolute: false,
            canSavePreset: false,
            canRemovePreset: false,
            canMoveDiagonally: true,
            homeWorks: false,
            reasons: {},
            leftoverTestPreset: null,
            offer: NO_OFFER,
            node: null,
            home: { supported: false, settable: false },
          };
    },
    move: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          const errors: FieldError[] = [];
          for (const name of ['pan', 'tilt', 'zoom'] as const) {
            const value = request[name] ?? 0;
            if (!Number.isFinite(value) || value < -1 || value > 1) {
              errors.push({ path: name, message: 'A velocity is -1 to 1.' });
            }
          }
          const timeout = request.timeoutMs ?? 1000;
          if (!Number.isInteger(timeout) || timeout < 1 || timeout > 1000) {
            errors.push({
              path: 'timeoutMs',
              message:
                'The timeout is 1 to 1000 milliseconds; the page resends while the control is held.',
            });
          }
          if (errors.length > 0) return invalidFields(errors);
          const sent = applyAxes(state.axes, request.pan ?? 0, request.tilt ?? 0);
          state.told.push({ ...sent, zoom: request.zoom ?? 0, kind: 'move' });
          state.position = {
            pan: clamp(state.position.pan + sent.pan * 0.05, -1, 1),
            tilt: clamp(state.position.tilt + sent.tilt * 0.05, -1, 1),
            zoom: clamp(state.position.zoom + (request.zoom ?? 0) * 0.05, 0, 1),
          };
          return done(
            action({
              note: 'The camera was told to move. It stops by itself when the commands stop.',
            }),
          );
        },
        true,
      ),
    nudge: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          const errors: FieldError[] = [];
          for (const name of ['pan', 'tilt', 'zoom'] as const) {
            const value = request[name] ?? 0;
            if (!Number.isFinite(value) || value < -1 || value > 1) {
              errors.push({ path: name, message: 'A velocity is -1 to 1.' });
            }
          }
          if (
            errors.length === 0 &&
            (request.pan ?? 0) === 0 &&
            (request.tilt ?? 0) === 0 &&
            (request.zoom ?? 0) === 0
          ) {
            errors.push({
              path: 'pan',
              message: 'A nudge goes somewhere: give a direction for pan, tilt or zoom.',
            });
          }
          if (errors.length > 0) return invalidFields(errors);
          const sent = applyAxes(state.axes, request.pan ?? 0, request.tilt ?? 0);
          state.told.push({ ...sent, zoom: request.zoom ?? 0, kind: 'nudge' });
          state.position = {
            pan: clamp(state.position.pan + sent.pan * 0.05, -1, 1),
            tilt: clamp(state.position.tilt + sent.tilt * 0.05, -1, 1),
            zoom: clamp(state.position.zoom + (request.zoom ?? 0) * 0.05, 0, 1),
          };
          // As the box does for a camera that moves continuously: a short timed move, never a step in the field-of-view space.
          return done(
            action({ note: 'The camera was told to move for a moment.', method: 'timed' }),
          );
        },
        true,
      ),
    stop: (deviceId) =>
      withCamera(deviceId, () => done(action({ note: 'The camera was told to stop.' })), true),
    center: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          const errors: FieldError[] = [];
          if (!(request.x >= 0 && request.x <= 1)) {
            errors.push({
              path: 'x',
              message: 'x is a point of the picture, 0 to 1 from the left.',
            });
          }
          if (!(request.y >= 0 && request.y <= 1)) {
            errors.push({
              path: 'y',
              message: 'y is a point of the picture, 0 to 1 from the top.',
            });
          }
          if (errors.length > 0) return invalidFields(errors);
          if (state.behaviour === 'fixed') {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              "This camera can't move that way",
              'It has no relative or absolute move for pan and tilt.',
            );
          }
          if (state.behaviour === 'pulses') {
            // As the box: its steps are answered and do not turn it, so the click is a short timed turn.
            state.stepsIgnored = true;
            state.position = {
              ...state.position,
              pan: clamp(state.position.pan + (request.x - 0.5) * 0.4, -1, 1),
              tilt: clamp(state.position.tilt + (0.5 - request.y) * 0.25, -1, 1),
            };
            return done(
              action({
                note: 'The camera turned for a moment toward the point: its steps do not turn it, so how far it goes is approximate.',
                method: 'pulse',
              }),
            );
          }
          const fov = state.behaviour === 'positions';
          state.position = {
            ...state.position,
            pan: clamp(state.position.pan + (request.x - 0.5) * 0.5, -1, 1),
            tilt: clamp(state.position.tilt + (0.5 - request.y) * 0.3, -1, 1),
          };
          return done(
            action({
              note: fov
                ? "The move used the camera's field-of-view space."
                : "The move is a calibrated share of the camera's range, taking the camera as zoomed out; how far it goes varies by camera.",
              method: fov ? 'fov' : 'proportional',
            }),
          );
        },
        true,
      ),
    zoom: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          if (!(request.velocity >= -1 && request.velocity <= 1)) {
            return invalidFields([{ path: 'velocity', message: 'A velocity is -1 to 1.' }]);
          }
          state.position = {
            ...state.position,
            zoom: clamp(state.position.zoom + request.velocity * 0.05, 0, 1),
          };
          return done(action({ note: 'The camera was told to zoom.' }));
        },
        true,
      ),
    presets: (deviceId) =>
      withCamera(deviceId, (state) =>
        done({
          presets: state.presets.map((preset) => ({ ...preset })),
          imported: [],
          vanished: [],
        }),
      ),
    save: (deviceId, name, wanted) =>
      withCamera(
        deviceId,
        (state) => {
          const clean = cleanName(name);
          if (clean === null) {
            return invalidFields([{ path: 'name', message: 'The name is 1 to 80 characters.' }]);
          }
          if (!state.tested) {
            return refuse(
              422,
              PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
              "This camera doesn't allow saving presets",
              'Run the PTZ test first. It finds out whether this camera can save presets, and presets are saved only on cameras that passed.',
            );
          }
          if (reports(state)) {
            const saved: PtzPreset = {
              key: `pos:${(state.nextToken++).toString(16).padStart(8, '0')}`,
              name: clean,
              kind: 'position',
              token: null,
              missing: false,
              cameraName: null,
              position: point(state.position, true),
              lastSeen: null,
              isHome: false,
            };
            state.presets.push(saved);
            return done(
              action({
                verified: true,
                note: 'Saved as a position in Bullseye. Nothing was written to the camera.',
                preset: saved,
                position: saved.position,
              }),
            );
          }
          // A slot the camera lists is taken; a preset it no longer lists leaves its slot free.
          const holder = (token: string) =>
            state.presets.find((preset) => preset.token === token && !preset.missing);
          const asked = typeof wanted === 'string' ? wanted.trim() : '';
          const taken = asked === '' ? undefined : holder(asked);
          if (taken) {
            return refuse(
              409,
              PROBLEM_PTZ_SLOT_TAKEN,
              `Slot ${asked} already holds “${taken.name}”`,
              'Rewrite that preset to save this view over it, or pick a free slot.',
            );
          }
          let token = asked;
          if (token === '') {
            while (holder(String(state.nextToken))) state.nextToken += 1;
            token = String(state.nextToken++);
          }
          const saved: PtzPreset = {
            ...slot(token, clean, null, false),
            cameraName: `Preset${token.padStart(3, '0')}`,
          };
          state.presets = [...state.presets.filter((preset) => preset.token !== token), saved];
          return done(
            action({
              verified: true,
              note: `The camera calls it '${saved.cameraName ?? ''}'; Bullseye shows '${clean}'.`,
              preset: saved,
            }),
          );
        },
        true,
      ),
    rename: (deviceId, key, name) =>
      withCamera(deviceId, (state) => {
        const clean = cleanName(name);
        if (clean === null) {
          return invalidFields([{ path: 'name', message: 'The name is 1 to 80 characters.' }]);
        }
        const preset = state.presets.find((candidate) => candidate.key === key);
        if (!preset)
          return refuse(404, 'urn:bullseye:problem:not-found', 'The preset was not found');
        preset.cameraName ??=
          preset.kind === 'camera' && preset.name !== clean ? preset.name : null;
        preset.name = clean;
        return done({
          presets: state.presets.map((item) => ({ ...item })),
          imported: [],
          vanished: [],
        });
      }),
    remove: (deviceId, key, force) =>
      withCamera(
        deviceId,
        (state) => {
          const preset = state.presets.find((candidate) => candidate.key === key);
          if (!preset)
            return refuse(404, 'urn:bullseye:problem:not-found', 'The preset was not found');
          const using = uses(state, key);
          if (using.length > 0 && !force) {
            return refuse(
              409,
              PROBLEM_PTZ_PRESET_IN_USE,
              'Something uses this preset',
              'Delete it anyway only if you mean to; the things listed will then have nowhere to go.',
              { uses: using },
            );
          }
          const listed = preset.kind === 'camera' && !preset.missing;
          if (listed && !state.tested && state.behaviour === 'slots') {
            // Not tested, so the camera is asked; this one says yes and keeps the preset.
            return done({
              result: action({
                ok: false,
                verified: false,
                note: 'The camera said it removed the preset, but it is still in its list. It was kept in Bullseye. Run the PTZ test to check what this camera supports.',
              }),
              uses: using,
            });
          }
          // Only a test that measured a no refuses without asking the camera.
          if (listed && state.tested && !caps(state).canRemovePreset) {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              "This camera doesn't allow removing presets",
              'The preset stays on the camera: it is listed there, so it would come back. Bullseye takes out only a preset the camera no longer has.',
            );
          }
          state.presets = state.presets.filter((candidate) => candidate.key !== key);
          return done({
            result: action({
              verified: true,
              note:
                preset.kind === 'position'
                  ? 'Removed from Bullseye. The camera held nothing.'
                  : 'Removed from the camera, and gone from its list.',
            }),
            uses: using,
          });
        },
        true,
      ),
    rewrite: (deviceId, key, force) =>
      withCamera(
        deviceId,
        (state) => {
          // The home Bullseye keeps is the position `pos:home`: what uses it is asked about first, as for a delete.
          if (key === 'pos:home' && state.home !== null) {
            const using = uses(state, key);
            if (using.length > 0 && !force) {
              return refuse(
                409,
                PROBLEM_PTZ_PRESET_IN_USE,
                'Something uses this preset',
                'Rewrite it anyway only if you mean to; the things listed will then go to the new view.',
                { uses: using },
              );
            }
            state.home = point(state.position, true);
            return done({
              result: action({ verified: true, position: state.home }),
              uses: using,
            });
          }
          const preset = state.presets.find((candidate) => candidate.key === key);
          if (!preset)
            return refuse(404, 'urn:bullseye:problem:not-found', 'The preset was not found');
          if (!state.tested) {
            return refuse(
              422,
              PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
              "This camera doesn't allow saving presets",
              'Run the PTZ test first. It finds out whether this camera can save presets, and presets are saved only on cameras that passed.',
            );
          }
          if (preset.missing) {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              'The camera no longer has this preset',
              'Add a new preset instead.',
            );
          }
          const using = uses(state, key);
          if (using.length > 0 && !force) {
            return refuse(
              409,
              PROBLEM_PTZ_PRESET_IN_USE,
              'Something uses this preset',
              'Rewrite it anyway only if you mean to; the things listed will then go to the new view.',
              { uses: using },
            );
          }
          const positions = reports(state);
          if (positions) preset.position = point(state.position, true);
          return done({
            result: action({
              verified: true,
              note: positions
                ? ''
                : "The camera does not report where it points, so the new view can't be checked.",
              preset: { ...preset },
              position: preset.position,
            }),
            uses: using,
          });
        },
        true,
      ),
    go: (deviceId, key) =>
      withCamera(
        deviceId,
        (state) => {
          const preset = state.presets.find((candidate) => candidate.key === key);
          if (!preset)
            return refuse(404, 'urn:bullseye:problem:not-found', 'The preset was not found');
          if (preset.position) {
            state.position = {
              pan: preset.position.pan ?? 0,
              tilt: preset.position.tilt ?? 0,
              zoom: preset.position.zoom ?? 0,
            };
          }
          return done(
            action({
              verified: preset.position !== null,
              note:
                preset.position !== null
                  ? 'The camera went to the preset and is there.'
                  : "The camera took the command. It does not report where it points, so arrival can't be confirmed.",
              position: preset.position,
            }),
          );
        },
        true,
      ),
    goHome: (deviceId) =>
      withCamera(
        deviceId,
        (state) => {
          const available = caps(state).offer.goHome;
          if (!available) {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              'This camera has no home position that works',
              state.tested
                ? 'Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points.'
                : 'Run the PTZ test first, which finds out whether its home works.',
            );
          }
          state.position = {
            pan: state.home?.pan ?? 0,
            tilt: state.home?.tilt ?? 0,
            zoom: state.home?.zoom ?? 0,
          };
          mockBackAtReturn(deviceId);
          return done(
            action({
              verified: true,
              note: 'The camera went home and is at its home position.',
              position: point(state.position, true),
            }),
          );
        },
        true,
      ),
    confirmHome: (deviceId) =>
      withCamera(
        deviceId,
        () =>
          done(
            action({
              verified: true,
              note: 'Bullseye counts the camera as home again. Its zones apply.',
            }),
          ),
        true,
      ),
    setHome: (deviceId, force) =>
      withCamera(
        deviceId,
        (state) => {
          if (!caps(state).offer.setHome) {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              "This camera doesn't allow setting its home position",
              state.tested
                ? 'Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points.'
                : 'Run the PTZ test first, which finds out whether home works on this camera.',
            );
          }
          if (
            (caps(state).homeWorks || state.home !== null) &&
            state.returnHomeAfter > 0 &&
            !force
          ) {
            return refuse(
              409,
              PROBLEM_PTZ_PRESET_IN_USE,
              "Something uses this camera's home position",
              'Set it anyway only if you mean to; the things listed will then go to the new place.',
              {
                uses: [
                  {
                    kind: 'return-home',
                    description: `The camera goes home after ${state.returnHomeAfter} seconds without control, and goes here.`,
                  },
                ],
              },
            );
          }
          state.home = point(state.position, true);
          return done(
            action({
              verified: true,
              note: "Bullseye keeps this position as the camera's home. Nothing was written to the camera.",
              position: state.home,
            }),
          );
        },
        true,
      ),
    selfTest: (deviceId, consent) =>
      withCamera(
        deviceId,
        (state) => {
          if (consent !== true) {
            return invalidFields([
              {
                path: 'consent',
                message:
                  'The test moves the camera and saves a test preset on it. Say that this is all right with consent: true.',
              },
            ]);
          }
          state.tested = true;
          state.testedAt = new Date(now()).toISOString();
          return done({
            capabilities: caps(state),
            notes:
              state.behaviour === 'slots'
                ? [
                    "The camera would not remove the test preset, so one called 'Bullseye test' (slot 9) remains on it.",
                  ]
                : [],
          });
        },
        true,
      ),
    measureResponse: (deviceId) =>
      withCamera(
        deviceId,
        (state) => {
          if (!reports(state)) {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              "This camera's response can't be measured",
              'It does not say where it points, so there is nothing to time its moves by. Autotrack moves it in steps with standard timings.',
            );
          }
          const measuredAt = new Date(now()).toISOString();
          state.responseMeasuredAt = measuredAt;
          return done(responseAt(state, measuredAt));
        },
        true,
      ),
    setShares: (deviceId, shares) => {
      const state = cameras.get(deviceId);
      if (state) state.shares = { ...state.shares, ...shares };
    },
    calibrationStart: (deviceId) =>
      withCamera(
        deviceId,
        (state) => {
          if (state.behaviour !== 'positions') {
            return refuse(
              422,
              PROBLEM_PTZ_UNSUPPORTED,
              'This camera cannot be calibrated',
              'Calibration needs a camera that goes to a position (the Absolute move mode).',
            );
          }
          // A start while one is open keeps the first start position, as the box does.
          state.calibration = {
            start: state.calibration?.start ?? { ...state.position },
            step: null,
          };
          return done({
            panShare: state.shares.pan ?? BUILT_IN_SHARES.pan,
            tiltShare: state.shares.tilt ?? BUILT_IN_SHARES.tilt,
            panCalibrated: state.shares.pan !== null,
            tiltCalibrated: state.shares.tilt !== null,
            swapAxes: state.axes.swap,
          });
        },
        true,
      ),
    calibrationStep: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          if (state.calibration === null) return notStarted();
          const errors: FieldError[] = [];
          // The body is JSON from the page: the axis is checked, whatever the type says.
          const asked: unknown = request.axis;
          if (asked !== 'pan' && asked !== 'tilt') {
            errors.push({ path: 'axis', message: 'The axis is pan or tilt.' });
          }
          const scale = request.scale ?? 1;
          if (!(scale >= 0.1 && scale <= 1.5)) {
            errors.push({ path: 'scale', message: 'The scale is 0.1 to 1.5.' });
          }
          const direction: unknown = request.direction;
          if (direction !== undefined && direction !== 'positive' && direction !== 'negative') {
            errors.push({ path: 'direction', message: 'The direction is positive or negative.' });
          }
          if (errors.length > 0) return invalidFields(errors);
          const axis = request.axis;
          const start = state.calibration.start;
          // The way asked, through the camera's corrections. Without one the box turns toward the end with more room; the mocked
          // camera starts near the middle of its range, and turns up it, as it always has here.
          const up =
            request.direction === undefined
              ? true
              : cameraWay(state.axes, axis, request.direction === 'positive');
          const amount =
            (up ? 1 : -1) * 0.25 * (state.shares[axis] ?? BUILT_IN_SHARES[axis]) * scale * RANGE;
          const turn = clamp(start[axis] + amount, -1, 1) - start[axis];
          if (request.direction !== undefined && Math.abs(turn) < 0.2 * Math.abs(amount)) {
            return refuse(
              422,
              PROBLEM_PTZ_CALIBRATION_NO_ROOM,
              'No room to turn this way',
              'The camera is at the end of its turn this way. Turn the other way.',
            );
          }
          state.position = { ...start, [axis]: start[axis] + turn };
          state.calibration.step = { axis, turn };
          return done({
            axis,
            direction: cameraWay(state.axes, axis, up) ? 'positive' : 'negative',
            reached: Math.round((turn / amount) * 10000) / 10000,
          });
        },
        true,
      ),
    calibrationPoint: (deviceId, request) =>
      withCamera(
        deviceId,
        (state) => {
          const calibration = state.calibration;
          if (calibration === null) return notStarted();
          const step = calibration.step;
          if (step === null || step.axis !== request.axis) {
            return refuse(
              409,
              PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
              'The camera was not turned for this axis',
              'Turn the camera first, then click where the middle went.',
            );
          }
          const errors: FieldError[] = [];
          if (!(request.x >= 0 && request.x <= 1)) {
            errors.push({
              path: 'x',
              message: 'x is a point of the picture, 0 to 1 from the left.',
            });
          }
          if (!(request.y >= 0 && request.y <= 1)) {
            errors.push({
              path: 'y',
              message: 'y is a point of the picture, 0 to 1 from the top.',
            });
          }
          if (errors.length > 0) return invalidFields(errors);
          // The way the old middle should have gone: left after a pan right, down after a tilt up (the other way after a turn back).
          const offset = step.axis === 'pan' ? 0.5 - request.x : request.y - 0.5;
          if (Math.abs(offset) < 0.03) {
            return refuse(
              422,
              PROBLEM_PTZ_CALIBRATION_UNCLEAR,
              'The click is too near the middle',
              'Click the same thing again where it is now. If you cannot find it, press “I can’t find it”.',
            );
          }
          if (offset * step.turn < 0) {
            const inverted = step.axis === 'pan' ? state.axes.invertPan : state.axes.invertTilt;
            const name = step.axis === 'pan' ? 'Invert left and right' : 'Invert up and down';
            return refuse(
              422,
              PROBLEM_PTZ_CALIBRATION_INVERTED,
              'The camera turned the other way',
              `Turn ${inverted ? 'off' : 'on'} ${name} in this camera’s PTZ settings, then calibrate again.`,
              {
                setting: step.axis === 'pan' ? 'ptz.invert_pan' : 'ptz.invert_tilt',
                turnOn: !inverted,
              },
            );
          }
          const share = Math.round((step.turn / RANGE / offset) * 1000) / 1000;
          if (share < 0.01 || share > 1) {
            return refuse(
              422,
              PROBLEM_PTZ_CALIBRATION_UNCLEAR,
              'The click does not fit the turn',
              'Click the same thing again where it is now, or press “I can’t find it”.',
            );
          }
          const averageWith = request.averageWith;
          const kept =
            averageWith === undefined
              ? share
              : Math.round(((share + averageWith) / 2) * 1000) / 1000;
          state.shares[step.axis] = kept;
          state.position = { ...calibration.start };
          calibration.step = null;
          return done({ axis: step.axis, share: kept, measured: share });
        },
        true,
      ),
    calibrationEnd: (deviceId) =>
      withCamera(deviceId, (state) => {
        if (state.calibration !== null) state.position = { ...state.calibration.start };
        state.calibration = null;
        return done(undefined);
      }),
  };
}
