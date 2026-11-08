import { HardDrive, SearchX } from 'lucide-react';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import type { StorageHealth, StreamEstimate } from '../../api/types';
import { CellStack } from '../../components/CellStack';
import { Collapsible } from '../../components/Collapsible';
import { EmptyState } from '../../components/EmptyState';
import { SearchField } from '../../components/SearchField';
import { Table, type SortState, type TableColumn } from '../../components/Table';
import { UsageDot } from '../../components/UsageBar';
import { areaHref } from '../areas';
import { formatBytes } from '../dashboardFacts';
import { formatLastEvent } from '../format';
import { setPerCameraOpen, takeGoTo, usePerCameraOpen, openPerCameraAndGo } from './perCameraOpen';
import { formatHistory } from './retentionPreview';
import { useCameraOverrides } from './RetentionAutomatic';
import { cameraFootage, type CameraFootageRow } from './storageSegments';
import { useCameraNames } from './useCameraNames';
import styles from './settings.module.css';

/** The id of the section, for the line that goes to it. */
export const PER_CAMERA_ID = 'storage-per-camera';
export const PER_CAMERA_TITLE = 'Storage per camera';
/** Past this many cameras the section has a filter by name. */
export const PER_CAMERA_FILTER_FROM = 10;

/** What a deleted camera's footage does: it has no space of its own and goes first, only as much as space needs. */
export const DELETED_ESTIMATE = 'goes first for space';

const DAY_MS = 86_400_000;

const EVENTS_COLUMN_INFO =
  'The event footage the event mode keeps of this quality, and how far back it reaches. A dash: the mode keeps none of it.';

/**
 * Opens the section and goes to it: on this page it scrolls into view; elsewhere (the Storage
 * tab) the Retention page, which holds it, is opened and the section goes to itself there.
 */
export function goToPerCamera(): void {
  const here = document.getElementById(PER_CAMERA_ID);
  if (here) {
    setPerCameraOpen(true);
    scrollToSection(here);
    return;
  }
  openPerCameraAndGo();
  window.location.hash = `${areaHref('settings')}/storage/retention`;
}

/** Brings the section to the top of the view; a page without scrolling (a test's) leaves it be. */
function scrollToSection(section: HTMLElement | null): void {
  if (section !== null && 'scrollIntoView' in section) section.scrollIntoView({ block: 'start' });
}

/** The days since a start, from the time the table was drawn. */
function age(start: string | null | undefined, now: number): number | null {
  return typeof start === 'string' ? Math.max(0, now - Date.parse(start)) / DAY_MS : null;
}

/**
 * A quality's cell: its size and how long it lasts. Under the automatic retention that is the
 * recorder's estimate ("30.0 GB, ≈ 10 days", or estimating, not recording, goes first for space);
 * under fixed days, how far back the footage reaches. A dash for a stream it does not have.
 */
function qualityText(
  stream: StreamEstimate | undefined,
  options: { deleted: boolean; strategy: StorageHealth['strategy']; now: number },
): ReactNode {
  if (stream === undefined) return '–';
  const size = formatBytes(stream.usedBytes);
  if (options.deleted) return <CellStack value={size} detail={DELETED_ESTIMATE} />;
  if (stream.settled) return <CellStack value={size} detail="not recording" />;
  if (options.strategy === 'days') {
    const days = age(stream.oldest, options.now);
    return <CellStack value={size} detail={days === null ? null : `≈ ${formatHistory(days)}`} />;
  }
  return (
    <CellStack
      value={size}
      detail={
        stream.estimatedDays === null
          ? 'not estimated yet'
          : `≈ ${formatHistory(stream.estimatedDays)}`
      }
    />
  );
}

/**
 * The event footage a stream keeps under its mode and how far back it reaches:
 * "8.20 GB, ≈ 3.4 days"; a dash when the mode keeps none of the stream's.
 */
function eventText(stream: StreamEstimate | undefined, now: number): ReactNode {
  const kept = stream?.eventUsedBytes;
  if (typeof kept !== 'number') return '–';
  const days = age(stream?.eventOldest, now);
  return (
    <CellStack
      value={formatBytes(kept)}
      detail={days === null ? null : `≈ ${formatHistory(days)}`}
    />
  );
}

function oldestOf(row: CameraFootageRow): string | undefined {
  return [row.mainStream?.oldest, row.subStream?.oldest]
    .filter((at): at is string => typeof at === 'string')
    .sort()[0];
}

/** What each column sorts by: the name, a size, or the oldest footage's time. */
const SORT_VALUE: Record<string, (row: CameraFootageRow) => number | string> = {
  camera: (row) => row.name,
  high: (row) => (row.mainStream ? row.main : -1),
  low: (row) => (row.subStream ? row.sub : -1),
  'events-high': (row) => row.eventsHigh ?? -1,
  'events-low': (row) => row.eventsLow ?? -1,
  oldest: (row) => {
    const oldest = oldestOf(row);
    return oldest === undefined ? Number.POSITIVE_INFINITY : Date.parse(oldest);
  },
};

function sorted(rows: readonly CameraFootageRow[], sort: SortState): CameraFootageRow[] {
  const value = SORT_VALUE[sort.key] ?? SORT_VALUE.camera;
  const sign = sort.direction === 'ascending' ? 1 : -1;
  return rows.toSorted((a, b) => {
    // Deleted cameras come last, whatever the order.
    if (a.deleted !== b.deleted) return a.deleted ? 1 : -1;
    const x = value?.(a) ?? 0;
    const y = value?.(b) ?? 0;
    const order =
      typeof x === 'string' && typeof y === 'string'
        ? NAME_ORDER.compare(x, y)
        : Number(x) - Number(y);
    return order * sign || a.id.localeCompare(b.id);
  });
}

/** Names in the order a person reads them: "Camera 9" before "Camera 10". */
const NAME_ORDER = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

/**
 * "Storage per camera": one row per camera with its colour on the storage
 * bar, its high and low quality (size and how long it lasts), its event footage when some camera
 * keeps any, and its oldest footage. Collapsed by default, its open state remembered; sorted by
 * any column, with deleted cameras last; a filter by name past ten cameras. It is the whole list
 * the bar's popover leaves out, so it works for a hundred cameras where a hover cannot.
 */
export function StoragePerCamera({ storage, now: at }: { storage: StorageHealth; now?: number }) {
  const [open, setOpen] = usePerCameraOpen();
  const [drawn] = useState(() => Date.now());
  const now = at ?? drawn;
  const names = useCameraNames(open);
  const [sort, setSort] = useState<SortState>({ key: 'camera', direction: 'ascending' });
  const [filter, setFilter] = useState('');

  // Opened from another page's line: it goes to itself once drawn.
  useEffect(() => {
    if (takeGoTo()) scrollToSection(document.getElementById(PER_CAMERA_ID));
  }, []);

  const all = useMemo(() => cameraFootage(storage, names), [storage, names]);
  // A deleted camera has no settings left to have an override in; under fixed days no share applies.
  const ids = useMemo(
    () =>
      open && storage.strategy === 'space'
        ? all
            .filter((row) => !row.deleted)
            .map((row) => row.id)
            .sort()
        : [],
    [all, open, storage.strategy],
  );
  const { shares, splits } = useCameraOverrides(ids);
  const keepsEvents = storage.streams.some((stream) => typeof stream.eventUsedBytes === 'number');
  const needle = filter.trim().toLocaleLowerCase();
  const rows = useMemo(
    () =>
      sorted(
        needle === '' ? all : all.filter((row) => row.name.toLocaleLowerCase().includes(needle)),
        sort,
      ),
    [all, needle, sort],
  );

  const columns = useMemo<TableColumn<CameraFootageRow>[]>(() => {
    const quality = (row: CameraFootageRow, stream: StreamEstimate | undefined) =>
      qualityText(stream, { deleted: row.deleted, strategy: storage.strategy, now });
    return [
      {
        key: 'camera',
        header: 'Camera',
        sortable: true,
        minWidth: 120,
        render: (row) => (
          <span className={styles.perCameraName}>
            <UsageDot color={row.color} />
            <span className={styles.perCameraLabel}>{row.name}</span>
            {row.deleted && <span className={styles.ownTag}>deleted</span>}
            {(shares.has(row.id) || splits.has(row.id)) && (
              <span className={styles.ownTag}>own setting</span>
            )}
          </span>
        ),
      },
      {
        key: 'high',
        header: 'High quality',
        sortable: true,
        width: 140,
        render: (row) => quality(row, row.mainStream),
      },
      {
        key: 'low',
        header: 'Low quality',
        sortable: true,
        width: 140,
        render: (row) => quality(row, row.subStream),
      },
      ...(keepsEvents
        ? [
            {
              key: 'events-high',
              header: 'Events HQ',
              info: EVENTS_COLUMN_INFO,
              sortable: true,
              width: 130,
              render: (row: CameraFootageRow) => eventText(row.mainStream, now),
            },
            {
              key: 'events-low',
              header: 'Events LQ',
              info: EVENTS_COLUMN_INFO,
              sortable: true,
              width: 130,
              render: (row: CameraFootageRow) => eventText(row.subStream, now),
            },
          ]
        : []),
      {
        key: 'oldest',
        header: 'Oldest footage',
        sortable: true,
        width: 150,
        wrap: true,
        render: (row) => {
          const oldest = oldestOf(row);
          return oldest === undefined ? '–' : formatLastEvent(oldest, now);
        },
      },
    ];
  }, [keepsEvents, now, shares, splits, storage.strategy]);

  return (
    <Collapsible
      id={PER_CAMERA_ID}
      title={PER_CAMERA_TITLE}
      open={open}
      onOpenChange={setOpen}
      className={styles.perCamera}
    >
      <div className={styles.perCameraBody}>
        {all.length > PER_CAMERA_FILTER_FROM && (
          <SearchField
            label="Filter cameras"
            placeholder="Filter by name"
            className={styles.perCameraFilter}
            value={filter}
            onChange={(event) => {
              setFilter(event.target.value);
            }}
          />
        )}
        <Table
          label={PER_CAMERA_TITLE}
          columns={columns}
          rows={rows}
          rowKey={(row) => row.id}
          sort={sort}
          onSort={(key) => {
            setSort((was) =>
              was.key === key && was.direction === 'ascending'
                ? { key, direction: 'descending' }
                : { key, direction: 'ascending' },
            );
          }}
          empty={
            <EmptyState icon={needle === '' ? HardDrive : SearchX}>
              {needle === '' ? 'No footage yet' : 'No camera matches'}
            </EmptyState>
          }
        />
      </div>
    </Collapsible>
  );
}
