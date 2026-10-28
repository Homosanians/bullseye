import { useMemo, type CSSProperties, type HTMLAttributes, type MouseEvent, type Ref } from 'react';
import type { BoxEventModel } from '../../api/types';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import type { ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import { nameOf, namesEach, type CameraNaming } from './cameraNaming';
import styles from './eventPictures.module.css';
import { placeThumbs, type PlacedThumb } from './placeThumbs';

/** The width of a picture in the strip; its height is 9/16 of it. */
export const STRIP_THUMB_PX = 96;
/** The gutter between the scale and the pictures, where the lines run (`--strip-gutter`: 24 + 16 px). */
export const STRIP_GUTTER_PX = 40;
/**
 * The gutter on a phone held upright (`--space-group`): its pictures take the rest of the strip's
 * width.
 */
export const PHONE_STRIP_GUTTER_PX = 20;
/** The room a connector's box keeps past each end of its line, for the stroke. */
const LINE_ROOM_PX = 1;

interface EventStripProps {
  events: readonly BoxEventModel[];
  view: ScaleView;
  /** The length of the scale, and the room either end of it: the strip lies along the same span. */
  height: number;
  inset: number;
  horizontal: boolean;
  cameraName: CameraNaming;
  clock: ZoneClock;
  /** The camera's effective pre-roll (ms). */
  leadInMs: number;
  /** Plays from a moment (the scroller's pick), the event's own. */
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  /** The strip's element: the scroller takes the wheel, drag and touch over it as over the scale. */
  stripRef?: Ref<HTMLDivElement>;
  /** The scale's pointer handling, so a drag or a touch over the pictures pans as on the scale. */
  gestures?: HTMLAttributes<HTMLDivElement>;
  /** Swallows the click that ends a drag begun on a picture. */
  onClickCapture?: (event: MouseEvent<HTMLDivElement>) => void;
  /** A picture's width: `STRIP_THUMB_PX`, or on a phone the strip's width. */
  thumbPx?: number;
}

/**
 * The strip of event pictures the scroller opens: right of a standing scale, under one on its
 * side. One picture per event at its start, as many as fit without overlapping (`placeThumbs`), a
 * "+N" on a picture for the events it hides; a press plays the event from its start less the
 * pre-roll, and hovering or focusing one grows it to look closer. A plain thin line joins each
 * picture to its event's mark on the scale. Only the pictures on screen are asked for, through
 * the app's one still loader.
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
  stripRef,
  gestures,
  onClickCapture,
  thumbPx = STRIP_THUMB_PX,
}: EventStripProps) {
  const placed = useMemo(
    () => placeThumbs(events, view, height, horizontal ? thumbPx : (thumbPx * 9) / 16),
    // `view` is made of its top and zoom.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [events, view.topMs, view.zoom, height, horizontal, thumbPx],
  );
  return (
    <div
      ref={stripRef}
      {...gestures}
      onClickCapture={onClickCapture}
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
          thumbPx={thumbPx}
          length={height}
          inset={inset}
          horizontal={horizontal}
          cameraName={nameOf(cameraName, thumb.event)}
          named={namesEach(cameraName)}
          clock={clock}
          onPlay={() => {
            onPlay(playFromMs(Date.parse(thumb.event.start), leadInMs), thumb.event);
          }}
        />
      ))}
    </div>
  );
}

/**
 * The line from a mark (`markAlong`) to the middle of its picture (`along`), across the gutter
 * between the scale and the pictures: straight across, or slanted near an end of the scale where
 * the picture is kept whole. A plain line, drawn in a box spanning the two, from one corner to the
 * other.
 */
function Connector({
  thumb,
  inset,
  horizontal,
}: {
  thumb: PlacedThumb;
  inset: number;
  horizontal: boolean;
}) {
  const { markAlong, along } = thumb;
  const from = Math.min(markAlong, along) + inset;
  const span = Math.abs(markAlong - along);
  const markFirst = markAlong <= along;
  // A standing scale: down from its top (`top`), the mark at the left, on the scale's side. On
  // its side: in from the right (`right`, now), the mark at the top. The box reaches a pixel past
  // either end, so that a straight line (a picture level with its mark) has room to be drawn: a
  // box with no height draws nothing.
  const box: CSSProperties = horizontal
    ? { right: from - LINE_ROOM_PX, width: span + 2 * LINE_ROOM_PX }
    : { top: from - LINE_ROOM_PX, height: span + 2 * LINE_ROOM_PX };
  const near = String(LINE_ROOM_PX);
  const far = String(span + LINE_ROOM_PX);
  // Along the box (px, from its top or its left) where the mark and the picture are.
  const [markAt, thumbAt] = horizontal
    ? markFirst
      ? [far, near]
      : [near, far]
    : markFirst
      ? [near, far]
      : [far, near];
  const line = horizontal
    ? { x1: markAt, y1: '0', x2: thumbAt, y2: '100%' }
    : { x1: '0', y1: markAt, x2: '100%', y2: thumbAt };
  return (
    <svg
      className={styles.pictureConnector}
      data-testid="event-connector"
      style={box}
      aria-hidden="true"
      focusable="false"
    >
      <line {...line} />
    </svg>
  );
}

function Thumb({
  thumb,
  thumbPx,
  length,
  inset,
  horizontal,
  cameraName,
  named,
  clock,
  onPlay,
}: {
  thumb: PlacedThumb;
  thumbPx: number;
  /** The scale's length, which the strip shares. */
  length: number;
  inset: number;
  horizontal: boolean;
  cameraName: string;
  /** The grid's strip, of several cameras: the name says whose. */
  named: boolean;
  clock: ZoneClock;
  onPlay: () => void;
}) {
  const { event, along, hidden } = thumb;
  const still = useEventStill(event);
  const look = kindLook(event.source, event.kind);
  const time = clock.clock(Date.parse(event.start));
  // Grown on hover or focus, the picture keeps to the strip: it grows away from the scale, and
  // along it from the point that keeps it within the strip's length (its top or right end at
  // that end of the scale, its middle in the middle).
  const tall = (thumbPx * 9) / 16;
  const half = (horizontal ? thumbPx : tall) / 2;
  const room = length - 2 * half;
  const toward = room > 0 ? Math.min(1, Math.max(0, (along - half) / room)) : 0.5;
  const origin = `${String(Math.round(toward * 100))}%`;
  const style: CSSProperties = horizontal
    ? {
        right: along + inset - thumbPx / 2,
        transformOrigin: `${String(Math.round((1 - toward) * 100))}% 0`,
      }
    : { top: along + inset - tall / 2, transformOrigin: `0 ${origin}` };
  const more =
    hidden > 0 ? `, and ${String(hidden)} more ${hidden === 1 ? 'event' : 'events'} here` : '';
  return (
    <>
      <Connector thumb={thumb} inset={inset} horizontal={horizontal} />
      {/* After its line, so a grown picture lies over the lines of the others. */}
      <button
        type="button"
        className={styles.pictureThumb}
        style={style}
        data-testid="event-thumb"
        data-event-thumb=""
        data-hidden={hidden > 0 ? hidden : undefined}
        aria-label={`${look.label}${named ? ` on ${cameraName}` : ''} at ${time}${more}. Play`}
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
    </>
  );
}
