import { useMemo, type CSSProperties } from 'react';
import type { BoxEventModel } from '../../api/types';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import type { ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import styles from './eventPictures.module.css';
import { placeThumbs, type PlacedThumb } from './placeThumbs';

/** The width of a picture in the strip; its height is 9/16 of it. */
export const STRIP_THUMB_PX = 96;
const THUMB_TALL_PX = (STRIP_THUMB_PX * 9) / 16;

interface EventStripProps {
  events: readonly BoxEventModel[];
  view: ScaleView;
  /** The length of the scale, and the room either end of it: the strip lies along the same span. */
  height: number;
  inset: number;
  horizontal: boolean;
  cameraName: string;
  clock: ZoneClock;
  /** The camera's effective pre-roll (ms). */
  leadInMs: number;
  /** Plays from a moment (the scroller's pick). */
  onPlay: (timeMs: number) => void;
}

/**
 * The strip of event pictures the scroller opens: beside a standing scale, under one on its side.
 * One picture per event at its start, as many as fit without overlapping (`placeThumbs`), a "+N"
 * on a picture for the events it hides; a press plays the event from its start less the pre-roll.
 * Only the pictures on screen are asked for, through the app's one still loader.
 */
export function EventStrip({
  events,
  view,
  height,
  inset,
  horizontal,
  cameraName,
  clock,
  leadInMs,
  onPlay,
}: EventStripProps) {
  const placed = useMemo(
    () => placeThumbs(events, view, height, horizontal ? STRIP_THUMB_PX : THUMB_TALL_PX),
    // `view` is made of its top and zoom.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [events, view.topMs, view.zoom, height, horizontal],
  );
  return (
    <div
      className={styles.pictureStrip}
      data-testid="event-strip"
      data-horizontal={horizontal ? '' : undefined}
      role="group"
      aria-label="Event pictures"
    >
      {placed.map((thumb) => (
        <Thumb
          key={thumb.event.id}
          thumb={thumb}
          inset={inset}
          horizontal={horizontal}
          cameraName={cameraName}
          clock={clock}
          onPlay={() => {
            onPlay(playFromMs(Date.parse(thumb.event.start), leadInMs));
          }}
        />
      ))}
    </div>
  );
}

function Thumb({
  thumb,
  inset,
  horizontal,
  cameraName,
  clock,
  onPlay,
}: {
  thumb: PlacedThumb;
  inset: number;
  horizontal: boolean;
  cameraName: string;
  clock: ZoneClock;
  onPlay: () => void;
}) {
  const { event, along, hidden } = thumb;
  const still = useEventStill(event);
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(event.start));
  const style: CSSProperties = horizontal
    ? { right: along + inset - STRIP_THUMB_PX / 2 }
    : { top: along + inset - THUMB_TALL_PX / 2 };
  const more =
    hidden > 0 ? `, and ${String(hidden)} more ${hidden === 1 ? 'event' : 'events'} here` : '';
  return (
    <button
      type="button"
      className={styles.pictureThumb}
      style={style}
      data-testid="event-thumb"
      data-hidden={hidden > 0 ? hidden : undefined}
      aria-label={`${look.label} at ${time}${more}. Play`}
      onClick={onPlay}
    >
      <StillImage
        cameraName={cameraName}
        time={time}
        still={still}
        words={(ms) => clock.clock(ms)}
        className={styles.pictureThumbStill}
      />
      {hidden > 0 && (
        <span className={styles.pictureMore} aria-hidden="true">
          +{hidden}
        </span>
      )}
    </button>
  );
}
