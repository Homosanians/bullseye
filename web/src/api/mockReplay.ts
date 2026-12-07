/*
 * The mock's analysis replay: `POST devices/{id}/replay` and its DELETE, and the canned trace its
 * socket (`events/stream?replay=`, src/video/mockLive.ts) plays. Mock-only, as mock.ts is: the
 * screens' code never imports it.
 *
 * The trace is 30 s of a sub stream at 10 fps, whatever span was asked, with every stage and
 * every code the web words, so the overlay, the strip and the panel have each case to draw:
 *
 * - 0 to 2 s: nothing moves, the gate sleeps. At the motion wake, the frames at 1.6 and 1.8 s
 *   go to the detector too (motion_lookback).
 * - 2 to 9 s: motion wakes the detector. A person (track 1) is started, confirmed, held back
 *   until it has moved, reported, enters and leaves the zone "Dune", and ends. A parked
 *   vehicle is dropped as stationary, a small animal as too small, a package as a label not
 *   looked for. A second person under the new-track score never starts a track; boxes under
 *   the least score extend track 1 or stay unmatched. A weak person (weak track 1) ends merged
 *   into track 1.
 * - 10 to 12 s: no footage (its record at the last frame before, 9.9 s, 2.1 s long).
 * - 12 to 20 s: a camera event wakes it (trigger), the PTZ camera moves (ptz) and a vehicle
 *   (track 2) is held in an exclude zone, seen away from home, ended by the move, then a parked
 *   vehicle (track 3) is remembered. A reported track keeps its 1 fps floor.
 * - 20 to 24 s: the camera always analyses; then its decode gate skips the idle units.
 * - 24 to 30 s: asleep again.
 */
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_REPLAY_BUSY,
  PROBLEM_REPLAY_TOO_LONG,
  PROBLEM_VALIDATION,
  type ApiRoutes,
  type ProblemDetails,
  type ReplayStarted,
  type ReplayTraceMessage,
  type ReplayValues,
  type TraceBox,
  type TraceRecord,
} from './types';

type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export const MOCK_REPLAY_SECONDS = 30;
const FRAME_MS = 100;
/** The canned zone's id; its name comes from the camera's zones in the mock (the replay overlay's). */
export const MOCK_REPLAY_ZONE = 'zone-dune';

const box = (
  x1: number,
  y1: number,
  width: number,
  height: number,
  score: number,
  label: string,
  code: string,
  track = 0,
): TraceBox => ({ x1, y1, x2: x1 + width, y2: y1 + height, score, label, code, track });

/** The changed cells of a sample, 16 by 9 bits in 18 bytes, as base64: a block of cells around the column `column`. */
function cellsAround(column: number): string {
  const bytes = new Uint8Array(18);
  for (let row = 3; row < 8; row += 1) {
    for (let col = Math.max(0, column - 1); col <= Math.min(15, column + 1); col += 1) {
      const bit = row * 16 + col;
      bytes[bit >> 3] = (bytes[bit >> 3] ?? 0) | (1 << (bit & 7));
    }
  }
  return btoa(String.fromCharCode(...bytes));
}

/** The records of one frame, `index` tenths of a second from the start. */
function frameRecords(index: number, atMs: number, least: number): TraceRecord[] {
  const second = index / 10;
  const records: TraceRecord[] = [];
  const at = (record: Omit<TraceRecord, 'atMs'>) => records.push({ atMs, ...record });

  // 20 to 24 s: an "always" camera, then idle units the decode gate skips (a camera-event camera).
  const skipped = second >= 22 && second < 24;
  at({ stage: 'decode', code: skipped ? 'skipped' : 'decoded' });
  if (skipped) return records;

  // Motion, one sample every half second.
  if (index % 5 === 0) {
    const moving = (second >= 2 && second < 9) || (second >= 12 && second < 20);
    const settling = second >= 9 && second < 10;
    const share = moving ? 0.04 + 0.02 * Math.sin(index) : settling ? 0.03 : 0.002;
    at({
      stage: 'motion',
      code: moving ? 'active' : settling ? 'settling' : 'quiet',
      value: share,
      line: 0.02,
      ...(moving ? { cells: cellsAround(Math.floor(((second % 10) / 10) * 16)) } : {}),
    });
  }

  // The gate: due on every other frame while awake (5 fps of 10), its cause by the part.
  const awake = (second >= 2 && second < 9) || (second >= 12 && second < 22);
  const cause =
    second >= 20
      ? 'always'
      : second >= 15 && second < 15.5
        ? 'ptz'
        : second >= 12
          ? 'trigger'
          : 'motion';
  // The motion wake at 2 s looks back: the frames just before it go to the detector too.
  const lookback = index === 16 || index === 18;
  const due = (awake && index % 2 === 0) || lookback;
  // A reported track keeps its 1 fps floor while nothing else wakes the detector.
  const floor = !awake && second >= 9 && second < 10 && index % 10 === 0;
  at({
    stage: 'gate',
    code: lookback ? 'motion_lookback' : floor ? 'floor' : due ? cause : awake ? 'rate' : 'asleep',
  });
  if (!due && !floor) return records;

  const detected: TraceBox[] = [];
  const later: TraceRecord[] = [];
  const add = (record: Omit<TraceRecord, 'atMs'>) => later.push({ atMs, ...record });

  if (second >= 2 && second < 9) {
    // Track 1, a person walking left to right; under the least score now and then.
    const x = 0.1 + (second - 2) * 0.1;
    const under = index % 6 === 4;
    const score = under ? least - 0.12 : least + 0.15;
    const first = index === 20;
    const confirmed = index >= 26;
    const person = box(x, 0.3, 0.08, 0.3, score, 'person', '', confirmed ? 1 : 0);
    detected.push(person);
    add({
      stage: 'tracker',
      code: first ? 'started' : under ? 'matched_low' : 'matched_high',
      track: confirmed ? 1 : 0,
      boxes: [{ ...person, code: first ? 'started' : under ? 'matched_low' : 'matched_high' }],
    });
    if (index === 26) add({ stage: 'track', code: 'confirmed', track: 1, hold: 'none' });
    if (index === 28) add({ stage: 'track', code: 'held', track: 1, hold: 'not_moved' });
    // Read as an animal for a moment, on a camera that does not look for animals.
    if (index === 32)
      add({ stage: 'track', code: 'held', track: 1, hold: 'label_not_looked_for' });
    if (index === 40) add({ stage: 'track', code: 'reported', track: 1, hold: 'none' });
    if (index > 40 && index % 10 === 0)
      add({ stage: 'track', code: 'updated', track: 1, hold: 'none' });
    if (index === 50) add({ stage: 'zone', code: 'entered', track: 1, zoneId: MOCK_REPLAY_ZONE });
    if (index === 70) add({ stage: 'zone', code: 'left', track: 1, zoneId: MOCK_REPLAY_ZONE });

    // A parked vehicle, a small animal and a package: dropped before the tracker.
    const parked = box(0.7, 0.55, 0.25, 0.2, 0.82, 'vehicle', 'stationary');
    const small = box(0.5, 0.8, 0.02, 0.02, 0.66, 'animal', 'too_small');
    const parcel = box(0.3, 0.75, 0.05, 0.05, 0.71, 'package', 'label_not_looked_for');
    detected.push(parked, small, parcel);
    for (const dropped of [parked, small, parcel])
      add({ stage: 'filter', code: dropped.code, boxes: [dropped] });

    // A second person, over the least score but under the new-track score (least + 0.1).
    if (second >= 3 && second < 4) {
      const second_ = box(0.55, 0.32, 0.07, 0.28, least + 0.05, 'person', 'under_new_track');
      detected.push(second_);
      add({ stage: 'tracker', code: 'under_new_track', boxes: [second_] });
    }
    // A faint box nothing matches, and one under the tracker's floor.
    if (index % 8 === 0) {
      const faint = box(0.85, 0.2, 0.05, 0.12, 0.22, 'person', 'unmatched_low');
      detected.push(faint);
      add({ stage: 'tracker', code: 'unmatched_low', boxes: [faint] });
    }
    if (index === 30) {
      const floorBox = box(0.05, 0.05, 0.04, 0.06, 0.08, 'person', 'below_floor');
      detected.push(floorBox);
      add({ stage: 'tracker', code: 'below_floor', boxes: [floorBox] });
    }
    // A weak person beside track 1: weak track 1 (the weak tracker counts from 1 too), ended
    // merged into it. As in the pipeline, the camera's tracker judges the box first (under the
    // least score, nothing to extend), then the weak tracker keeps it.
    if (second >= 5 && second < 6) {
      const weakIndex = index - 50;
      const weak = box(x + 0.01, 0.31, 0.08, 0.3, 0.3, 'person', '', weakIndex >= 4 ? 1 : 0);
      detected.push(weak);
      add({
        stage: 'tracker',
        code: 'unmatched_low',
        boxes: [{ ...weak, code: 'unmatched_low', track: 0 }],
      });
      add({
        stage: 'weak_tracker',
        code: weakIndex === 0 ? 'started' : 'matched_high',
        weak: true,
        track: weakIndex >= 4 ? 1 : 0,
        boxes: [{ ...weak, code: weakIndex === 0 ? 'started' : 'matched_high' }],
      });
      if (weakIndex === 4)
        add({ stage: 'track', code: 'confirmed', track: 1, weak: true, hold: 'none' });
      if (weakIndex === 8)
        add({ stage: 'track', code: 'ended', track: 1, weak: true, hold: 'merged_into_live' });
    }
  }
  if (floor && index === 90) {
    // A surer box changes track 1's label: it ends, and the same object goes on as track 4.
    add({ stage: 'track', code: 'ended', track: 1, hold: 'relabelled' });
    add({ stage: 'track', code: 'confirmed', track: 4, hold: 'none' });
    add({ stage: 'track', code: 'reported', track: 4, hold: 'none' });
  }

  if (second >= 12 && second < 20) {
    // Track 2, a vehicle in the exclude zone, then away from home, then ended by the PTZ move.
    const vehicle = box(0.2, 0.5, 0.2, 0.15, 0.77, 'vehicle', '', index >= 126 ? 2 : 0);
    detected.push(vehicle);
    const code = index === 120 ? 'started' : 'matched_high';
    if (index <= 150) {
      add({
        stage: 'tracker',
        code,
        track: index >= 126 ? 2 : 0,
        boxes: [{ ...vehicle, code }],
      });
    }
    if (index === 126) add({ stage: 'track', code: 'confirmed', track: 2, hold: 'none' });
    if (index === 128) add({ stage: 'track', code: 'held', track: 2, hold: 'excluded' });
    if (index === 140) add({ stage: 'track', code: 'reported', track: 2, hold: 'ptz_away' });
    if (index === 150) add({ stage: 'track', code: 'ended', track: 2, hold: 'ended_by_ptz' });
    // Track 3, a vehicle that parks: ended and remembered.
    if (index >= 160) {
      const parked = box(0.6, 0.6, 0.2, 0.15, 0.8, 'vehicle', '', index >= 166 ? 3 : 0);
      const parkedCode = index === 160 ? 'started' : 'matched_high';
      add({
        stage: 'tracker',
        code: parkedCode,
        track: index >= 166 ? 3 : 0,
        boxes: [{ ...parked, code: parkedCode }],
      });
      if (index === 166) add({ stage: 'track', code: 'confirmed', track: 3, hold: 'none' });
      if (index === 198) add({ stage: 'track', code: 'remembered', track: 3, hold: 'none' });
    }
  }

  if (detected.length > 0 || due || floor) {
    const best = detected.reduce((most, one) => Math.max(most, one.score), 0);
    at({ stage: 'detector', code: 'detected', value: best, line: least, boxes: detected });
  }
  records.push(...later);
  return records;
}

/**
 * The canned trace as the socket's messages, from `fromMs`: the start, one message per second of
 * footage (a gap from 9.9 to 12 s), and the end.
 */
export function mockReplayMessages(
  replayId: string,
  fromMs: number,
  values: ReplayValues,
): ReplayTraceMessage[] {
  const messages: ReplayTraceMessage[] = [
    {
      type: 'replayTrace',
      replayId,
      start: {
        stream: 'sub',
        width: 640,
        height: 360,
        model: 'yolo-demo',
        modelVersion: '1',
      },
    },
  ];
  for (let second = 0; second < MOCK_REPLAY_SECONDS; second += 1) {
    const records: TraceRecord[] = [];
    if (second < 10 || second >= 12) {
      for (let tenth = 0; tenth < 10; tenth += 1) {
        const index = second * 10 + tenth;
        records.push(...frameRecords(index, fromMs + index * FRAME_MS, values.minScore));
      }
    }
    // The gap's record sits at the last frame before it, its length in seconds.
    if (second === 9) {
      records.push({ atMs: fromMs + 9_900, stage: 'gap', code: 'no_footage', value: 2.1 });
    }
    messages.push({
      type: 'replayTrace',
      replayId,
      records,
      reachedMs: fromMs + (second + 1) * 1000,
    });
  }
  messages.push({
    type: 'replayTrace',
    replayId,
    end: { state: 'done', reason: '', fragmentsSkipped: 0 },
  });
  return messages;
}

/** A replay the mock started: what its socket plays. */
export interface MockReplay {
  replayId: string;
  cameraId: string;
  messages: ReplayTraceMessage[];
  cancelled: boolean;
  /** The socket played the last message or closed: its box is free again. */
  finish(): void;
}

/** Every mocked box's replays by id: the socket (mockLive.ts) finds its replay here. */
const replays = new Map<string, MockReplay>();
let counter = 0;

export function mockReplay(replayId: string): MockReplay | undefined {
  return replays.get(replayId);
}

export interface MockReplayEnv {
  now: number;
  cameraIds(): string[];
  mayPlayBack(cameraId: string): boolean;
  isAdmin(): boolean;
  userName(): string;
  globalValue(path: string): unknown;
  cameraValue(cameraId: string, path: string): unknown;
}

export type ReplayHandlers = {
  [Key in 'POST devices/{id}/replay' | 'DELETE devices/{id}/replay/{replayId}']: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({ kind: 'problem', problem: { type: 'about:blank', title, status, ...extra } }) as const;

export function createMockReplay(env: MockReplayEnv): { handlers: ReplayHandlers } {
  /** One replay at a time on this box. */
  let running: { replayId: string; user: string } | null = null;
  const number = (value: unknown, fallback: number) =>
    typeof value === 'number' ? value : fallback;
  const valuesOf = (cameraId: string): ReplayValues => {
    const value = (path: string) => env.cameraValue(cameraId, path) ?? env.globalValue(path);
    const labels = value('detection.labels');
    return {
      minScore: number(value('detection.min_score'), 0.5),
      minBoxHeight: number(value('detection.min_box_height'), 3),
      motionSensitivity: number(value('detection.motion_sensitivity'), 50),
      rateFps: number(value('detection.rate_fps'), 5),
      labels: Array.isArray(labels)
        ? labels.filter((one): one is string => typeof one === 'string')
        : [],
      keepWeak: value('detection.keep_weak') === true,
    };
  };

  return {
    handlers: {
      'POST devices/{id}/replay': (request, cameraId) => {
        if (!env.cameraIds().includes(cameraId) || !env.mayPlayBack(cameraId)) {
          return problem(404, 'The camera was not found', { type: PROBLEM_NOT_FOUND });
        }
        if (!env.isAdmin()) {
          return problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
        }
        const from = Date.parse(request.from);
        const to = Date.parse(request.to);
        if (!(from < to)) {
          return problem(422, 'Some fields are not valid', {
            type: PROBLEM_VALIDATION,
            errors: [{ path: 'to', message: 'The span ends after it starts.' }],
          });
        }
        const maxSeconds = number(env.globalValue('analysis.replay_max_seconds'), 120);
        if (to - from > maxSeconds * 1000) {
          return problem(422, 'The span is too long to replay', {
            type: PROBLEM_REPLAY_TOO_LONG,
            maxSeconds,
          });
        }
        if (running !== null && running.user !== env.userName()) {
          return problem(409, 'A replay runs already', {
            type: PROBLEM_REPLAY_BUSY,
            replayingUser: running.user,
          });
        }
        if (running !== null) {
          // The same user again (a reload, another tab, a panel closed while starting): their own
          // replay gives way, as the box's does.
          const mine = replays.get(running.replayId);
          if (mine) mine.cancelled = true;
          mine?.finish();
        }
        counter += 1;
        const replayId = `replay-${String(counter)}`;
        const settings = { ...valuesOf(cameraId), ...request.values };
        const tried = request.values !== undefined && Object.keys(request.values).length > 0;
        const named = env.globalValue('detection.model');
        const liveModel = typeof named === 'string' ? named : 'yolo26n';
        const model = request.model ?? liveModel;
        const detectionOn = env.cameraValue(cameraId, 'detection.enabled') === true;
        const notes = [
          ...(detectionOn ? [] : ['detection_off']),
          ...(request.stream === 'main_full' ? ['main_full_not_live'] : []),
          ...(tried ? ['values_tried'] : []),
          ...(model !== liveModel ? ['model_tried'] : []),
        ];
        replays.set(replayId, {
          replayId,
          cameraId,
          messages: mockReplayMessages(replayId, from, settings),
          cancelled: false,
          finish: () => {
            if (running?.replayId === replayId) running = null;
          },
        });
        running = { replayId, user: env.userName() };
        const started: ReplayStarted = {
          replayId,
          stream: request.stream === 'main_full' ? 'main_full' : 'sub',
          offsetMs: 120,
          notes,
          settings,
          model,
          liveModel,
        };
        return { kind: 'ok', status: 201, body: started };
      },

      'DELETE devices/{id}/replay/{replayId}': (_request, cameraId, query) => {
        if (!env.isAdmin()) {
          return problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
        }
        const replay = replays.get(query.get('replayId') ?? '');
        if (replay?.cameraId !== cameraId) {
          return problem(404, 'The replay was not found', { type: PROBLEM_NOT_FOUND });
        }
        replay.cancelled = true;
        replay.finish();
        return { kind: 'ok', status: 204, body: undefined };
      },
    },
  };
}
