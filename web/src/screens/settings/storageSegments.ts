import type { StorageHealth, StreamEstimate } from '../../api/types';
import type { UsageSegment } from '../../components/UsageBar';

export type StorageView = 'quality' | 'camera';

/** The cameras named in the by-camera view before the rest are grouped as "Others". */
export const MAX_NAMED_CAMERAS = 6;
/** The number of `--color-camera-N` tokens: the colours cycle past it. */
export const CAMERA_COLORS = 8;

const HIGH = 'var(--color-quality-high)';
const LOW = 'var(--color-quality-low)';
const OTHER = 'var(--color-usage-other)';
const OTHERS = 'var(--color-usage-others)';

export interface SegmentOptions {
  view: StorageView;
  /** Camera names by id; an id without a name is shown as the id. */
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

/** The colour of a camera: by its place among all the cameras sorted by id, so it never changes with sizes. */
export function cameraColor(index: number): string {
  return `var(--color-camera-${(index % CAMERA_COLORS) + 1})`;
}

/**
 * The segments of the storage overview from what the media core reports. Footage is split by
 * quality (main stream is high, sub stream low) or by camera. The report does not separate event
 * footage from continuous footage, so no event segments are drawn.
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
        return { id, index, main, sub, bytes: main + sub };
      })
      .sort((a, b) => b.bytes - a.bytes || a.id.localeCompare(b.id));
    for (const camera of cameras.slice(0, MAX_NAMED_CAMERAS)) {
      footage.push({
        key: `camera-${camera.id}`,
        label: options.names.get(camera.id) ?? camera.id,
        value: camera.bytes,
        color: cameraColor(camera.index),
        detail: `High quality ${options.format(camera.main)}, low quality ${options.format(camera.sub)}`,
      });
    }
    const rest = cameras.slice(MAX_NAMED_CAMERAS);
    if (rest.length > 0) {
      const main = rest.reduce((n, camera) => n + camera.main, 0);
      const sub = rest.reduce((n, camera) => n + camera.sub, 0);
      footage.push({
        key: 'cameras-others',
        label: 'Others',
        value: main + sub,
        color: OTHERS,
        detail: `${rest.length} cameras. High quality ${options.format(main)}, low quality ${options.format(sub)}`,
      });
    }
  } else {
    footage.push(
      { key: 'high', label: 'High quality', value: high, color: HIGH },
      { key: 'low', label: 'Low quality', value: low, color: LOW },
    );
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
