import { useEffect, useMemo, useState } from 'react';
import type { StorageHealth } from '../../api/types';
import { SegmentedControl } from '../../components/SegmentedControl';
import { UsageBar, UsageDot } from '../../components/UsageBar';
import { formatLastEvent } from '../format';
import { goToPerCamera, PER_CAMERA_TITLE } from './StoragePerCamera';
import {
  cameraFootage,
  oldestFootage,
  storageSegments,
  type CameraFootageRow,
  type StorageView,
} from './storageSegments';
import styles from './settings.module.css';
import { useCameraNames } from './useCameraNames';

const VIEW_KEY = 'bullseye.storage-view';

function readView(): StorageView {
  try {
    return window.localStorage.getItem(VIEW_KEY) === 'camera' ? 'camera' : 'quality';
  } catch {
    return 'quality';
  }
}

function rememberView(view: StorageView) {
  try {
    window.localStorage.setItem(VIEW_KEY, view);
  } catch {
    // Storage blocked: the choice lasts until the page is left.
  }
}

const VIEWS = [
  { value: 'quality', label: 'By quality' },
  { value: 'camera', label: 'By camera' },
];

/** A row of the popover's table: `--line-height-lg`. */
const HOVER_ROW_PX = 24;
/** The popover's title, header, last line and padding, in rows. */
const HOVER_FRAME_ROWS = 4;
/** The fewest cameras the popover shows, however short the screen. */
const HOVER_MIN_ROWS = 3;

/**
 * How many cameras the popover lists: as many as fit half the screen's height, so it stays a
 * quick look under (or over) the bar on any screen.
 */
export function hoverRowsFor(height: number): number {
  return Math.max(HOVER_MIN_ROWS, Math.floor(height / 2 / HOVER_ROW_PX) - HOVER_FRAME_ROWS);
}

function useScreenHeight(): number {
  const [height, setHeight] = useState(() => window.innerHeight);
  useEffect(() => {
    const onResize = () => {
      setHeight(window.innerHeight);
    };
    window.addEventListener('resize', onResize);
    return () => {
      window.removeEventListener('resize', onResize);
    };
  }, []);
  return height;
}

/**
 * The by-camera popover: a small table of the largest cameras, a colour
 * swatch and the camera, then HQ, LQ, and Events HQ and LQ when some camera keeps event footage;
 * past what fits, a last line to "Storage per camera", which holds them all. The figures are
 * read out with the bar's name, so the table is for the eye; the line is a real button.
 */
export function CameraHoverTable({
  rows,
  limit,
  events,
  format,
}: {
  rows: readonly CameraFootageRow[];
  limit: number;
  events: boolean;
  format: (bytes: number) => string;
}) {
  // One more row than fits is shown rather than a line that says "and 1 more".
  const shown = rows.length <= limit + 1 ? rows : rows.slice(0, limit);
  const rest = rows.length - shown.length;
  const size = (bytes: number | null) => (bytes === null ? '–' : format(bytes));
  return (
    <>
      <table className={styles.usageHoverTable} aria-hidden="true">
        <thead>
          <tr>
            <th className={styles.usageHoverName}>Camera</th>
            <th>HQ</th>
            <th>LQ</th>
            {events && (
              <>
                <th>Events HQ</th>
                <th>Events LQ</th>
              </>
            )}
          </tr>
        </thead>
        <tbody>
          {shown.map((row) => (
            <tr key={row.id}>
              <td className={styles.usageHoverName}>
                <span className={styles.usageHoverCamera}>
                  <UsageDot color={row.color} />
                  <span className={styles.usageHoverLabel}>{row.label}</span>
                </span>
              </td>
              <td>{row.mainStream ? format(row.main) : '–'}</td>
              <td>{row.subStream ? format(row.sub) : '–'}</td>
              {events && (
                <>
                  <td>{size(row.eventsHigh)}</td>
                  <td>{size(row.eventsLow)}</td>
                </>
              )}
            </tr>
          ))}
        </tbody>
      </table>
      {rest > 0 && (
        <button type="button" className={styles.usageHoverMore} onClick={goToPerCamera}>
          and {rest} more: see {PER_CAMERA_TITLE}
        </button>
      )}
    </>
  );
}

/**
 * The storage overview: one thin bar of the volume, coloured by quality or by camera (the choice
 * is remembered in this browser), a legend with each name and size, and the age of the oldest
 * recording. By camera its popover is a table of the largest cameras. The Retention page and the
 * Storage tab both draw it, so that they match.
 */
export function StorageOverview({
  storage,
  format,
  label = 'Recordings volume',
  detailed = false,
  marker,
}: {
  storage: StorageHealth;
  format: (bytes: number) => string;
  label?: string;
  /** The Storage tab's reading, with the space beyond the limit. */
  detailed?: boolean;
  marker?: { value: number; label: string };
}) {
  const [view, setView] = useState<StorageView>(readView);
  // The time the age is counted from: when the bar was drawn first.
  const [now] = useState(() => Date.now());
  const hasStreams = storage.streams.length > 0;
  const byCamera = hasStreams && view === 'camera';
  const names = useCameraNames(byCamera);
  const height = useScreenHeight();
  const oldest = oldestFootage(storage.streams);
  const cameras = useMemo(
    () => (byCamera ? cameraFootage(storage, names) : []),
    [byCamera, storage, names],
  );
  const events = storage.streams.some((stream) => typeof stream.eventUsedBytes === 'number');
  return (
    <div className={styles.overview}>
      {hasStreams && (
        <div className={styles.overviewHead}>
          <SegmentedControl
            label="Colour the storage bar"
            variant="track"
            options={VIEWS}
            value={view}
            onChange={(next) => {
              setView(next as StorageView);
              rememberView(next as StorageView);
            }}
          />
        </div>
      )}
      <UsageBar
        label={label}
        format={format}
        segments={storageSegments(storage, { view, names, format, detailed })}
        marker={marker}
        notes={
          (storage.lockedBytes ?? 0) > 0 && typeof storage.casesOnlyBytes === 'number'
            ? [{ key: 'cases-only', label: 'Cases only', value: storage.casesOnlyBytes }]
            : undefined
        }
        legendEnd={oldest ? `Oldest recording: ${formatLastEvent(oldest, now)}` : undefined}
        popover={
          byCamera ? (
            <CameraHoverTable
              rows={cameras}
              limit={hoverRowsFor(height)}
              events={events}
              format={format}
            />
          ) : undefined
        }
      />
    </div>
  );
}
