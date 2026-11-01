import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { MetricsRange, MetricsSeries, SystemMetrics } from '../../api/types';

/** The page asks for newer points this often: the server samples every 5 s. */
export const POLL_MS = 5_000;

/** How far back each range looks. */
export const RANGE_MS: Readonly<Record<MetricsRange, number>> = {
  '1h': 3_600_000,
  '6h': 6 * 3_600_000,
  '24h': 24 * 3_600_000,
  '7d': 7 * 24 * 3_600_000,
};

function endOf(series: MetricsSeries): number {
  return series.startUnixMs + (series.values.length - 1) * series.stepMs;
}

/** The latest time any series reaches; null when there is no point at all. */
export function newestPoint(list: readonly MetricsSeries[]): number | null {
  let newest: number | null = null;
  for (const series of list) {
    if (series.values.length === 0) continue;
    const end = endOf(series);
    if (newest === null || end > newest) newest = end;
  }
  return newest;
}

/**
 * What to ask after: one step before the newest point held, so a key that lagged a slot behind the
 * others gets that slot next time (a value asked again replaces the one held).
 */
export function sinceOf(list: readonly MetricsSeries[]): number | undefined {
  const newest = newestPoint(list);
  if (newest === null) return undefined;
  const step = list.find((s) => s.values.length > 0 && endOf(s) === newest)?.stepMs ?? 0;
  return newest - step;
}

/** One series with the newer points laid in by time: a slot between is null, a newer value wins. */
function joinOne(old: MetricsSeries, newer: MetricsSeries): MetricsSeries {
  if (old.stepMs !== newer.stepMs || old.values.length === 0) return newer;
  if (newer.values.length === 0) return old;
  const step = old.stepMs;
  // Points it already holds, with the same values: the same series, so nothing draws again.
  const inside = Math.round((newer.startUnixMs - old.startUnixMs) / step);
  if (
    inside >= 0 &&
    endOf(newer) <= endOf(old) &&
    newer.values.every((value, i) => old.values[inside + i] === value)
  ) {
    return old;
  }
  const start = Math.min(old.startUnixMs, newer.startUnixMs);
  const end = Math.max(endOf(old), endOf(newer));
  const values: (number | null)[] = Array.from(
    { length: Math.round((end - start) / step) + 1 },
    () => null,
  );
  const lay = (series: MetricsSeries) => {
    const offset = Math.round((series.startUnixMs - start) / step);
    series.values.forEach((value, i) => {
      values[offset + i] = value;
    });
  };
  lay(old);
  lay(newer);
  return { key: old.key, startUnixMs: start, stepMs: step, values };
}

/** Drops the points older than the range, counted back from `newest`. */
function trim(series: MetricsSeries, newest: number, rangeMs: number): MetricsSeries {
  const first = newest - rangeMs;
  const drop = Math.max(
    0,
    Math.min(series.values.length, Math.floor((first - series.startUnixMs) / series.stepMs) + 1),
  );
  if (drop === 0) return series;
  return {
    ...series,
    startUnixMs: series.startUnixMs + drop * series.stepMs,
    values: series.values.slice(drop),
  };
}

/**
 * The series after a `since` answer: each key's newer points joined to the ones it had by time,
 * a key the answer leaves out kept as it was, and every series trimmed to the range. When the
 * answer changes no point (none, or only the ones held with the same values), the previous array
 * itself comes back, so nothing draws again.
 */
export function mergeSeries(
  previous: MetricsSeries[],
  newer: readonly MetricsSeries[],
  rangeMs: number,
): MetricsSeries[] {
  if (newer.every((series) => series.values.length === 0)) return previous;
  const byKey = new Map(previous.map((series) => [series.key, series]));
  for (const series of newer) {
    const old = byKey.get(series.key);
    byKey.set(series.key, old ? joinOne(old, series) : series);
  }
  const all = [...byKey.values()];
  const newest = newestPoint(all);
  const trimmed = newest === null ? all : all.map((series) => trim(series, newest, rangeMs));
  // Every key as it was: the previous array itself.
  const same =
    trimmed.length === previous.length && trimmed.every((series, i) => series === previous[i]);
  return same ? previous : trimmed;
}

/** Whether two answers say the same apart from their series and the clock. */
function sameFigures(a: SystemMetrics, b: SystemMetrics): boolean {
  const figures = (m: SystemMetrics) =>
    JSON.stringify([m.recording, m.detection, m.hardware, m.cameras]);
  return figures(a) === figures(b);
}

export interface SystemMetricsState {
  /** The last answer, its series grown by every newer one; null until the first arrives. */
  data: SystemMetrics | null;
  /** The last ask's failure; the data stays as it was. Null once an ask succeeds again. */
  error: unknown;
}

/**
 * The System page's figures for a range: the whole range first, then every 5 s only the points
 * after the newest one held, joined in by time and trimmed to the range. A new range starts over.
 * While the tab is hidden it does not ask; on coming back it asks at once. A failed ask keeps the
 * last data and reports the error.
 */
export function useSystemMetrics(range: MetricsRange): SystemMetricsState {
  const api = useApi();
  // A new range's first answer replaces the old range's data; until it comes the old stays, so
  // the page does not jump.
  const [state, setState] = useState<SystemMetricsState>({ data: null, error: null });

  useEffect(() => {
    // An object, so the closures below read its latest value.
    const run = { cancelled: false };
    const stopped = () => run.cancelled;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let held: SystemMetrics | null = null;
    let busy = false;
    // What the page was last given: an answer that changes nothing is not given again.
    let given: SystemMetricsState = { data: null, error: null };
    const give = (next: SystemMetricsState) => {
      if (next.data === given.data && next.error === given.error) return;
      given = next;
      setState(next);
    };

    const schedule = () => {
      clearTimeout(timer);
      if (document.visibilityState === 'hidden') return;
      timer = setTimeout(() => void ask(), POLL_MS);
    };

    async function ask() {
      if (busy || stopped()) return;
      busy = true;
      const since = held ? sinceOf(held.series) : undefined;
      try {
        const answer = await api.getSystemMetrics(range, since);
        if (stopped()) return;
        if (held === null) held = answer;
        else {
          const series = mergeSeries(held.series, answer.series, RANGE_MS[range]);
          // Nothing new: the same objects stay, and the page does not draw again.
          if (series !== held.series || !sameFigures(held, answer)) held = { ...answer, series };
        }
        give({ data: held, error: null });
      } catch (error) {
        if (stopped()) return;
        give({ data: held, error });
      } finally {
        busy = false;
        if (!stopped()) schedule();
      }
    }

    const onVisibility = () => {
      if (document.visibilityState === 'hidden') clearTimeout(timer);
      else void ask();
    };

    void ask();
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      run.cancelled = true;
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [api, range]);

  return state;
}
