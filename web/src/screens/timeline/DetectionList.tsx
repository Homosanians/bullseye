import { useMemo } from 'react';
import type { BoxEventModel } from '../../api/types';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import type { ZoneClock } from '../zoneClock';
import styles from './detectionList.module.css';

interface DetectionListProps {
  /** The camera's events of the day shown. */
  events: readonly BoxEventModel[];
  cameraName: string;
  clock: ZoneClock;
  /** The camera's effective pre-roll (ms). */
  leadInMs: number;
  /** Plays from a moment (the scroller's pick), the event's own. */
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  /** No answer yet. */
  loading: boolean;
  failed: boolean;
  /** More events than one answer holds. */
  tooMany: boolean;
}

/**
 * The Detections tab of one camera's time panel: the camera's events of the
 * day shown, newest first, each its picture, its kind and its time and source. A press plays the
 * event from its start less the pre-roll, as a picture of the strip does.
 */
export function DetectionList({
  events,
  cameraName,
  clock,
  leadInMs,
  onPlay,
  loading,
  failed,
  tooMany,
}: DetectionListProps) {
  const newestFirst = useMemo(
    () => [...events].sort((a, b) => Date.parse(b.start) - Date.parse(a.start)),
    [events],
  );
  const note = failed
    ? 'Detections could not be loaded.'
    : tooMany
      ? 'Too many detections to list; the newest are shown.'
      : null;
  return (
    <div className={styles.list} data-testid="detection-list">
      {note && (
        <p className={styles.note} role="status">
          {note}
        </p>
      )}
      {newestFirst.length === 0 && !failed && (
        <p className={styles.empty} role="status">
          {loading ? 'Loading detections…' : 'No detections on this day.'}
        </p>
      )}
      {newestFirst.length > 0 && (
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
  cameraName: string;
  clock: ZoneClock;
  onPlay: () => void;
}) {
  const still = useEventStill(event);
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(event.start));
  return (
    <li>
      <button
        type="button"
        className={styles.row}
        data-testid="detection-row"
        aria-label={`${look.label} at ${time}, ${look.sourceLabel}. Play`}
        onClick={onPlay}
      >
        <StillImage
          cameraName={cameraName}
          time={time}
          still={still}
          words={(ms) => clock.clock(ms)}
          className={styles.still}
        />
        <span className={styles.words} aria-hidden="true">
          <span className={styles.kind}>{look.label}</span>
          <span className={styles.meta}>
            {time} · {look.sourceLabel}
          </span>
        </span>
      </button>
    </li>
  );
}
