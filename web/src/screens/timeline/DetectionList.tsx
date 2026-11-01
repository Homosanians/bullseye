import { useEffect, useMemo, useRef } from 'react';
import type { BoxEventModel } from '../../api/types';
import { Button } from '../../components/Button';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import type { ZoneClock } from '../zoneClock';
import { type CameraNaming, nameOf, namesEach } from './cameraNaming';
import styles from './detectionList.module.css';

/** About a screen of rows stands in for the first page while it is on its way. */
const SKELETON_ROWS = 8;

interface DetectionListProps {
  /** The camera's events of the day shown, loaded so far, as the event filter shows them. */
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
  /** Every event of the day has been read. */
  done: boolean;
  /** The last page failed. */
  failed: boolean;
  /** Asks for the next page (the end of the list is near), or the failed one again. */
  onMore: () => void;
}

/**
 * The Detections tab of one camera's time panel: the camera's events of the
 * day shown, newest first, each its picture, its kind and its time and source. A press plays the
 * event from its start less the pre-roll, as a picture of the strip does. The list loads a page at
 * a time: the next one when its end nears the bottom of the panel, never a "too many" note.
 * The grid's lists its cameras' events in one list, each row naming its camera.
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
}: DetectionListProps) {
  const newestFirst = useMemo(
    () => [...events].sort((a, b) => Date.parse(b.start) - Date.parse(a.start)),
    [events],
  );
  const list = useRef<HTMLDivElement>(null);
  const sentinel = useRef<HTMLDivElement>(null);
  const count = newestFirst.length;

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
          No detections on this day.
        </p>
      )}
      {count > 0 && (
        <ul className={styles.rows} aria-label="Detections">
          {newestFirst.map((event) => (
            <Row
              key={event.id}
              event={event}
              cameraName={cameraName}
              clock={clock}
              onPlay={() => {
                onPlay(playFromMs(Date.parse(event.start), leadInMs), event);
              }}
            />
          ))}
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
          <p className={styles.empty}>End of the day&apos;s detections.</p>
        ) : null}
      </div>
    </div>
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
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(event.start));
  const camera = nameOf(cameraName, event);
  // On the grid each row names its camera, on a line of its own under the kind.
  const each = namesEach(cameraName);
  return (
    <li>
      <button
        type="button"
        className={styles.row}
        data-testid="detection-row"
        aria-label={`${look.label}${each ? `, ${camera},` : ''} at ${time}, ${look.sourceLabel}. Play`}
        onClick={onPlay}
      >
        <StillImage
          cameraName={camera}
          time={time}
          still={still}
          words={(ms) => clock.clock(ms)}
          className={styles.still}
        />
        <span className={styles.words} aria-hidden="true">
          <span className={styles.kind}>{look.label}</span>
          {each && (
            <span className={styles.meta} data-testid="detection-camera">
              {camera}
            </span>
          )}
          <span className={styles.meta}>
            {time} · {look.sourceLabel}
          </span>
        </span>
      </button>
    </li>
  );
}
