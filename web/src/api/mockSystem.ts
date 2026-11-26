/*
 * The mock's System route: `GET system/metrics`. Kept apart from mock.ts as the phase mocks are.
 * All figures are made up and deterministic: a series point is a function of its key and its time
 * slot (no `Math.random`), so two asks for the same range give the same answer and a `since` ask
 * gives the tail of the whole one.
 *
 * What the mock gives, for tests and the gallery:
 * - 8 cameras. `gantry` drops frames (disk too slow), `yard` is detected but the detector skips 18%
 *   of its frames, `hallway` is not detected; `side-gate` is detected but the AI host has not
 *   reported its figures, and the media core has not reported `back-garden`'s streams (their
 *   cells read "Not measured yet");
 * - the verdicts are the sentences the server's `Verdicts` write for exactly that situation;
 * - the box is an 8-core mini PC with no GPU measured yet; it records h264 and h265, not av1;
 * - a series for every `SeriesKey`, sized like the server's tiers (1h: 5 s x 720; 6h and 24h: 1 min;
 *   7d: 5 min), a few slots null (a point not read);
 * - only a user with `ChangeSystemSettings` is answered; anyone else gets the forbidden problem.
 */
import {
  SYSTEM_ROUTES,
  type ApiRoutes,
  type CameraFigures,
  type CodecFigures,
  type MetricsRange,
  type MetricsSeries,
  type SystemMetrics,
} from './types';
import { forbidden, invalid, notFound, ok, type Answer } from './mockPhase1b';
import { aiLoadOf, aiLoadSeriesOf } from './mockAiLoad';

export type SystemHandlers = {
  [Key in (typeof SYSTEM_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface SystemEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** Whether the signed-in user holds `ChangeSystemSettings`. */
  mayChangeSystemSettings(): boolean;
  /** The version the demo runs, as `GET updates` says it (Settings, System, Updates); `0.0.0-dev` when absent. */
  version?(): string;
}

const SECOND = 1000;
const MINUTE = 60 * SECOND;
const DAY = 86_400_000;
const GIB = 1024 ** 3;

/** Each range's step and its point count, as the server's tiers have them. */
const RANGES: Readonly<Record<MetricsRange, { stepMs: number; count: number }>> = {
  '1h': { stepMs: 5 * SECOND, count: 720 },
  '6h': { stepMs: MINUTE, count: 360 },
  '24h': { stepMs: MINUTE, count: 1440 },
  '7d': { stepMs: 5 * MINUTE, count: 2016 },
};

interface MockCamera {
  id: string;
  name: string;
  mbps: number;
  fps: number;
  detecting: boolean;
  /** The share of its frames the detector skips, 0 to 100. */
  skipped: number;
  /** The share of its frames recording drops, 0 to 100. */
  dropped: number;
  /** How the AI host decodes its stream; left out while it has not said. */
  decodePath?: 'vaapi' | 'software';
  /** Detected, but the AI host has not reported its figures yet: they read "Not measured yet". */
  detectionUnread?: boolean;
  /** The media core has not reported its streams yet: In, Received, Written and Lost are null. */
  recordingUnread?: boolean;
}

const CAMERAS: readonly MockCamera[] = [
  {
    id: 'front-door',
    name: 'Front door',
    mbps: 4.2,
    fps: 15,
    detecting: true,
    skipped: 0,
    dropped: 0,
    decodePath: 'vaapi',
  },
  {
    id: 'yard',
    name: 'Yard',
    mbps: 5.1,
    fps: 15,
    detecting: true,
    skipped: 18,
    dropped: 0,
    decodePath: 'vaapi',
  },
  {
    id: 'gantry',
    name: 'Gantry',
    mbps: 3.6,
    fps: 12,
    detecting: true,
    skipped: 0,
    dropped: 6.5,
    decodePath: 'vaapi',
  },
  {
    id: 'dune',
    name: 'Dune',
    mbps: 4.8,
    fps: 15,
    detecting: true,
    skipped: 0,
    dropped: 0,
    decodePath: 'vaapi',
  },
  {
    id: 'back-garden',
    name: 'Back garden',
    mbps: 3.9,
    fps: 12,
    detecting: true,
    skipped: 0,
    dropped: 0,
    recordingUnread: true,
    decodePath: 'vaapi',
  },
  // The AI host has not said yet how it decodes this one.
  {
    id: 'side-gate',
    name: 'Side gate',
    mbps: 2.4,
    fps: 10,
    detecting: true,
    skipped: 0,
    dropped: 0,
    detectionUnread: true,
  },
  { id: 'hallway', name: 'Hallway', mbps: 1.8, fps: 10, detecting: false, skipped: 0, dropped: 0 },
  {
    id: 'porch',
    name: 'Porch',
    mbps: 3.1,
    fps: 15,
    detecting: true,
    skipped: 0,
    dropped: 0,
    decodePath: 'software',
  },
];

/** A figure's shape: its level, how far it swings, how fast, and its floor and ceiling. */
interface Shape {
  base: number;
  swing: number;
  /** Minutes in one swing. */
  period: number;
  min?: number;
  max?: number;
}

const BOX_SHAPES: Readonly<Record<string, Shape>> = {
  'cpu.recording': { base: 14, swing: 3, period: 47, min: 0 },
  'cpu.detection': { base: 22, swing: 6, period: 31, min: 0 },
  'cpu.other': { base: 6, swing: 2, period: 23, min: 0 },
  'cpu.iowait': { base: 4, swing: 3, period: 61, min: 0 },
  'load.1': { base: 2.4, swing: 0.8, period: 37, min: 0 },
  'mem.used': { base: 3.1 * GIB, swing: 0.2 * GIB, period: 180, min: 0 },
  'mem.cache': { base: 3.6 * GIB, swing: 0.3 * GIB, period: 240, min: 0 },
  'mem.swap': { base: 0.2 * GIB, swing: 0.03 * GIB, period: 300, min: 0 },
  'disk.write': { base: 28e6, swing: 6e6, period: 53, min: 0 },
  'disk.read': { base: 3e6, swing: 2e6, period: 29, min: 0 },
  'disk.ops': { base: 210, swing: 60, period: 41, min: 0 },
  'disk.busy': { base: 62, swing: 22, period: 43, min: 0, max: 100 },
  'disk.write_ms': { base: 6, swing: 4, period: 37, min: 0 },
  'net.in': { base: 26e6, swing: 3e6, period: 67, min: 0 },
  'net.out': { base: 1.5e6, swing: 8e5, period: 19, min: 0 },
  'net.packets': { base: 3400, swing: 400, period: 59, min: 0 },
  'net.errors': { base: 0.2, swing: 0.2, period: 71, min: 0 },
  'psi.cpu': { base: 6, swing: 4, period: 33, min: 0, max: 100 },
  'psi.io': { base: 24, swing: 12, period: 43, min: 0, max: 100 },
  'psi.memory': { base: 0.4, swing: 0.4, period: 89, min: 0, max: 100 },
  'detector.inference': { base: 38, swing: 5, period: 27, min: 0 },
  'detector.decode': { base: 9, swing: 2, period: 21, min: 0 },
  'detector.capacity': { base: 31, swing: 2, period: 97, min: 0 },
  'lost.skipped': { base: 8, swing: 6, period: 36, min: 0, max: 100 },
  'lost.dropped': { base: 3, swing: 3, period: 49, min: 0, max: 100 },
};

/** A hash of the text and the slot, as a number in [0, 1). */
function unit(key: string, slot: number): number {
  let hash = 2_166_136_261;
  for (let index = 0; index < key.length; index++) {
    hash = Math.imul(hash ^ key.charCodeAt(index), 16_777_619);
  }
  hash = Math.imul(hash ^ (slot % 4_294_967_296), 2_246_822_519);
  hash = Math.imul(hash ^ (hash >>> 15), 3_266_489_917);
  hash ^= hash >>> 13;
  return (hash >>> 0) / 4_294_967_296;
}

const round2 = (value: number) => Math.round(value * 100) / 100;

function pointOf(key: string, shape: Shape, slot: number): number | null {
  // About one slot in 61 is a point not read.
  if (unit(`${key}#gap`, slot) < 1 / 61) return null;
  const minutes = slot / MINUTE;
  const wave = Math.sin((minutes / shape.period) * 2 * Math.PI + unit(key, 0) * 6.28);
  const noise = (unit(key, slot) - 0.5) * 0.5;
  let value = shape.base + shape.swing * (wave + noise);
  if (shape.min !== undefined) value = Math.max(shape.min, value);
  if (shape.max !== undefined) value = Math.min(shape.max, value);
  return round2(value);
}

/** The shape of every figure the box keeps, by key: the box's and each camera's. */
function shapesOf(): [string, Shape][] {
  const all = Object.entries(BOX_SHAPES);
  for (const camera of CAMERAS) {
    const figure = (name: string, shape: Shape) => all.push([`cam.${camera.id}.${name}`, shape]);
    figure('in', { base: camera.mbps * 1e6, swing: camera.mbps * 2e5, period: 17, min: 0 });
    figure('received', { base: camera.fps, swing: 0.3, period: 13, min: 0 });
    figure('written', { base: camera.fps - camera.dropped / 10, swing: 0.3, period: 13, min: 0 });
    figure('dropped', { base: camera.dropped / 2, swing: camera.dropped / 2, period: 29, min: 0 });
    if (camera.detecting) {
      figure('decoded', { base: camera.fps, swing: 0.4, period: 11, min: 0 });
      figure('analysed', {
        base: camera.fps * (1 - camera.skipped / 100),
        swing: 0.4,
        period: 11,
        min: 0,
      });
      figure('skipped', {
        base: camera.skipped,
        swing: camera.skipped / 4,
        period: 31,
        min: 0,
        max: 100,
      });
    }
  }
  return all;
}

const SHAPES = shapesOf();

/** Every series of the range whose slots are after `since`; the last slot is the one `now` falls in. */
function seriesOf(now: number, range: MetricsRange, since: number | null): MetricsSeries[] {
  const { stepMs, count } = RANGES[range];
  const last = now - (((now % stepMs) + stepMs) % stepMs);
  const first = last - (count - 1) * stepMs;
  const from =
    since === null ? first : Math.max(first, Math.floor(since / stepMs) * stepMs + stepMs);
  if (from > last) return [];
  const slots = Array.from(
    { length: (last - from) / stepMs + 1 },
    (_, index) => from + index * stepMs,
  );
  return SHAPES.map(([key, shape]) => ({
    key,
    startUnixMs: from,
    stepMs,
    values: slots.map((slot) => pointOf(key, shape, slot)),
  }));
}

function figuresOf(camera: MockCamera): CameraFigures {
  // What the media core and the AI host report; null for a camera they have not reported yet.
  const read = !camera.recordingUnread;
  const analysed = camera.detecting && !camera.detectionUnread;
  const lost = read ? camera.dropped : null;
  const written = read ? round2(camera.fps - camera.dropped / 10) : null;
  const stream = (role: string, share: number) => ({
    role,
    inBitsPerSecond: read ? Math.round(camera.mbps * 1e6 * share) : null,
    receivedFps: read ? camera.fps : null,
    writtenFps: written,
    lostPercent: lost,
  });
  return {
    id: camera.id,
    name: camera.name,
    inBitsPerSecond: read ? Math.round(camera.mbps * 1e6) : null,
    receivedFps: read ? camera.fps : null,
    writtenFps: written,
    lostPercent: lost,
    lostCause: lost !== null && lost > 0 ? 'disk too slow' : null,
    decodedFps: analysed ? 5 : null,
    analysedFps: analysed ? round2(5 * (1 - camera.skipped / 100)) : null,
    detectMs: analysed ? 41 : null,
    decodeMs: analysed ? 9 : null,
    decodePath: analysed ? (camera.decodePath ?? null) : null,
    skippedPercent: analysed ? camera.skipped : null,
    detecting: camera.detecting,
    streams: [stream('main', 0.85), stream('sub', 0.15)],
    shadowEarlyTotal: analysed ? 41 : null,
    shadowRescuedTotal: analysed ? 12 : null,
    shadowEarlyPerMinute: analysed ? 0.5 : null,
    shadowRescuedPerMinute: analysed ? 0.2 : null,
  };
}

function metricsOf(
  now: number,
  range: MetricsRange,
  since: number | null,
  version = '0.0.0-dev',
): SystemMetrics {
  return {
    nowUnixMs: now,
    // The sentences the server's `Verdicts` write: one camera drops frames while the disk is stalled.
    recording: {
      state: 'problem',
      sentence: '1 camera dropped frames: disk too slow',
      evidence: 'Work waited for the disk 34% of the last 10 minutes.',
      cameraIds: ['gantry'],
    },
    detection: {
      state: 'warning',
      sentence: 'Detector is at capacity: 1 camera skips frames',
      evidence: 'Detection takes 41 ms a frame.',
      cameraIds: ['yard'],
    },
    hardware: {
      processor: 'Intel Core i3-N305',
      cores: 8,
      cpuLimit: null,
      memoryBytes: 8 * GIB,
      swapBytes: 2 * GIB,
      diskBytes: 1_000_204_886_016,
      daysKept: 6.4,
      linkBitsPerSecond: 1_000_000_000,
      upSinceUnixMs: now - 12 * DAY - 3 * 3_600_000,
      detectionDevice: 'openvino-cpu',
      gpuForDetectionUnused: null,
      gpuName: null,
      gpuBusy: null,
      gpuMemoryBytes: null,
      codecs: CODECS,
    },
    cameras: CAMERAS.map(figuresOf),
    series: seriesOf(now, range, since),
    version,
  };
}

const CODECS: CodecFigures[] = [
  { codec: 'h264', records: true, boxDecodes: 'hardware' },
  { codec: 'h265', records: true, boxDecodes: 'hardware' },
  { codec: 'av1', records: false, boxDecodes: 'software' },
];

export function createMockSystem(env: SystemEnv): { handlers: SystemHandlers } {
  const handlers: SystemHandlers = {
    'GET system/codecs': () => ok(200, { codecs: CODECS }),
    'GET system/metrics': (_request, _id, query) => {
      if (!env.mayChangeSystemSettings()) return forbidden();
      const range = query.get('range');
      if (range !== '1h' && range !== '6h' && range !== '24h' && range !== '7d') {
        return invalid('The request cannot be used as it is', [
          { path: 'range', message: 'Must be 1h, 6h, 24h or 7d.' },
        ]);
      }
      const text = query.get('since');
      const since = text === null ? null : Number(text);
      if (since !== null && !Number.isInteger(since)) {
        return invalid('The request cannot be used as it is', [
          { path: 'since', message: 'Must be a time in unix milliseconds.' },
        ]);
      }
      return ok(200, metricsOf(env.now, range, since, env.version?.()));
    },
    'GET system/ai-load': () => {
      if (!env.mayChangeSystemSettings()) return forbidden();
      return ok(200, aiLoadOf(env.now));
    },
    'GET system/ai-load/series': (_request, _id, query) => {
      if (!env.mayChangeSystemSettings()) return forbidden();
      const source = query.get('source') ?? '';
      const metric = query.get('metric');
      const series = aiLoadSeriesOf(env.now, source, null);
      if (series === null) return notFound('There is no such row of the AI load');
      const one = metric === null ? series : aiLoadSeriesOf(env.now, source, metric);
      if (one === null) {
        return invalid('The request cannot be used as it is', [
          { path: 'metric', message: "Must be one of the row's series." },
        ]);
      }
      return ok(200, { series: one });
    },
  };
  return { handlers };
}
