import type { DeletedCamera, StorageHealth, StreamEstimate } from '../../api/types';
import type { UsagePart, UsageSegment } from '../../components/UsageBar';

export type StorageView = 'quality' | 'camera';

/** The cameras named in the by-camera view before the rest are grouped as "Others". */
export const MAX_NAMED_CAMERAS = 6;
/** The number of `--color-camera-N` tokens: the colours cycle past it. */
export const CAMERA_COLORS = 8;

const HIGH = 'var(--color-quality-high)';
const LOW = 'var(--color-quality-low)';
const HIGH_EVENT = 'var(--color-quality-high-event)';
const LOW_EVENT = 'var(--color-quality-low-event)';
const OTHER = 'var(--color-usage-other)';
const OTHERS = 'var(--color-usage-others)';

export interface SegmentOptions {
  view: StorageView;
  /**
   * Camera names by id; an id without a name is shown as the id. A deleted camera is named from the
   * report's `deletedCameras` instead.
   */
  names: ReadonlyMap<string, string>;
  format: (bytes: number) => string;
  /** The Storage tab's reading: the free space under the limit, and the space the limit keeps free. */
  detailed?: boolean;
}

function sum(streams: readonly StreamEstimate[], stream: 'main' | 'sub'): number {
  return streams
    .filter((entry) => entry.stream === stream)
    .reduce((total, entry) => total + entry.usedBytes, 0);
}

/**
 * The event footage the streams of one quality keep, or null when the mode of none
 * of them keeps any of it: then the views are drawn as without events.
 */
function eventSum(streams: readonly StreamEstimate[], stream: 'main' | 'sub'): number | null {
  const kept = streams.filter(
    (entry) => entry.stream === stream && typeof entry.eventUsedBytes === 'number',
  );
  return kept.length === 0
    ? null
    : kept.reduce((total, entry) => total + Math.max(0, entry.eventUsedBytes ?? 0), 0);
}

interface CameraFootage {
  main: number;
  sub: number;
  /** The event footage of each quality, null when the camera's mode keeps none of it. */
  eventsHigh: number | null;
  eventsLow: number | null;
}

/** A camera's (or the Others') bar: the plain segment, or its regular part and its event parts. */
function cameraSegment(
  base: Omit<UsageSegment, 'value' | 'detail'>,
  footage: CameraFootage,
  format: (bytes: number) => string,
  prefix = '',
): UsageSegment {
  const { main, sub, eventsHigh, eventsLow } = footage;
  const value = main + sub;
  const split = `High quality ${format(main)}, low quality ${format(sub)}`;
  if (eventsHigh === null && eventsLow === null) {
    return { ...base, value, detail: `${prefix}${split}` };
  }
  const events = (eventsHigh ?? 0) + (eventsLow ?? 0);
  const qualities = [
    eventsHigh !== null && ['HQ', eventsHigh],
    eventsLow !== null && ['LQ', eventsLow],
  ].filter((entry): entry is [string, number] => entry !== false);
  const sizes = qualities.map(([name, bytes]) => `${name} ${format(bytes)}`).join(', ');
  const parts: UsagePart[] = [{ key: 'regular', value: Math.max(0, value - events) }];
  if (eventsHigh !== null) parts.push({ key: 'events-high', value: eventsHigh, events: 'high' });
  if (eventsLow !== null) parts.push({ key: 'events-low', value: eventsLow, events: 'low' });
  return {
    ...base,
    value,
    parts,
    // One quality kept says which; both give each size.
    note:
      qualities.length === 1
        ? `events ${format(events)} (${qualities[0]?.[0] ?? ''})`
        : `events ${format(events)} (${sizes})`,
    detail: `${prefix}${split}. Events: ${sizes}`,
  };
}

/**
 * The name of a deleted camera whose footage is still there: the one it had when it was deleted, or
 * its id when that was not kept. Undefined for a camera that is not deleted.
 */
export function deletedName(id: string, deleted: readonly DeletedCamera[]): string | undefined {
  const found = deleted.find((camera) => camera.cameraId === id);
  return found && (found.name ?? id);
}

/** A camera's name for the storage bar: "Bakery", or "Bakery (deleted)" for a deleted one. */
export function cameraLabel(
  id: string,
  names: ReadonlyMap<string, string>,
  deleted: readonly DeletedCamera[],
): string {
  const gone = deletedName(id, deleted);
  return gone === undefined ? (names.get(id) ?? id) : `${gone} (deleted)`;
}

/** The colour of a camera: by its place among all the cameras sorted by id, so it never changes with sizes. */
export function cameraColor(index: number): string {
  return `var(--color-camera-${(index % CAMERA_COLORS) + 1})`;
}

/**
 * The segments of the storage overview from what the media core reports. Footage is split by
 * quality (main stream is high, sub stream low) or by camera. The event footage an event mode
 * keeps is its own group after its quality's, or a camera's event parts inside its
 * segment, striped in the same colour; with the mode off everywhere nothing of it is drawn.
 */
export function storageSegments(storage: StorageHealth, options: SegmentOptions): UsageSegment[] {
  const { streams } = storage;
  const total = storage.filesystemBytes ?? Math.max(storage.limitBytes, storage.usedBytes);
  const footage: UsageSegment[] = [];
  const high = sum(streams, 'main');
  const low = sum(streams, 'sub');

  if (streams.length === 0) {
    footage.push({
      key: 'recordings',
      label: 'Recordings',
      value: options.detailed ? Math.min(storage.usedBytes, total) : storage.usedBytes,
      color: 'var(--color-usage-recordings)',
    });
  } else if (options.view === 'camera') {
    const ids = [...new Set(streams.map((stream) => stream.cameraId))].sort();
    const cameras = ids
      .map((id, index) => {
        const own = streams.filter((stream) => stream.cameraId === id);
        const main = sum(own, 'main');
        const sub = sum(own, 'sub');
        return {
          id,
          index,
          main,
          sub,
          eventsHigh: eventSum(own, 'main'),
          eventsLow: eventSum(own, 'sub'),
          bytes: main + sub,
        };
      })
      .sort((a, b) => b.bytes - a.bytes || a.id.localeCompare(b.id));
    for (const camera of cameras.slice(0, MAX_NAMED_CAMERAS)) {
      footage.push(
        cameraSegment(
          {
            key: `camera-${camera.id}`,
            label: cameraLabel(camera.id, options.names, storage.deletedCameras),
            color: cameraColor(camera.index),
          },
          camera,
          options.format,
        ),
      );
    }
    const rest = cameras.slice(MAX_NAMED_CAMERAS);
    if (rest.length > 0) {
      const add = (a: number | null, b: number | null) =>
        a === null && b === null ? null : (a ?? 0) + (b ?? 0);
      footage.push(
        cameraSegment(
          { key: 'cameras-others', label: 'Others', color: OTHERS },
          {
            main: rest.reduce((n, camera) => n + camera.main, 0),
            sub: rest.reduce((n, camera) => n + camera.sub, 0),
            eventsHigh: rest.reduce<number | null>((n, camera) => add(n, camera.eventsHigh), null),
            eventsLow: rest.reduce<number | null>((n, camera) => add(n, camera.eventsLow), null),
          },
          options.format,
          `${rest.length} cameras. `,
        ),
      );
    }
  } else {
    const eventsHigh = eventSum(streams, 'main');
    const eventsLow = eventSum(streams, 'sub');
    footage.push({
      key: 'high',
      label: 'High quality',
      value: Math.max(0, high - (eventsHigh ?? 0)),
      color: HIGH,
    });
    if (eventsHigh !== null) {
      footage.push({
        key: 'high-events',
        label: 'High quality events',
        value: eventsHigh,
        color: HIGH_EVENT,
        events: 'high',
      });
    }
    footage.push({
      key: 'low',
      label: 'Low quality',
      value: Math.max(0, low - (eventsLow ?? 0)),
      color: LOW,
    });
    if (eventsLow !== null) {
      footage.push({
        key: 'low-events',
        label: 'Low quality events',
        value: eventsLow,
        color: LOW_EVENT,
        events: 'low',
      });
    }
  }

  // What the cameras' streams do not account for (the index, a stream no longer listed).
  const unaccounted = storage.usedBytes - high - low;
  if (streams.length > 0 && unaccounted > 0) {
    footage.push({ key: 'other', label: 'Other data', value: unaccounted, color: OTHER });
  }

  const free: UsageSegment = {
    key: 'free',
    label: options.detailed ? 'Free under the limit' : 'Free',
    value: Math.max(0, storage.limitBytes - storage.usedBytes),
    color: 'var(--color-usage-free)',
  };
  const beyond: UsageSegment[] =
    options.detailed && storage.filesystemBytes !== null
      ? [
          {
            key: 'beyond',
            label: 'Kept free by the limit',
            value: Math.max(
              0,
              storage.filesystemBytes - Math.max(storage.limitBytes, storage.usedBytes),
            ),
            color: 'var(--color-usage-beyond)',
            hatched: true,
          },
        ]
      : [];
  return [...footage, free, ...beyond];
}

/** The start of the oldest footage over all streams, or null when there is none. */
export function oldestFootage(streams: readonly StreamEstimate[]): string | null {
  const times = streams
    .map((stream) => stream.oldest)
    .filter((at): at is string => typeof at === 'string')
    .sort();
  return times[0] ?? null;
}
