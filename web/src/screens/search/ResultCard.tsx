import { Server, VideoOff } from 'lucide-react';
import { useRef } from 'react';
import { cx } from '../../components/cx';
import { Icon } from '../../components/Icon';
import { EventGlyph } from '../../events/EventGlyph';
import { isMarkSource, kindLook } from '../../events/eventKinds';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import { formatClock } from '../../time/boxTime';
import { fitGrowth } from './growFit';
import type { ResultProps } from './ResultRow';
import { accessOf, durationWords, endedWords, kindWords, shortNoPlay } from './searchWords';
import styles from './search.module.css';

/**
 * One result in the detections grid: a 16:9 picture slot with the camera and the time at its top
 * left, the kind's glyph at the bottom left and the confidence at the bottom right when the
 * camera sent one. The same facts follow in words, for a screen reader.
 */
export function ResultCard({ hit, cameraName, onOpen, tag, fresh = false }: ResultProps) {
  const { event, details } = hit;
  const access = accessOf(hit);
  const still = useEventStill(event);
  const pictureRef = useRef<HTMLSpanElement>(null);
  // Fitted to the list's visible box before it grows: as the pointer comes in, or once the focus
  // has scrolled the card into view.
  const fit = () => {
    fitGrowth(pictureRef.current);
  };
  const fitOnFocus = () => {
    requestAnimationFrame(fit);
  };
  const look =
    tag === null && isMarkSource(event.source) ? kindLook(event.source, event.kind) : null;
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
    ...(details.confidence === null
      ? []
      : [`${String(Math.round(details.confidence * 100))}% sure`]),
    ...(note === null ? [] : [note]),
  ].join('. ');
  const picture = (
    <span ref={pictureRef} className={styles.cardPicture}>
      {access === 'play' ? (
        <StillImage cameraName={cameraName} time={time} still={still} />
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
      {details.confidence !== null && (
        <span className={styles.cardConfidence} aria-hidden="true">
          {Math.round(details.confidence * 100)}%
        </span>
      )}
    </span>
  );
  return (
    <li
      className={cx(styles.card, fresh && styles.fresh)}
      data-event-id={event.id}
      data-fresh={fresh || undefined}
    >
      {access === 'no-camera' ? (
        <div className={styles.cardBody}>
          {picture}
          <span className="sr-only">{words}</span>
        </div>
      ) : (
        <button
          type="button"
          className={styles.cardBody}
          onPointerEnter={fit}
          onFocus={fitOnFocus}
          onClick={() => {
            onOpen(hit);
          }}
        >
          {picture}
          <span className="sr-only">{words}</span>
        </button>
      )}
    </li>
  );
}
