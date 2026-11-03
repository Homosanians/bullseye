import { useEffect, useMemo, useRef } from 'react';
import type { BoxEventModel } from '../../api/types';
import { Button } from '../../components/Button';
import { cx } from '../../components/cx';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KindGlyphSlot } from '../../events/EventGlyph';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { growHandlers, hoverGrowth } from '../../search/hoverGrowth';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { dayHeading } from '../search/EventResults';
import type { ZoneClock } from '../zoneClock';
import { type CameraNaming, nameOf, namesEach } from './cameraNaming';
import styles from './detectionList.module.css';

/** About a screen of rows stands in for the first page while it is on its way. */
const SKELETON_ROWS = 8;

/** A day picked in the calendar: the list scrolls to it; `seq` tells one pick from the next. */
export interface ListDay {
  fromMs: number;
  toMs: number;
  seq: number;
}

interface DetectionListProps {
  /** The camera's events loaded so far, of every day, as the event filter shows them. */
  events: readonly BoxEventModel[];
  /** The one camera's name, or on the grid each event's own: each row then says its camera. */
  cameraName: CameraNaming;
  clock: ZoneClock;
  /** The camera's effective pre-roll (ms). */
  leadInMs: number;
  /** Plays from a moment (the scroller's pick), the event's own. */
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  /** A page is on its way. */
  loading: boolean;
  /** Every event has been read, back to the oldest. */
  done: boolean;
  /** The last page failed. */
  failed: boolean;
  /** Asks for the next (earlier) page (the end of the list is near), or the failed one again. */
  onMore: () => void;
  /** How far back the list has read: the oldest start read, shown or not; null before any. */
  oldestMs: number | null;
  /** Now, for the day labels ("Today", "Yesterday"). */
  now: number;
  /** The day picked in the calendar, which the list scrolls to; null for none. */
  day: ListDay | null;
}

/** The rows of one day, under its label; a picked day with none says so in its place. */
type Group =
  | { kind: 'day'; key: string; label: string; events: BoxEventModel[] }
  | { kind: 'empty'; key: string; words: string };

/** "No detections today", "… yesterday", "… on Sun 2 Nov". */
function noneOn(label: string): string {
  if (label === 'Today') return 'No detections today';
  if (label === 'Yesterday') return 'No detections yesterday';
  return `No detections on ${label}`;
}

/**
 * The Detections tab of one camera's time panel: the camera's events, newest
 * first, each its picture (with its time), its kind and its source. A press plays the event from
 * its start less the pre-roll, as a picture of the strip does. One list across days (owner,
 * 2026-11-03): a label heads each day, and when its end comes into view it loads earlier events, a
 * page at a time, never a "too many" note, until "No earlier detections". A day picked in the
 * calendar scrolls the list to its label (loading as needed), or to "No detections on …" in its
 * place. The grid's lists its cameras' events in one list, each row naming
 * its camera.
 */
export function DetectionList({
  events,
  cameraName,
  clock,
  leadInMs,
  onPlay,
  loading,
  done,
  failed,
  onMore,
  oldestMs,
  now,
  day,
}: DetectionListProps) {
  const newestFirst = useMemo(
    () => [...events].sort((a, b) => Date.parse(b.start) - Date.parse(a.start)),
    [events],
  );
  const list = useRef<HTMLDivElement>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const count = newestFirst.length;
  const zone = clock.timeZone;

  /** The picked day's key, once the list has read back past its start (or to the end). */
  const pickedKey = day === null ? null : clock.dateValue(day.fromMs);
  const reached = day !== null && (done || failed || (oldestMs !== null && oldestMs < day.fromMs));

  const groups = useMemo(() => {
    const out: Group[] = [];
    for (const event of newestFirst) {
      const start = Date.parse(event.start);
      const key = clock.dateValue(start);
      const last = out.at(-1);
      if (last?.kind === 'day' && last.key === key) last.events.push(event);
      else out.push({ kind: 'day', key, label: dayHeading(start, now, zone), events: [event] });
    }
    // A picked day with no detection says so where it would be (the keys sort as the days do).
    if (day !== null && pickedKey !== null && reached && count > 0) {
      if (!out.some((group) => group.key === pickedKey)) {
        const at = out.findIndex((group) => group.key < pickedKey);
        const empty: Group = {
          kind: 'empty',
          key: pickedKey,
          words: noneOn(dayHeading(day.fromMs, now, zone)),
        };
        if (at === -1) out.push(empty);
        else out.splice(at, 0, empty);
      }
    }
    return out;
  }, [newestFirst, clock, now, zone, day, pickedKey, reached, count]);

  // The next page loads when the end of the list is within a panel's height of view. The watcher
  // is made again after every page, so a page the filter hid entirely is followed by the next.
  useEffect(() => {
    const root = list.current;
    const end = sentinel.current;
    if (root === null || end === null || loading || done || failed) return;
    if (typeof IntersectionObserver === 'undefined') {
      onMore();
      return;
    }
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

  // A picked day: earlier pages load until the list has read past its start, then the list scrolls
  // to its label (or its "No detections on …"). Each pick scrolls once; the list opened again
  // scrolls to it again.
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
    <div ref={list} className={styles.list} data-testid="detection-list">
      {waiting && (
        <SkeletonGroup label="Loading detections…">
          <div className={styles.rows}>
            {Array.from({ length: SKELETON_ROWS }, (_, index) => (
              <div key={index} className={styles.boneRow}>
                <Skeleton shape="block" className={styles.stillBone} />
                <span className={styles.words}>
                  <Skeleton width="6em" />
                  <Skeleton width="9em" />
                </span>
              </div>
            ))}
          </div>
        </SkeletonGroup>
      )}
      {count === 0 && done && !failed && (
        <p className={styles.empty} role="status">
          No detections yet.
        </p>
      )}
      {count > 0 && (
        <ul className={styles.rows} aria-label="Detections">
          {groups.map((group) =>
            group.kind === 'empty' ? (
              <li
                key={`empty-${group.key}`}
                className={cx(styles.empty, styles.detectionDayEmpty)}
                data-testid="detection-day-empty"
                data-day={group.key}
              >
                {group.words}
              </li>
            ) : (
              <DayRows
                key={group.key}
                group={group}
                cameraName={cameraName}
                clock={clock}
                onPlay={(event) => {
                  onPlay(playFromMs(Date.parse(event.start), leadInMs), event);
                }}
              />
            ),
          )}
        </ul>
      )}
      <div ref={sentinel} className={styles.foot} data-testid="detection-list-end">
        {failed ? (
          <>
            <p className={styles.note} role="status">
              Detections could not be loaded.
            </p>
            <Button onClick={onMore}>Try again</Button>
          </>
        ) : count > 0 && !done ? (
          // The scroll loads the next page by itself; the button is there for a keyboard or a
          // screen reader, which may never bring the end into view.
          <Button onClick={onMore} disabled={loading}>
            {loading ? 'Loading more detections…' : 'Load more'}
          </Button>
        ) : count > 0 && done ? (
          <p className={styles.empty}>No earlier detections</p>
        ) : null}
      </div>
    </div>
  );
}

/** One day: its label, then its rows. */
function DayRows({
  group,
  cameraName,
  clock,
  onPlay,
}: {
  group: { key: string; label: string; events: BoxEventModel[] };
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: (event: BoxEventModel) => void;
}) {
  return (
    <>
      <li className={styles.detectionDay} data-testid="detection-day" data-day={group.key}>
        <h3 className={styles.detectionDayLabel}>{group.label}</h3>
      </li>
      {group.events.map((event) => (
        <Row
          key={event.id}
          event={event}
          cameraName={cameraName}
          clock={clock}
          onPlay={() => {
            onPlay(event);
          }}
        />
      ))}
    </>
  );
}

function Row({
  event,
  cameraName,
  clock,
  onPlay,
}: {
  event: BoxEventModel;
  cameraName: CameraNaming;
  clock: ZoneClock;
  onPlay: () => void;
}) {
  const still = useEventStill(event);
  // After a dwell, the grown picture loops the event's action.
  const preview = useHoverPreview(event, { also: growHandlers });
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(event.start));
  const camera = nameOf(cameraName, event);
  // On the grid each row names its camera, on a line of its own under the kind.
  const each = namesEach(cameraName);
  return (
    <li className={hoverGrowth.hoverGrowLayer}>
      <button
        type="button"
        className={cx(styles.row, hoverGrowth.hoverGrowHost)}
        data-testid="detection-row"
        aria-label={`${look.label}${each ? `, ${camera},` : ''} at ${time}, ${look.sourceLabel}. Play`}
        onClick={onPlay}
        {...preview.handlers}
      >
        {/* The picture shows the event's time (its chip); it grows as Search's do. */}
        <span className={cx(styles.detectionPicture, hoverGrowth.hoverGrowPicture)}>
          <StillImage
            cameraName={camera}
            time={time}
            still={still}
            words={(ms) => clock.clock(ms)}
            preview={preview.clip}
          />
        </span>
        <span className={styles.words} aria-hidden="true">
          {/* The kind's glyph before its name, as everywhere a kind is named. */}
          <span className={styles.detectionKindLine}>
            <KindGlyphSlot source={event.source} kind={event.kind} />
            <span className={styles.kind}>{look.label}</span>
          </span>
          {each && (
            <span className={styles.meta} data-testid="detection-camera">
              {camera}
            </span>
          )}
          {/* The source alone: the time is on the picture. */}
          <span className={styles.meta}>{look.sourceLabel}</span>
        </span>
      </button>
    </li>
  );
}
