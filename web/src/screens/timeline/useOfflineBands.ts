import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { useEventStream } from '../logsData';
import { mergeGaps, type GapDetail } from './gapBands';
import { EVENT_DELAY_MS, keepNewer } from './useEventMarks';

/**
 * A stretch when Bullseye was down (`system`/`bullseye_offline`, on every camera's timeline and
 * the grid's) or a camera was disconnected (`system`/`camera_offline`, its own timeline only),
 * drawn as a gray band on the scale with its words once.
 */
export interface OfflineBand {
  id: string;
  startMs: number;
  endMs: number;
  label: string;
  kind: 'bullseye' | 'camera';
  /** What happened, in the past tense, for the gap's details: "Server restarted". */
  detail: string;
  /** A gap's list of what happened in it, oldest first (`mergeGaps`); absent before merging. */
  details?: readonly GapDetail[];
}

/**
 * Why Bullseye was down, in the band's words (the outage's `reason`) and in its details' past
 * tense ("Server restarting" or "Server updating", whichever the data can
 * tell). A clean stop that came back was a restart; one still open is "Server stopped".
 */
export const OFFLINE_REASON_LABELS: Readonly<Record<string, { label: string; detail: string }>> = {
  stopped: { label: 'Server restarting', detail: 'Server restarted' },
  updated: { label: 'Server updating', detail: 'Server updated' },
  lost_power: { label: 'Lost power', detail: 'Lost power' },
  stopped_unexpectedly: { label: 'Stopped unexpectedly', detail: 'Stopped unexpectedly' },
};
/** A clean stop that has not come back. */
export const SERVER_STOPPED_LABEL = 'Server stopped';
/** An outage whose reason is not known (an older event, or a reason this page has no words for). */
export const OFFLINE_UNKNOWN_LABEL = 'Bullseye offline';
export const CAMERA_OFFLINE_LABEL = 'Camera disconnected';

/** The words of an outage: its reason's, a stop still open's, or the unknown ones. */
function outageWords(reason: string | null | undefined, open: boolean) {
  if (reason === 'stopped' && open)
    return { label: SERVER_STOPPED_LABEL, detail: SERVER_STOPPED_LABEL };
  return (
    OFFLINE_REASON_LABELS[reason ?? ''] ?? {
      label: OFFLINE_UNKNOWN_LABEL,
      detail: OFFLINE_UNKNOWN_LABEL,
    }
  );
}

const LIMIT = 500;

const isOutage = (event: BoxEventModel) =>
  event.source === 'system' && event.kind === 'bullseye_offline' && event.cameraId === null;
const isDisconnect = (event: BoxEventModel, deviceId: string | null) =>
  deviceId !== null &&
  event.source === 'system' &&
  event.kind === 'camera_offline' &&
  event.cameraId === deviceId;

/** The band of an event; one still open runs to `openEndMs`. Null for an event of no band. */
export function bandOf(
  event: BoxEventModel,
  deviceId: string | null,
  openEndMs: number,
): OfflineBand | null {
  const outage = isOutage(event);
  if (!outage && !isDisconnect(event, deviceId)) return null;
  const startMs = Date.parse(event.start);
  const endMs = event.end === null ? Math.max(startMs, openEndMs) : Date.parse(event.end);
  if (!Number.isFinite(startMs) || !Number.isFinite(endMs) || endMs <= startMs) return null;
  const words = outage
    ? outageWords(event.reason, event.end === null)
    : { label: CAMERA_OFFLINE_LABEL, detail: CAMERA_OFFLINE_LABEL };
  return {
    id: event.id,
    startMs,
    endMs,
    label: words.label,
    kind: outage ? 'bullseye' : 'camera',
    detail: words.detail,
  };
}

/**
 * The bands with the footage inside them cut out: where there is footage the box was not down for
 * it. A band cut in parts keeps its words on its largest part only (the others have none), so that
 * they are drawn once; the parts' ids are the band's with `#1`, `#2` and so on after it.
 */
export function clipBands(
  bands: OfflineBand[],
  footage: { startMs: number; endMs: number }[],
): OfflineBand[] {
  const sorted = [...footage].sort((a, b) => a.startMs - b.startMs);
  const out: OfflineBand[] = [];
  for (const band of bands) {
    const parts: { startMs: number; endMs: number }[] = [];
    let from = band.startMs;
    for (const span of sorted) {
      if (span.endMs <= from || span.startMs >= band.endMs) continue;
      if (span.startMs > from) parts.push({ startMs: from, endMs: span.startMs });
      from = Math.max(from, span.endMs);
      if (from >= band.endMs) break;
    }
    if (from < band.endMs) parts.push({ startMs: from, endMs: band.endMs });
    if (parts.length === 1 && parts[0]?.startMs === band.startMs && parts[0].endMs === band.endMs) {
      out.push(band);
      continue;
    }
    let largest = 0;
    parts.forEach((part, index) => {
      const best = parts[largest];
      if (best !== undefined && part.endMs - part.startMs > best.endMs - best.startMs) {
        largest = index;
      }
    });
    parts.forEach((part, index) => {
      out.push({
        ...band,
        id: `${band.id}#${String(index + 1)}`,
        startMs: part.startMs,
        endMs: part.endMs,
        label: index === largest ? band.label : '',
      });
    });
  }
  return out;
}

/**
 * Where a band's words start along the scale (pixels from its now end): centred in the band's
 * visible part, so that they stay in the middle of the part on screen as the
 * view moves. A visible part shorter than the words has them at its start.
 */
export function labelTop(
  bandTopPx: number,
  bandBottomPx: number,
  viewTopPx: number,
  viewBottomPx: number,
  labelPx: number,
): number {
  const visibleTop = Math.min(Math.max(bandTopPx, viewTopPx), viewBottomPx);
  const visibleBottom = Math.max(Math.min(bandBottomPx, viewBottomPx), visibleTop);
  if (visibleBottom - visibleTop <= labelPx) return visibleTop;
  return (visibleTop + visibleBottom) / 2 - labelPx / 2;
}

interface Asked {
  deviceId: string | null;
  fromMs: number;
  toMs: number;
}

/** Whether an event lasts until `fromMs` or past it; one still open does. */
const reaches = (event: BoxEventModel, fromMs: number) =>
  event.end === null || !(Date.parse(event.end) < fromMs);

const covers = (asked: Asked | null, deviceId: string | null, fromMs: number, toMs: number) =>
  asked !== null && asked.deviceId === deviceId && asked.fromMs <= fromMs && asked.toMs >= toMs;

/**
 * The offline bands for the time the scale shows: Bullseye's outages, and with a camera that
 * camera's disconnects (`deviceId` null: the outages only, as on the grid). They are asked for as
 * the event marks are (once the view has rested, a span either side), but with no start bound:
 * the newest begun before the asked end, kept when they last into the asked span. The events
 * socket brings new and ended ones. An open one runs to `toMs`.
 */
export function useOfflineBands(
  deviceId: string | null,
  fromMs: number,
  toMs: number,
): OfflineBand[] {
  const api = useApi();
  const [held, setHeld] = useState<{
    deviceId: string | null;
    events: ReadonlyMap<string, BoxEventModel>;
  }>({ deviceId, events: new Map() });
  const asked = useRef<Asked | null>(null);
  const view = useRef({ fromMs, toMs });
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** Which ask is the latest: an answer of an earlier one is ignored. */
  const ticket = useRef(0);
  const [attempt, setAttempt] = useState(0);

  if (held.deviceId !== deviceId) setHeld({ deviceId, events: new Map() });

  useEffect(() => {
    view.current = { fromMs, toMs };
  });

  const run = useCallback(() => {
    const { fromMs: from, toMs: to } = view.current;
    if (covers(asked.current, deviceId, from, to)) return;
    const span = Math.max(1, to - from);
    const range: Asked = { deviceId, fromMs: from - span, toMs: to + span };
    asked.current = range;
    const mine = ++ticket.current;
    // No lower bound: an outage can have begun long before the view (a weekend's power cut seen
    // on Sunday). The newest ones begun before the view's end are asked for, and those that end
    // before it are let go. Outages are rare, so a page of them reaches far back.
    const stretch = { to: new Date(range.toMs).toISOString(), limit: LIMIT };
    void Promise.all([
      api.listEvents({ source: 'system', kind: 'bullseye_offline', ...stretch }),
      deviceId === null
        ? Promise.resolve([])
        : api.listEvents({
            source: 'system',
            kind: 'camera_offline',
            camera: deviceId,
            ...stretch,
          }),
    ]).then(
      ([outages, disconnects]) => {
        if (mine !== ticket.current) return;
        setHeld((last) => {
          if (last.deviceId !== deviceId) return last;
          const next = new Map<string, BoxEventModel>();
          for (const event of [...outages, ...disconnects]) {
            if (
              (isOutage(event) || isDisconnect(event, deviceId)) &&
              reaches(event, range.fromMs)
            ) {
              next.set(event.id, keepNewer(last.events.get(event.id), event));
            }
          }
          return { deviceId, events: next };
        });
      },
      () => {
        // Asked again with the next change of the view.
        if (mine === ticket.current) asked.current = null;
      },
    );
  }, [api, deviceId]);

  useEffect(() => {
    if (timer.current !== null) return;
    if (covers(asked.current, deviceId, fromMs, toMs)) return;
    timer.current = setTimeout(() => {
      timer.current = null;
      run();
    }, EVENT_DELAY_MS);
  }, [deviceId, fromMs, toMs, run, attempt]);

  // Another camera: what was asked for and what is waiting is dropped.
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = null;
      asked.current = null;
      ticket.current += 1;
    },
    [deviceId],
  );

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (!isOutage(event) && !isDisconnect(event, deviceId)) return;
      setHeld((last) => {
        if (last.deviceId !== deviceId) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        return { deviceId, events: next };
      });
    },
    [deviceId],
  );
  const onResync = useCallback(() => {
    asked.current = null;
    setAttempt((count) => count + 1);
  }, []);
  useEventStream(true, api.eventsSocketUrl(), onEvent, onResync);

  return useMemo(() => {
    if (held.deviceId !== deviceId) return [];
    const bands: OfflineBand[] = [];
    for (const event of held.events.values()) {
      const band = bandOf(event, deviceId, toMs);
      if (band !== null) bands.push(band);
    }
    // Bands that overlap are one gap with one label and its list of what happened.
    return mergeGaps(bands);
  }, [held, deviceId, toMs]);
}
