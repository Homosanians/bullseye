import { Server, VideoOff } from 'lucide-react';
import { cx } from '../../components/cx';
import { Icon } from '../../components/Icon';
import { EventGlyph } from '../../events/EventGlyph';
import { isDrawnSource, kindLook } from '../../events/eventKinds';
import { StillImage } from '../../search/StillImage';
import { growHandlers, hoverGrowth } from '../../search/hoverGrowth';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { HitRead, useModuleOwns } from '../../modules/ModuleSearchFilters';
import { formatClock } from '../../time/boxTime';
import type { ResultProps } from './ResultRow';
import { accessOf, durationWords, endedWords, kindWords, shortNoPlay } from './searchWords';
import styles from './search.module.css';
import { TurnedNote } from './TurnedNote';

/**
 * One result in the detections grid: a 16:9 picture slot with the camera and the time at its top
 * left, the kind's glyph at the bottom left and the confidence at the bottom right when the
 * camera sent one. The same facts follow in words, for a screen reader.
 */
export function ResultCard({
  hit,
  cameraName,
  onOpen,
  tag,
  fresh = false,
  selected = false,
  reason,
}: ResultProps) {
  const { event, details } = hit;
  // A module's read event says its confidence in words, in its read: no percentage on the picture.
  const owned = useModuleOwns(event.source, event.kind);
  const confidence = owned ? null : details.confidence;
  const access = accessOf(hit);
  const still = useEventStill(event);
  // After a dwell, the grown picture loops the event's action.
  const preview = useHoverPreview(access === 'play' ? event : null, { also: growHandlers });
  const look = isDrawnSource(event.source) ? kindLook(event.source, event.kind) : null;
  const start = Date.parse(event.start);
  const time = formatClock(start, { seconds: true });
  const name = event.cameraId === null ? 'The server' : cameraName;
  const note = shortNoPlay(access);
  const ended = endedWords(event);
  const words = [
    `${name} at ${time}`,
    tag === null ? kindWords(event.kind) : `${kindWords(event.kind)}, ${tag}`,
    durationWords(start, event.end === null ? null : Date.parse(event.end)),
    ...(ended === null ? [] : [ended]),
    ...(confidence === null ? [] : [`${String(Math.round(confidence * 100))}% sure`]),
    ...(note === null ? [] : [note]),
  ].join('. ');
  const picture = (
    // It grows under the pointer or the focus, fitted to the list's visible box (`hoverGrowth`).
    <span
      className={cx(styles.cardPicture, hoverGrowth.hoverGrowPicture, hoverGrowth.hoverGrowResult)}
    >
      {access === 'play' ? (
        <StillImage cameraName={cameraName} time={time} still={still} preview={preview.clip} />
      ) : (
        <span className={styles.cardNoPicture} aria-hidden="true">
          <Icon icon={access === 'no-camera' ? Server : VideoOff} />
          <span>{name}</span>
          <span>{time}</span>
        </span>
      )}
      <span className={styles.cardKind} aria-hidden="true">
        {look && <EventGlyph look={look} />}
        <span className={styles.cardKindWord}>{kindWords(event.kind)}</span>
      </span>
      {confidence !== null && (
        <span className={styles.cardConfidence} aria-hidden="true">
          {Math.round(confidence * 100)}%
        </span>
      )}
    </span>
  );
  return (
    <li
      className={cx(styles.card, hoverGrowth.hoverGrowLayer, fresh && styles.fresh)}
      data-event-id={event.id}
      data-fresh={fresh || undefined}
      data-reason={reason === undefined ? undefined : true}
      aria-current={selected || undefined}
    >
      {access === 'no-camera' ? (
        <div className={styles.cardBody}>
          {picture}
          <TurnedNote turned={details.ptzAway === true} className={styles.cardTurned} />
          <HitRead hit={hit} cameraName={cameraName} place="card" />
          <span className="sr-only">{words}</span>
        </div>
      ) : (
        <button
          type="button"
          className={cx(styles.cardBody, hoverGrowth.hoverGrowHost)}
          {...preview.handlers}
          onClick={() => {
            onOpen(hit);
          }}
        >
          {picture}
          <TurnedNote turned={details.ptzAway === true} className={styles.cardTurned} />
          <HitRead hit={hit} cameraName={cameraName} place="card" />
          <span className="sr-only">{words}</span>
        </button>
      )}
      {/* Beside the press, not in it: its (i) is a button of its own. */}
      {reason !== undefined && <div className={styles.reason}>{reason}</div>}
    </li>
  );
}
