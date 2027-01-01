import { HardDrive, SearchX } from 'lucide-react';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { getI18n, useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import { SETTING_DEFAULTS } from '../../api/settingDefaults';
import type {
  DeletedCameraFootage,
  SettingData,
  StorageHealth,
  StreamEstimate,
} from '../../api/types';
import { CellStack } from '../../components/CellStack';
import { Collapsible } from '../../components/Collapsible';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { EmptyState } from '../../components/EmptyState';
import { SearchField } from '../../components/SearchField';
import { Table, type SortState, type TableColumn } from '../../components/Table';
import { UsageDot } from '../../components/UsageBar';
import { navigate } from '../../navigation';
import { areaHref } from '../areas';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { formatOldest } from '../format';
import { EVENT_LOG_DAYS_PATH } from './EventLogCap';
import { setPerCameraOpen, takeGoTo, usePerCameraOpen, openPerCameraAndGo } from './perCameraOpen';
import { type CellKey } from './retentionGrid';
import { cameraNumbers, formatKept, type CellNumbers, type KeptNumbers } from './retentionNumbers';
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
/** The deleted camera row's action, the dialog's title verb and its confirm button. */
export const DELETE_FOOTAGE = 'Delete footage';

const NO_SHARES: ReadonlyMap<string, number> = new Map();
const NO_SPLITS: ReadonlyMap<string, string> = new Map();

const EVENTS_COLUMN_INFO =
  'The event footage kept apart in this quality: its size, then the age of the oldest of it and, where it differs, the age expected at its recording rate. A dash: none of it is kept apart.';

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
  navigate(`${areaHref('settings')}/storage/retention`);
}

/** Brings the section to the top of the view; a page without scrolling (a test's) leaves it be. */
function scrollToSection(section: HTMLElement | null): void {
  if (section !== null && 'scrollIntoView' in section) section.scrollIntoView({ block: 'start' });
}

/**
 * A quality's cell: its size, then its numbers as the camera's Retention rows say them: "5 of 100 d",
 * "100 d" at its limit, "up to 12 h" under a cap. A deleted camera's footage goes first for space; a stream that
 * stopped is not recording; a dash for a stream it does not have.
 */
function qualityText(
  stream: StreamEstimate | undefined,
  numbers: KeptNumbers | null,
  deleted: boolean,
): ReactNode {
  if (stream === undefined) return '–';
  const size = formatBytes(stream.usedBytes);
  if (deleted) return <CellStack value={size} detail={DELETED_ESTIMATE} />;
  if (stream.settled) return <CellStack value={size} detail="not recording" />;
  return <CellStack value={size} detail={numbers === null ? null : formatKept(numbers)} />;
}

/** The event footage a stream keeps apart: its size and numbers; a dash when none is kept apart. */
function eventText(stream: StreamEstimate | undefined, numbers: KeptNumbers | null): ReactNode {
  const kept = stream?.eventUsedBytes;
  // No event footage kept apart: none, as the table says nothing (not the dash of an unknown age).
  if (typeof kept !== 'number') return getI18n().t('retentionTimeline.none');
  return (
    <CellStack value={formatBytes(kept)} detail={numbers === null ? null : formatKept(numbers)} />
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
export function StoragePerCamera({
  storage,
  now: at,
  refresh = 0,
  eventLogDays,
}: {
  storage: StorageHealth;
  now?: number;
  /** Moves after each save of the page: the cameras' settings are read again. */
  refresh?: number;
  /** The event log's days as set (global only, so no camera's settings carry them); the built-in ones otherwise. */
  eventLogDays?: number | null;
}) {
  const [open, setOpen] = usePerCameraOpen();
  const [drawn] = useState(() => Date.now());
  const now = at ?? drawn;
  const names = useCameraNames(open);
  const [sort, setSort] = useState<SortState>({ key: 'camera', direction: 'ascending' });
  const [filter, setFilter] = useState('');
  const api = useApi();
  const { isAdmin } = usePermissions();
  const failures = useSaveFailures();
  // Deleted cameras whose footage was deleted here, all of it: their rows go before the figures are read again.
  const [cleared, setCleared] = useState<ReadonlySet<string>>(() => new Set());

  // Opened from another page's line: it goes to itself once drawn.
  useEffect(() => {
    if (takeGoTo()) scrollToSection(document.getElementById(PER_CAMERA_ID));
  }, []);

  const all = useMemo(
    () => cameraFootage(storage, names).filter((row) => !cleared.has(row.id)),
    [storage, names, cleared],
  );
  // Only an admin deletes footage, from the deleted camera's own row.
  const deletes = isAdmin && all.some((row) => row.deleted);
  const deleteFootage = (row: CameraFootageRow) =>
    api.deleteDeletedCameraFootage(row.id).then(
      (done) => {
        failures.succeed(row.id);
        if (done.leftBytes === 0) setCleared((was) => new Set([...was, row.id]));
      },
      (error: unknown) => {
        failures.fail(row.id, DELETE_FOOTAGE, describeError(error).title);
      },
    );
  // A deleted camera has no settings left to have an override in, nor numbers to work out.
  const ids = useMemo(
    () =>
      open
        ? all
            .filter((row) => !row.deleted)
            .map((row) => row.id)
            .sort()
        : [],
    [all, open],
  );
  const overrides = useCameraOverrides(ids, refresh);
  // Under fixed days no share applies: no camera has its own.
  const shares = storage.strategy === 'space' ? overrides.shares : NO_SHARES;
  const splits = storage.strategy === 'space' ? overrides.splits : NO_SPLITS;
  /** Each camera's numbers, from its own streams and settings, as its Retention panel works them out. */
  const numbers = useMemo(() => {
    const result = new Map<string, CellNumbers>();
    if (!overrides.answered) return result;
    for (const row of all) {
      if (row.deleted) continue;
      // A camera whose settings could not be read has no figures, as the global range leaves it out.
      const own = overrides.values.get(row.id);
      if (own === undefined) continue;
      const read = (path: string): SettingData | null =>
        own.has(path)
          ? (own.get(path) ?? null)
          : path === EVENT_LOG_DAYS_PATH && eventLogDays !== undefined
            ? eventLogDays
            : (SETTING_DEFAULTS[path] ?? null);
      const numbers = cameraNumbers({
        id: row.id,
        read,
        storage,
        streams: storage.streams,
        today: now,
      });
      if (numbers !== null) result.set(row.id, numbers);
    }
    return result;
  }, [all, overrides, storage, now, eventLogDays]);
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
    const of = (row: CameraFootageRow, key: CellKey) => numbers.get(row.id)?.[key] ?? null;
    return [
      {
        key: 'camera',
        header: 'Camera',
        sortable: true,
        minWidth: 120,
        // The name whole on its line; the tags and a deleted camera's action on one under it, so
        // the action is in the first column, never in a last one past the card's edge.
        render: (row) => {
          const own = shares.has(row.id) || splits.has(row.id);
          return (
            <span className={styles.perCameraCell}>
              <span className={styles.perCameraName}>
                <UsageDot color={row.color} />
                <span className={styles.perCameraLabel}>{row.name}</span>
              </span>
              {(row.deleted || own) && (
                <span className={styles.perCameraTags}>
                  {row.deleted && <span className={styles.ownTag}>deleted</span>}
                  {own && <span className={styles.ownTag}>own setting</span>}
                  {row.deleted && deletes && (
                    <DeleteFootageAction
                      row={row}
                      failure={failures.of(row.id)}
                      onConfirm={() => deleteFootage(row)}
                    />
                  )}
                </span>
              )}
            </span>
          );
        },
      },
      {
        key: 'high',
        header: 'HQ',
        sortable: true,
        width: 140,
        render: (row) => qualityText(row.mainStream, of(row, 'regularHigh'), row.deleted),
      },
      {
        key: 'low',
        header: 'LQ',
        sortable: true,
        width: 140,
        render: (row) => qualityText(row.subStream, of(row, 'regularLow'), row.deleted),
      },
      ...(keepsEvents
        ? [
            {
              key: 'events-high',
              header: 'Events HQ',
              info: EVENTS_COLUMN_INFO,
              sortable: true,
              width: 130,
              render: (row: CameraFootageRow) => eventText(row.mainStream, of(row, 'eventHigh')),
            },
            {
              key: 'events-low',
              header: 'Events LQ',
              info: EVENTS_COLUMN_INFO,
              sortable: true,
              width: 130,
              render: (row: CameraFootageRow) => eventText(row.subStream, of(row, 'eventLow')),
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
          return oldest === undefined ? '–' : formatOldest(oldest, now);
        },
      },
    ];
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the failures and the deletion are read as the cells draw
  }, [keepsEvents, now, shares, splits, numbers, deletes, failures.of]);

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
          // The name and a deleted camera's Delete footage stay in view while the figures scroll.
          stickyFirstColumn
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
        {failures.announcer}
      </div>
    </Collapsible>
  );
}

/**
 * "Delete footage" on a deleted camera's row: a destructive `ConfirmAction`
 * whose dialog names the camera and the size that goes, says it cannot be undone, and what open
 * cases keep. Its button stays busy until Bullseye answers; the dialog then closes, and a refusal
 * is marked on the link.
 */
function DeleteFootageAction({
  row,
  failure,
  onConfirm,
}: {
  row: CameraFootageRow;
  failure: SaveFailure | null;
  onConfirm: () => Promise<void>;
}) {
  const { t } = useTranslation('core');
  return (
    <ConfirmAction
      label={DELETE_FOOTAGE}
      name={t('deletedFootage.action', { name: row.name })}
      title={t('deletedFootage.title', { name: row.name })}
      confirmLabel={DELETE_FOOTAGE}
      destructive
      saveFailure={failure}
      onConfirm={onConfirm}
    >
      <FootageToDelete row={row} />
    </ConfirmAction>
  );
}

/**
 * The dialog's words: what goes, asked of Bullseye when it opens (the row's total until it
 * answers), and what the open cases that hold some of it keep.
 */
function FootageToDelete({ row }: { row: CameraFootageRow }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [asked, setAsked] = useState<DeletedCameraFootage | 'failed' | null>(null);
  useEffect(() => {
    let current = true;
    api.getDeletedCameraFootage(row.id).then(
      (answer) => {
        if (current) setAsked(answer);
      },
      () => {
        if (current) setAsked('failed');
      },
    );
    return () => {
      current = false;
    };
  }, [api, row.id]);
  const known = asked !== null && asked !== 'failed' ? asked : null;
  return (
    <div className={styles.confirmText}>
      <p>
        {t('deletedFootage.deletes', {
          size: formatBytes(known?.deletedBytes ?? row.total),
          name: row.name,
        })}
      </p>
      {asked === 'failed' && <p>{t('deletedFootage.casesStay')}</p>}
      {known !== null && (
        <p>
          {known.cases === 0
            ? t('deletedFootage.noCase')
            : t('deletedFootage.casesHold', {
                count: known.cases,
                size: formatBytes(known.keptBytes),
              })}
        </p>
      )}
    </div>
  );
}
