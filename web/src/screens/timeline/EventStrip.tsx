import { useMemo, type CSSProperties, type HTMLAttributes, type MouseEvent, type Ref } from 'react';
import type { BoxEventModel } from '../../api/types';
import { KindPictureBadge } from '../../events/EventGlyph';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { spanOf, type ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import { nameOf, namesEach, type CameraNaming } from './cameraNaming';
import styles from './eventPictures.module.css';
import { groupThumbs, placeGroups, type PlacedThumb } from './placeThumbs';

/** The width of a picture in the strip; its height is 9/16 of it. */
export const STRIP_THUMB_PX = 96;
/** The room a connector's box keeps either side of its line, for the stroke. */
const LINE_ROOM_PX = 1;

/** A picture's length along the scale: its width under a scale on its side, 9/16 of it beside a standing one. */
export function thumbAlongPx(thumbPx: number, horizontal: boolean): number {
  return horizontal ? thumbPx : (thumbPx * 9) / 16;
}

/**
 * The strip's pictures for a view: the groups (which events share a picture) made from the events
 * and the zoom alone, so a pan never regroups them; then each group's picture at its mark, those
 * that reach into the strip (the scale and its `inset` either end). The scroller reads them too,
 * so a band's words keep out of them.
 */
export function useStripPictures(
  events: readonly BoxEventModel[],
  view: ScaleView,
  height: number,
  inset: number,
  horizontal: boolean,
  thumbPx: number,
): PlacedThumb[] {
  const along = thumbAlongPx(thumbPx, horizontal);
  const span = spanOf(view);
  const groups = useMemo(
    () => groupThumbs(events, span, height, along),
    [events, span, height, along],
  );
  return useMemo(
    () => placeGroups(groups, view, height, along, inset),
    // `view` is made of its top and zoom.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [groups, view.topMs, view.zoom, height, along, inset],
  );
}

interface EventStripProps {
  /** The pictures to draw (`useStripPictures`). */
  placed: readonly PlacedThumb[];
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
 * side. One picture per group of events, level with its earliest event's mark, never overlapping
 * another (`useStripPictures`), a "+N" on a picture for the events it hides; a press plays the
 * event from its start less the pre-roll, and hovering or focusing one grows it to look closer. A
 * plain thin line straight across joins each picture to its mark. At the ends
 * a picture scrolls out with the scale, cut by the strip's edge. Only the pictures on screen are
 * asked for, through the app's one still loader.
 */
export function EventStrip({
  placed,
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
 * The line from a mark to the middle of its picture, straight across the gutter between the scale
 * and the pictures (the picture is always level with its mark: "i dont like non
 * perpendicular lines"). A plain line, drawn in a box a stroke's room either side of it: a box with
 * no height draws nothing.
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
  const from = thumb.markAlong + inset - LINE_ROOM_PX;
  // A standing scale: down from its top (`top`). On its side: in from the right (`right`, now).
  const box: CSSProperties = horizontal
    ? { right: from, width: 2 * LINE_ROOM_PX }
    : { top: from, height: 2 * LINE_ROOM_PX };
  const at = String(LINE_ROOM_PX);
  const line = horizontal
    ? { x1: at, y1: '0', x2: at, y2: '100%' }
    : { x1: '0', y1: at, x2: '100%', y2: at };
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
  // After a dwell, the grown picture loops the event's action.
  const preview = useHoverPreview(event);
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
        {...preview.handlers}
      >
        <StillImage
          cameraName={cameraName}
          time={time}
          still={still}
          words={(ms) => clock.clock(ms)}
          preview={preview.clip}
          className={styles.pictureThumbStill}
        />
        {/*
         * The kind on its picture, at the top left, only where the picture stands for events of
         * more than one kind: otherwise its mark on the scale already says it.
         */}
        {thumb.mixed && <KindPictureBadge source={event.source} kind={event.kind} />}
        {hidden > 0 && (
          <span className={styles.pictureMore} aria-hidden="true">
            +{hidden}
          </span>
        )}
      </button>
    </>
  );
}
