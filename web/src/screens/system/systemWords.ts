import type { MetricsSeries } from '../../api/types';

/** Unknown or not yet measured: never 0 (spec, "Words on screen"). */
export const NOT_MEASURED = 'Not measured yet';

const GIB = 1024 ** 3;
const oneDecimal = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
const threeDigits = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 3 });
const whole = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });

/** Up to three significant digits: "8.1", "28", "3400". */
export function figure(value: number): string {
  return threeDigits.format(value);
}

/** "6.5%", "0%". */
export function percent(value: number): string {
  return `${oneDecimal.format(value)}%`;
}

/** "8.1 Mb/s", "1 Gb/s", "900 kb/s". */
export function bitsPerSecond(value: number): string {
  if (value >= 1e9) return `${figure(value / 1e9)} Gb/s`;
  if (value >= 1e6) return `${figure(value / 1e6)} Mb/s`;
  return `${figure(value / 1e3)} kb/s`;
}

/** Memory and disk sizes: "3.1 GB", "1 TB", "310 MB". */
export function bytes(value: number): string {
  if (value >= 1024 * GIB) return `${figure(value / (1024 * GIB))} TB`;
  if (value >= GIB) return `${figure(value / GIB)} GB`;
  return `${figure(value / 1024 ** 2)} MB`;
}

/** "15 fps". */
export function fps(value: number): string {
  return `${figure(value)} fps`;
}

/** "41 ms". */
export function ms(value: number): string {
  return `${whole.format(value)} ms`;
}

/** "12 days", "1 day", "5 hours". */
export function duration(msLong: number): string {
  const days = Math.floor(msLong / 86_400_000);
  if (days >= 1) return days === 1 ? '1 day' : `${String(days)} days`;
  const hours = Math.floor(msLong / 3_600_000);
  if (hours >= 1) return hours === 1 ? '1 hour' : `${String(hours)} hours`;
  const minutes = Math.max(1, Math.floor(msLong / 60_000));
  return minutes === 1 ? '1 minute' : `${String(minutes)} minutes`;
}

/** "1 camera", "3 cameras". */
export function cameras(count: number): string {
  return count === 1 ? '1 camera' : `${String(count)} cameras`;
}

/** A figure written by `format`, or "Not measured yet" when there is none. */
export function orNotMeasured(value: number | null | undefined, format: (v: number) => string) {
  return value === null || value === undefined || !Number.isFinite(value)
    ? NOT_MEASURED
    : format(value);
}

/** The series by key. */
export function byKey(list: readonly MetricsSeries[]): Map<string, MetricsSeries> {
  return new Map(list.map((series) => [series.key, series]));
}

/**
 * A series' current figure: its newest measured value among its last three points (one point
 * not read does not blank a header); null when none of them was measured.
 */
export function latest(series: MetricsSeries | undefined): number | null {
  if (!series) return null;
  for (let i = series.values.length - 1; i >= Math.max(0, series.values.length - 3); i--) {
    const value = series.values[i];
    if (value !== null && value !== undefined && Number.isFinite(value)) return value;
  }
  return null;
}

/** Series laid on one time axis for one chart. */
export interface Aligned {
  startMs: number;
  stepMs: number;
  /** In the order asked for; a key the answer lacks is all null. */
  values: (number | null)[][];
}

/**
 * The series of one chart on one time axis: each has its own start and length, so each is padded
 * with nulls to the span of them all. A missing series is nulls all along; `scale` divides
 * every value (bytes to GB).
 */
export function align(
  list: readonly (MetricsSeries | undefined)[],
  scale: readonly number[] = [],
): Aligned {
  const present = list.filter((s): s is MetricsSeries => s !== undefined && s.values.length > 0);
  const first = present[0];
  if (!first) return { startMs: 0, stepMs: 1, values: list.map(() => []) };
  const stepMs = first.stepMs;
  const startMs = Math.min(...present.map((s) => s.startUnixMs));
  const endMs = Math.max(...present.map((s) => s.startUnixMs + (s.values.length - 1) * s.stepMs));
  const count = Math.round((endMs - startMs) / stepMs) + 1;
  const values = list.map((series, k) => {
    const out: (number | null)[] = Array.from({ length: count }, () => null);
    if (!series || series.stepMs !== stepMs) return out;
    const divide = scale[k] ?? 1;
    const offset = Math.round((series.startUnixMs - startMs) / stepMs);
    series.values.forEach((value, i) => {
      const at = offset + i;
      if (at >= 0 && at < count) out[at] = value === null ? null : value / divide;
    });
    return out;
  });
  return { startMs, stepMs, values };
}

/** At most `cells` readings for a pressure strip: each the worst of its stretch (pressure folds to its max). */
export function worstOf(values: readonly (number | null)[], cells: number): (number | null)[] {
  if (values.length <= cells) return [...values];
  const out: (number | null)[] = [];
  for (let c = 0; c < cells; c++) {
    const from = Math.floor((c * values.length) / cells);
    const to = Math.floor(((c + 1) * values.length) / cells);
    let worst: number | null = null;
    for (let i = from; i < to; i++) {
      const value = values[i];
      if (value !== null && value !== undefined && (worst === null || value > worst)) worst = value;
    }
    out.push(worst);
  }
  return out;
}

const DEVICE_WORDS: Readonly<Record<string, string>> = {
  'openvino-cpu': 'CPU, OpenVINO',
  'openvino-gpu': 'GPU, OpenVINO',
  cpu: 'CPU',
  gpu: 'GPU',
};

/** The detection device in words: "CPU, OpenVINO". */
export function deviceWords(device: string): string {
  return DEVICE_WORDS[device] ?? device;
}

const DECODE_WORDS: Readonly<Record<string, string>> = {
  vaapi: 'hardware (VA-API)',
  software: 'software',
};

/** The decode paths in the order they are told: hardware first. */
const DECODE_ORDER: readonly string[] = ['vaapi', 'software'];

/** A decoding path in words that read inside a sentence: "hardware (VA-API)". */
export function decodeWords(path: string): string {
  return DECODE_WORDS[path] ?? path;
}

/**
 * The cameras on each decode path, hardware first: "Hardware (VA-API) on 6 cameras, software on
 * 2"; "Not measured yet" while no camera reports a path.
 */
export function decodingSummary(paths: readonly (string | null)[]): string {
  const counts = new Map<string, number>();
  for (const path of paths) if (path !== null) counts.set(path, (counts.get(path) ?? 0) + 1);
  if (counts.size === 0) return NOT_MEASURED;
  const rank = (path: string) => {
    const at = DECODE_ORDER.indexOf(path);
    return at === -1 ? DECODE_ORDER.length : at;
  };
  const text = [...counts]
    .sort(([a], [b]) => rank(a) - rank(b))
    .map(([path, count], index) =>
      index === 0
        ? `${decodeWords(path)} on ${String(count)} ${count === 1 ? 'camera' : 'cameras'}`
        : `${decodeWords(path)} on ${String(count)}`,
    )
    .join(', ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

const CODEC_WORDS: Readonly<Record<string, string>> = { h264: 'H.264', h265: 'H.265', av1: 'AV1' };

export function codecWords(codec: string): string {
  return CODEC_WORDS[codec] ?? codec.toUpperCase();
}

/** `hardware` / `software` as a table word. */
export function decodesWords(value: string | null): string {
  if (value === 'hardware') return 'Hardware';
  if (value === 'software') return 'Software';
  return value ?? NOT_MEASURED;
}
