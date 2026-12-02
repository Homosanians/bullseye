import { useCallback, useMemo, useState } from 'react';
import type { BoxEventModel } from '../../api/types';
import { useLiveEventQuery } from '../../events/liveEvents';
import { mergeGaps, type GapDetail } from './gapBands';
import { keepNewer } from './useEventMarks';
import { useTimeBlocks } from './useTimeBlocks';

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
 * tense (the words "Server restarting" or "Server updating", whichever the data can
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

/** Whether an event lasts until `fromMs` or past it; one still open does. */
const reaches = (event: BoxEventModel, fromMs: number) =>
  event.end === null || !(Date.parse(event.end) < fromMs);

/**
 * The offline bands for the time the scale shows: Bullseye's outages, and with a camera that
 * camera's disconnects (`deviceId` null: the outages only, as on the grid). They are asked for in
 * the event marks' blocks of time (timeBlocks.ts), but with no start bound: for each block, the
 * newest begun before its end, kept when they last into it. The events socket brings new and
 * ended ones. An open one runs to `toMs`.
 */
export function useOfflineBands(
  deviceId: string | null,
  fromMs: number,
  toMs: number,
): OfflineBand[] {
  // Read through the shared live hook: it hears the events socket (`onEvent` and `onResync` below).
  const reader = useLiveEventQuery({
    enabled: true,
    onEvent: (event) => {
      onEvent(event);
    },
    onResync: () => {
      onResync();
    },
  });
  const [heard, setHeard] = useState<{
    deviceId: string | null;
    events: ReadonlyMap<string, BoxEventModel>;
  }>({ deviceId, events: new Map() });
  const [resync, setResync] = useState(0);

  if (heard.deviceId !== deviceId) setHeard({ deviceId, events: new Map() });

  const fetchBlock = useCallback(
    async (from: number, to: number): Promise<BoxEventModel[]> => {
      // No lower bound: an outage can have begun long before the block (a weekend's power cut
      // seen on Sunday). Outages are rare, so a page of them reaches far back.
      const stretch = { to: new Date(to).toISOString(), limit: LIMIT };
      const [outages, disconnects] = await Promise.all([
        reader.events({ source: 'system', kind: 'bullseye_offline', ...stretch }),
        deviceId === null
          ? Promise.resolve([])
          : reader.events({
              source: 'system',
              kind: 'camera_offline',
              camera: deviceId,
              ...stretch,
            }),
      ]);
      return [...outages, ...disconnects].filter(
        (event) => (isOutage(event) || isDisconnect(event, deviceId)) && reaches(event, from),
      );
    },
    [reader, deviceId],
  );
  const blocks = useTimeBlocks(
    `offline|${deviceId ?? '*'}`,
    true,
    fromMs,
    toMs,
    fetchBlock,
    resync,
  );

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (!isOutage(event) && !isDisconnect(event, deviceId)) return;
      setHeard((last) => {
        if (last.deviceId !== deviceId) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        return { deviceId, events: next };
      });
    },
    [deviceId],
  );
  const onResync = useCallback(() => {
    setResync(Date.now());
  }, []);

  return useMemo(() => {
    const events = new Map<string, BoxEventModel>();
    for (const block of blocks.held) {
      for (const event of block.value) events.set(event.id, keepNewer(events.get(event.id), event));
    }
    if (heard.deviceId === deviceId) {
      for (const event of heard.events.values()) {
        events.set(event.id, keepNewer(events.get(event.id), event));
      }
    }
    const bands: OfflineBand[] = [];
    for (const event of events.values()) {
      const band = bandOf(event, deviceId, toMs);
      if (band !== null) bands.push(band);
    }
    // Bands that overlap are one gap with one label and its list of what happened.
    return mergeGaps(bands);
  }, [blocks.held, heard, deviceId, toMs]);
}
