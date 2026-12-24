import { useEffect, useLayoutEffect, useMemo, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import type { FeedRow, FeedShow } from '../api/types';
import { Button } from '../components/Button';
import { LoadFailure } from '../components/LoadFailure';
import { cx } from '../components/cx';
import { EmptyState } from '../components/EmptyState';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { KindGlyphSlot } from '../events/EventGlyph';
import { kindLook } from '../events/eventKinds';
import { playFromMs } from '../events/playFrom';
import { StillImage } from '../search/StillImage';
import { growHandlers, hoverGrowth } from '../search/hoverGrowth';
import { useHoverPreview } from '../search/useHoverPreview';
import { useEventStill } from '../search/useStill';
import { dayHeading } from '../screens/search/EventResults';
import { type CameraNaming, nameOf, namesEach } from '../screens/timeline/cameraNaming';
import type { ZoneClock } from '../screens/zoneClock';
import { ModuleRead, useReadOwner } from '../modules/ModuleSearchFilters';
import { durationWords, foldReads, rowEvent, sameWords } from './feedRows';
import styles from './feed.module.css';

/** About a screen of rows stands in for the first page while it is on its way. */
const SKELETON_ROWS = 8;

/** The day played, or picked in the calendar: the list scrolls to it; `seq` tells one pick from the next. */
export interface ListDay {
  fromMs: number;
  toMs: number;
  seq: number;
}

/** What the list calls its rows, by what it lists: a list named "Detections" holds only detections. */
const NOUN: Record<FeedShow, { many: string; none: string }> = {
  alerts: { many: 'alerts', none: 'No alerts' },
  detections: { many: 'detections', none: 'No detections' },
  all: { many: 'events', none: 'No events' },
};

export interface FeedListProps {
  show: FeedShow;
  /** The rows read so far, in the server's order (critical alerts first, then the newest). */
  rows: readonly FeedRow[];
  /** The one camera's name, or on the grid each row's own: each row then says its camera. */
  cameraName: CameraNaming;
  clock: ZoneClock;
  /** The camera's effective pre-roll (ms). */
  leadInMs: number;
  /** Plays from a moment: the row's start less the pre-roll. */
  onPlay: (timeMs: number, row: FeedRow) => void;
  loading: boolean;
  done: boolean;
  failed: boolean;
  /** Why the last page failed: a box that is away is the connection state, not this list's words. */
  error?: unknown;
  onMore: () => void;
  /** Newer rows above to read (a list on a past day): read when the top of the list comes into view. */
  onNewer?: () => void;
  newerLoading?: boolean;
  /** Rows read above keep the rows in view where they are (a list on a past day). */
  keepPlace?: boolean;
  now: number;
  /** The day played or picked in the calendar, which the list scrolls to; null live. */
  day: ListDay | null;
  /** The empty list's line, naming the filter or the camera ("Nothing from Dune yet"). */
  emptyWords?: string;
  /** The empty list's one way on: "Show all events". Left out on All events. */
  onShowAll?: () => void;
}

type Group =
  | { kind: 'rows'; key: string; label: string; rows: FeedRow[] }
  | { kind: 'empty'; key: string; words: string };

/**
 * The rows of the feed, newest first under a label for each day; on Alerts the
 * critical ones come first under "Critical". Each row is its picture (with its time), its kind's glyph
 * and name, an alert's rule (and "Critical" in words), its camera on the grid, and how long it
 * lasted. A press plays it from its start less the pre-roll. An alert's "⋯" says why it is here,
 * mutes its rule for an hour and, for an administrator, opens the rule in the editor. The end of the list in view reads the next page.
 */
export function FeedList({
  show,
  rows,
  cameraName,
  clock,
  leadInMs,
  onPlay,
  loading,
  done,
  failed,
  error = null,
  onMore,
  onNewer,
  newerLoading = false,
  keepPlace = false,
  now,
  day,
  emptyWords,
  onShowAll,
}: FeedListProps) {
  const { t } = useTranslation('core');
  const list = useRef<HTMLDivElement>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const topSentinel = useRef<HTMLDivElement>(null);
  const owns = useReadOwner();
  // A module's read event folds into its track's card: a track never shows twice.
  const shown = useMemo(() => foldReads(rows, owns), [rows, owns]);
  const count = shown.length;
  const zone = clock.timeZone;
  const noun = NOUN[show];
  const oldestMs = useMemo(
    () => rows.reduce((oldest, row) => Math.min(oldest, Date.parse(row.start)), Infinity),
    [rows],
  );
  const pickedKey = day === null ? null : clock.dateValue(day.fromMs);
  // A row of the day, or one before it, is read: its label (or its empty line) has its place.
  const reached = day !== null && (done || failed || oldestMs < day.toMs);

  const groups = useMemo(() => {
    const out: Group[] = [];
    const critical = shown.filter((row) => row.urgency === 'critical');
    if (critical.length > 0)
      out.push({ kind: 'rows', key: 'critical', label: 'Critical', rows: critical });
    // Each day once, newest first, wherever its rows are in the list (as Search's `daysOf`).
    const byDay = new Map<string, { kind: 'rows'; key: string; label: string; rows: FeedRow[] }>();
    for (const row of shown) {
      if (row.urgency === 'critical') continue;
      const start = Date.parse(row.start);
      const key = clock.dateValue(start);
      const group = byDay.get(key);
      if (group) group.rows.push(row);
      else byDay.set(key, { kind: 'rows', key, label: dayHeading(start, now, zone), rows: [row] });
    }
    out.push(...[...byDay.values()].sort((a, b) => b.key.localeCompare(a.key)));
    if (day !== null && pickedKey !== null && reached && count > 0) {
      if (!out.some((group) => group.key === pickedKey)) {
        const at = out.findIndex((group) => group.key !== 'critical' && group.key < pickedKey);
        const label = dayHeading(day.fromMs, now, zone);
        const words =
          label === 'Today' || label === 'Yesterday'
            ? `${noun.none} ${label.toLowerCase()}`
            : `${noun.none} on ${label}`;
        const empty: Group = { kind: 'empty', key: pickedKey, words };
        if (at === -1) out.push(empty);
        else out.splice(at, 0, empty);
      }
    }
    return out;
  }, [shown, clock, now, zone, day, pickedKey, reached, count, noun.none]);

  // The next page loads when the end of the list is within a panel's height of view.
  useEffect(() => {
    const root = list.current;
    const end = sentinel.current;
    if (root === null || end === null || loading || done || failed) return;
    if (typeof IntersectionObserver === 'undefined') return;
    const watcher = new IntersectionObserver(
      (entries) => {
        if (entries.some((entry) => entry.isIntersecting)) onMore();
      },
      { root, rootMargin: '0px 0px 100% 0px' },
    );
    watcher.observe(end);
    return () => {
      watcher.disconnect();
    };
  }, [loading, done, failed, onMore, count]);

  // The newer rows load when the top of the list is within a panel's height of view.
  useEffect(() => {
    const root = list.current;
    const head = topSentinel.current;
    if (root === null || head === null || onNewer === undefined || newerLoading) return;
    if (typeof IntersectionObserver === 'undefined') return;
    const watcher = new IntersectionObserver(
      (entries) => {
        if (entries.some((entry) => entry.isIntersecting)) onNewer();
      },
      { root, rootMargin: '100% 0px 0px 0px' },
    );
    watcher.observe(head);
    return () => {
      watcher.disconnect();
    };
  }, [onNewer, newerLoading, count]);

  // Rows read above the first one shown push the scroll down by their height: the rows in view stay.
  const placed = useRef<{ first: string | null; height: number }>({ first: null, height: 0 });
  useLayoutEffect(() => {
    const root = list.current;
    if (root === null) return;
    const first = rows[0]?.id ?? null;
    const was = placed.current;
    if (
      keepPlace &&
      was.first !== null &&
      first !== was.first &&
      rows.some((row) => row.id === was.first)
    ) {
      root.scrollTop += root.scrollHeight - was.height;
    }
    placed.current = { first, height: root.scrollHeight };
  }, [rows, keepPlace]);

  // A day picked or played: the list reads up to its end (`useFeed`'s `upTo`), so its first page
  // has it; a list read from now loads earlier pages until it has. Then it scrolls there, once per
  // day and per pick.
  const jumped = useRef<string | null>(null);
  useEffect(() => {
    const jump = day === null ? null : `${String(day.fromMs)}:${String(day.seq)}`;
    if (day === null || jumped.current === jump) return;
    if (!reached) {
      // The first page is on its way: it is not asked for twice.
      if (!loading && rows.length > 0) onMore();
      return;
    }
    jumped.current = jump;
    const target = list.current?.querySelector(`[data-day="${pickedKey ?? ''}"]`);
    target?.scrollIntoView({ block: 'start' });
  }, [day, reached, loading, onMore, pickedKey, groups, rows.length]);

  const waiting = count === 0 && !done && !failed;
  return (
    <div
      ref={list}
      className={styles.feedList}
      data-testid="feed-list"
      data-show={show}
      data-keep-place={keepPlace ? '' : undefined}
    >
      {onNewer !== undefined && count > 0 && (
        <div ref={topSentinel} className={styles.feedFoot} data-testid="feed-list-top">
          <Button onClick={onNewer} waiting={newerLoading}>
            {t('feedList.loadNewer')}
          </Button>
        </div>
      )}
      {waiting && (
        <SkeletonGroup label={noun.many}>
          <div className={styles.feedRows}>
            {Array.from({ length: SKELETON_ROWS }, (_, index) => (
              <div key={index} className={styles.feedBoneRow}>
                <Skeleton shape="block" className={styles.feedStillBone} />
                <span className={styles.feedWords}>
                  <Skeleton width="6em" />
                  <Skeleton width="9em" />
                </span>
              </div>
            ))}
          </div>
        </SkeletonGroup>
      )}
      {count === 0 && done && (
        <EmptyState
          {...(onShowAll ? { action: { label: 'Show all events', onClick: onShowAll } } : {})}
        >
          {emptyWords ?? `${noun.none} yet`}
        </EmptyState>
      )}
      {count > 0 && (
        <ul className={styles.feedRows} aria-label={FEED_LIST_LABEL[show]}>
          {groups.map((group) =>
            group.kind === 'empty' ? (
              <li
                key={`empty-${group.key}`}
                className={styles.feedEmpty}
                data-testid="feed-day-empty"
                data-day={group.key}
              >
                {group.words}
              </li>
            ) : (
              <GroupRows
                key={group.key}
                group={group}
                cameraName={cameraName}
                clock={clock}
                onPlay={(row) => {
                  onPlay(playFromMs(Date.parse(row.start), leadInMs), row);
                }}
              />
            ),
          )}
        </ul>
      )}
      <div ref={sentinel} className={styles.feedFoot} data-testid="feed-list-end">
        {failed ? (
          <LoadFailure quiet={count > 0} error={error} onRetry={onMore}>
            <p className={styles.feedNote} role="status">
              {`The ${noun.many} could not be loaded.`}
            </p>
            <Button onClick={onMore}>Try again</Button>
          </LoadFailure>
        ) : count > 0 && !done ? (
          <Button onClick={onMore} waiting={loading}>
            Load more
          </Button>
        ) : count > 0 && done ? (
          <p className={styles.feedEmpty}>{`No earlier ${noun.many}`}</p>
        ) : null}
      </div>
    </div>
  );
}

const FEED_LIST_LABEL: Record<FeedShow, string> = {
  alerts: 'Alerts',
  detections: 'Detections',
  all: 'All events',
};

function GroupRows({
  group,
  cameraName,
  clock,
  onPlay,
}: {
  group: { key: string; label: string; rows: FeedRow[] };
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: (row: FeedRow) => void;
}) {
  return (
    <>
      <li className={styles.feedDay} data-testid="feed-day" data-day={group.key}>
        <h3 className={styles.feedDayLabel}>{group.label}</h3>
      </li>
      {group.rows.map((row) => (
        <Row key={row.id} row={row} cameraName={cameraName} clock={clock} onPlay={onPlay} />
      ))}
    </>
  );
}

function Row({
  row,
  cameraName,
  clock,
  onPlay,
}: {
  row: FeedRow;
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: (row: FeedRow) => void;
}) {
  const event = useMemo(() => rowEvent(row), [row]);
  const still = useEventStill(event, row.bestFrame === undefined ? null : row.objectId);
  const preview = useHoverPreview(event, { also: growHandlers });
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(row.start));
  const camera = nameOf(cameraName, event);
  const alert = row.show === 'alert';
  // A rule named as its camera says the camera already: the name once, with how long it lasted.
  const ruleSaysCamera = alert && sameWords(row.ruleName, camera);
  const each = namesEach(cameraName) && !ruleSaysCamera;
  const critical = row.urgency === 'critical';
  const lasted = durationWords(row);
  const spoken = [
    look.label,
    alert ? row.ruleName : look.sourceLabel,
    critical ? 'critical' : null,
    each ? camera : null,
    `at ${time}`,
    lasted === null ? null : `for ${lasted}`,
  ]
    .filter((part) => part !== null && part !== undefined && part !== '')
    .join(', ');
  return (
    <li className={cx(styles.feedItem, hoverGrowth.hoverGrowLayer)} data-testid="feed-row">
      <button
        type="button"
        className={cx(styles.feedRow, hoverGrowth.hoverGrowHost)}
        aria-label={`${spoken}. Play`}
        data-critical={critical ? '' : undefined}
        onClick={() => {
          onPlay(row);
        }}
        {...preview.handlers}
      >
        <span className={cx(styles.feedPicture, hoverGrowth.hoverGrowPicture)}>
          <StillImage
            cameraName={camera}
            time={time}
            still={still}
            words={(ms) => clock.clock(ms)}
            minuteWords={(ms) => clock.minute(ms)}
            preview={preview.clip}
            overlaid
          />
        </span>
        <span className={styles.feedWords} aria-hidden="true">
          <span className={styles.feedKindLine}>
            <KindGlyphSlot source={event.source} kind={event.kind} />
            <span className={styles.feedKind}>{look.label}</span>
          </span>
          {alert ? (
            <span className={cx(styles.feedMeta, styles.feedRule)} data-testid="feed-rule">
              {critical && <span className={styles.feedCritical}>Critical</span>}
              {critical && ', '}
              {row.ruleName}
              {ruleSaysCamera && lasted !== null && `, ${lasted}`}
            </span>
          ) : (
            <span className={styles.feedMeta}>{look.sourceLabel}</span>
          )}
          {!ruleSaysCamera && (each || lasted !== null) && (
            <span className={styles.feedMeta}>
              {each && <span data-testid="feed-camera">{camera}</span>}
              {each && lasted !== null && ', '}
              {lasted}
            </span>
          )}
          {/* Drawn again when the row changes (its track ended), so a read made since shows. */}
          <ModuleRead
            key={row.end ?? 'open'}
            objectId={row.objectId}
            label={row.label}
            source={event.source}
            kind={event.kind}
            cameraName={camera}
            place="feed"
          />
        </span>
      </button>
    </li>
  );
}
