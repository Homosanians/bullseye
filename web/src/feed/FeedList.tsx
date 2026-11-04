import { Ellipsis } from 'lucide-react';
import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import type { FeedRow, FeedShow } from '../api/types';
import { Button } from '../components/Button';
import { cx } from '../components/cx';
import { Icon } from '../components/Icon';
import { Popover } from '../components/Popover';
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
import { useDismiss } from '../screens/useDismiss';
import type { ZoneClock } from '../screens/zoneClock';
import { durationWords, rowEvent } from './feedRows';
import styles from './feed.module.css';

/** About a screen of rows stands in for the first page while it is on its way. */
const SKELETON_ROWS = 8;

/** A day picked in the calendar: the list scrolls to it; `seq` tells one pick from the next. */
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
  /** The rows read so far, in the server's order (urgent alerts first, then the newest). */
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
  onMore: () => void;
  now: number;
  /** The day picked in the calendar, which the list scrolls to; null for none. */
  day: ListDay | null;
  /** "Why is this here?" of an alert row. */
  onWhy: (row: FeedRow) => void;
  /** "Mute this rule for 1 h" of an alert row. */
  onMute: (row: FeedRow) => void;
}

type Group =
  | { kind: 'rows'; key: string; label: string; rows: FeedRow[] }
  | { kind: 'empty'; key: string; words: string };

/**
 * The rows of the feed, newest first under a label for each day; on Alerts the
 * urgent ones come first under "Urgent". Each row is its picture (with its time), its kind's glyph
 * and name, an alert's rule (and "Urgent" in words), its camera on the grid, and how long it
 * lasted. A press plays it from its start less the pre-roll. An alert's "⋯" says why it is here
 * and mutes its rule for an hour. The end of the list in view reads the next page.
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
  onMore,
  now,
  day,
  onWhy,
  onMute,
}: FeedListProps) {
  const list = useRef<HTMLDivElement>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const count = rows.length;
  const zone = clock.timeZone;
  const noun = NOUN[show];
  const oldestMs = useMemo(
    () => rows.reduce((oldest, row) => Math.min(oldest, Date.parse(row.start)), Infinity),
    [rows],
  );
  const pickedKey = day === null ? null : clock.dateValue(day.fromMs);
  const reached = day !== null && (done || failed || oldestMs < day.fromMs);

  const groups = useMemo(() => {
    const out: Group[] = [];
    const urgent = rows.filter((row) => row.priority === 'urgent');
    if (urgent.length > 0) out.push({ kind: 'rows', key: 'urgent', label: 'Urgent', rows: urgent });
    for (const row of rows) {
      if (row.priority === 'urgent') continue;
      const start = Date.parse(row.start);
      const key = clock.dateValue(start);
      const last = out.at(-1);
      if (last?.kind === 'rows' && last.key === key) last.rows.push(row);
      else out.push({ kind: 'rows', key, label: dayHeading(start, now, zone), rows: [row] });
    }
    if (day !== null && pickedKey !== null && reached && count > 0) {
      if (!out.some((group) => group.key === pickedKey)) {
        const at = out.findIndex((group) => group.key !== 'urgent' && group.key < pickedKey);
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
  }, [rows, clock, now, zone, day, pickedKey, reached, count, noun.none]);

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

  // A picked day: earlier pages load until the list has read past its start, then it scrolls there.
  const jumped = useRef<number | null>(null);
  useEffect(() => {
    if (day === null || jumped.current === day.seq) return;
    if (!reached) {
      if (!loading) onMore();
      return;
    }
    jumped.current = day.seq;
    const target = list.current?.querySelector(`[data-day="${pickedKey ?? ''}"]`);
    target?.scrollIntoView({ block: 'start' });
  }, [day, reached, loading, onMore, pickedKey, groups]);

  const waiting = count === 0 && !done && !failed;
  return (
    <div ref={list} className={styles.feedList} data-testid="feed-list">
      {waiting && (
        <SkeletonGroup label={`Loading ${noun.many}…`}>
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
        <p className={styles.feedEmpty} role="status">
          {`${noun.none} yet.`}
        </p>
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
                onWhy={onWhy}
                onMute={onMute}
              />
            ),
          )}
        </ul>
      )}
      <div ref={sentinel} className={styles.feedFoot} data-testid="feed-list-end">
        {failed ? (
          <>
            <p className={styles.feedNote} role="status">
              {`The ${noun.many} could not be loaded.`}
            </p>
            <Button onClick={onMore}>Try again</Button>
          </>
        ) : count > 0 && !done ? (
          <Button onClick={onMore} disabled={loading}>
            {loading ? `Loading more ${noun.many}…` : 'Load more'}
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
  onWhy,
  onMute,
}: {
  group: { key: string; label: string; rows: FeedRow[] };
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: (row: FeedRow) => void;
  onWhy: (row: FeedRow) => void;
  onMute: (row: FeedRow) => void;
}) {
  return (
    <>
      <li className={styles.feedDay} data-testid="feed-day" data-day={group.key}>
        <h3 className={styles.feedDayLabel}>{group.label}</h3>
      </li>
      {group.rows.map((row) => (
        <Row
          key={row.id}
          row={row}
          cameraName={cameraName}
          clock={clock}
          onPlay={onPlay}
          onWhy={onWhy}
          onMute={onMute}
        />
      ))}
    </>
  );
}

function Row({
  row,
  cameraName,
  clock,
  onPlay,
  onWhy,
  onMute,
}: {
  row: FeedRow;
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: (row: FeedRow) => void;
  onWhy: (row: FeedRow) => void;
  onMute: (row: FeedRow) => void;
}) {
  const event = useMemo(() => rowEvent(row), [row]);
  const still = useEventStill(event);
  const preview = useHoverPreview(event, { also: growHandlers });
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(row.start));
  const camera = nameOf(cameraName, event);
  const each = namesEach(cameraName);
  const alert = row.show === 'alert';
  const urgent = row.priority === 'urgent';
  const lasted = durationWords(row);
  const spoken = [
    look.label,
    alert ? row.ruleName : look.sourceLabel,
    urgent ? 'urgent' : null,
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
        data-urgent={urgent ? '' : undefined}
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
            preview={preview.clip}
          />
        </span>
        <span className={styles.feedWords} aria-hidden="true">
          <span className={styles.feedKindLine}>
            <KindGlyphSlot source={event.source} kind={event.kind} />
            <span className={styles.feedKind}>{look.label}</span>
          </span>
          {alert ? (
            <span className={styles.feedMeta} data-testid="feed-rule">
              {urgent && <span className={styles.feedUrgent}>Urgent</span>}
              {urgent && ' · '}
              {row.ruleName}
            </span>
          ) : (
            <span className={styles.feedMeta}>{look.sourceLabel}</span>
          )}
          {(each || lasted !== null) && (
            <span className={styles.feedMeta}>
              {each && <span data-testid="feed-camera">{camera}</span>}
              {each && lasted !== null && ' · '}
              {lasted}
            </span>
          )}
        </span>
      </button>
      {alert && <RowMenu row={row} onWhy={onWhy} onMute={onMute} />}
    </li>
  );
}

/** An alert row's "⋯": why it is here, and the rule muted for an hour. */
function RowMenu({
  row,
  onWhy,
  onMute,
}: {
  row: FeedRow;
  onWhy: (row: FeedRow) => void;
  onMute: (row: FeedRow) => void;
}) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLSpanElement>(null);
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const menuId = useId();
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) anchor?.focus();
    },
    [anchor],
  );
  useDismiss(open, root, close);
  const pick = (act: (row: FeedRow) => void) => () => {
    setOpen(false);
    act(row);
  };
  return (
    <span ref={root} className={styles.feedMore}>
      <Button
        ref={setAnchor}
        icon
        aria-label="More"
        title="More"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => {
          setOpen((last) => !last);
        }}
      >
        <Icon icon={Ellipsis} />
      </Button>
      {open && (
        <Popover
          anchor={anchor}
          id={menuId}
          placement="bottom-end"
          className={styles.feedMenu}
          role="menu"
          aria-label="Alert"
        >
          <button
            type="button"
            role="menuitem"
            className={styles.feedMenuItem}
            onClick={pick(onWhy)}
          >
            Why is this here?
          </button>
          <button
            type="button"
            role="menuitem"
            className={styles.feedMenuItem}
            onClick={pick(onMute)}
          >
            Mute this rule for 1 h
          </button>
        </Popover>
      )}
    </span>
  );
}
