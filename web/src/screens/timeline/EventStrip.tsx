import { useMemo, type CSSProperties, type HTMLAttributes, type MouseEvent, type Ref } from 'react';
import type { BoxEventModel } from '../../api/types';
import { EventGlyph, KindPictureBadge } from '../../events/EventGlyph';
import { kindLook } from '../../events/eventKinds';
import { playFromMs } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { durationWords } from '../search/searchWords';
import { spanOf, type ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import { nameOf, namesEach, type CameraNaming } from './cameraNaming';
import styles from './eventPictures.module.css';
import { groupThumbs, placeGroups, type PlacedThumb } from './placeThumbs';

/** The width of a picture in the strip; its height is 9/16 of it. */
export const STRIP_THUMB_PX = 96;
/** The room a connector's box keeps either side of its line, for the stroke. */
const LINE_ROOM_PX = 1;

/** A picture's length along the (standing) scale: its height, 9/16 of its width. */
export function thumbAlongPx(thumbPx: number): number {
  return (thumbPx * 9) / 16;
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
  thumbPx: number,
): PlacedThumb[] {
  const along = thumbAlongPx(thumbPx);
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
  /** A picture's width: `STRIP_THUMB_PX`, or where the strip has the room, wider. */
  thumbPx?: number;
  /**
   * A phone held upright: each picture is an event card, the picture and its words beside it (the
   * kind, the time, how long), one button as high as the picture.
   */
  cards?: boolean;
  /** The playhead's moment: the card whose event it lies in is the current one. */
  playheadMs?: number | null;
}

/**
 * The strip of event pictures beside the scroller's scale, on its right. One picture per group of events, level with its earliest event's mark, never overlapping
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
  cameraName,
  clock,
  leadInMs,
  onPlay,
  stripRef,
  gestures,
  onClickCapture,
  thumbPx = STRIP_THUMB_PX,
  cards = false,
  playheadMs = null,
}: EventStripProps) {
  return (
    <div
      ref={stripRef}
      {...gestures}
      onClickCapture={onClickCapture}
      className={styles.pictureStrip}
      data-testid="event-strip"
      role="group"
      aria-label="Event pictures"
    >
      {placed.map((thumb) => {
        const play = () => {
          onPlay(playFromMs(Date.parse(thumb.event.start), leadInMs), thumb.event);
        };
        if (cards)
          return (
            <Card
              key={thumb.event.id}
              thumb={thumb}
              thumbPx={thumbPx}
              inset={inset}
              cameraName={cameraName}
              clock={clock}
              playheadMs={playheadMs}
              onPlay={play}
            />
          );
        return (
          <Thumb
            key={thumb.event.id}
            thumb={thumb}
            thumbPx={thumbPx}
            length={height}
            inset={inset}
            cameraName={nameOf(cameraName, thumb.event)}
            named={namesEach(cameraName)}
            clock={clock}
            onPlay={play}
          />
        );
      })}
    </div>
  );
}

/**
 * The line from a mark to the middle of its picture, straight across the gutter between the scale
 * and the pictures (the picture is always level with its mark). A plain line, drawn in a box a stroke's room either side of it: a box with
 * no height draws nothing.
 */
function Connector({ thumb, inset }: { thumb: PlacedThumb; inset: number }) {
  const from = thumb.markAlong + inset - LINE_ROOM_PX;
  // Down from the scale's top (now).
  const box: CSSProperties = { top: from, height: 2 * LINE_ROOM_PX };
  const at = String(LINE_ROOM_PX);
  const line = { x1: '0', y1: at, x2: '100%', y2: at };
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
  // along it from the point that keeps it within the strip's length (its top end at that end of
  // the scale, its middle in the middle).
  const tall = (thumbPx * 9) / 16;
  const half = tall / 2;
  const room = length - 2 * half;
  const toward = room > 0 ? Math.min(1, Math.max(0, (along - half) / room)) : 0.5;
  const origin = `${String(Math.round(toward * 100))}%`;
  const style: CSSProperties = { top: along + inset - tall / 2, transformOrigin: `0 ${origin}` };
  const more =
    hidden > 0 ? `, and ${String(hidden)} more ${hidden === 1 ? 'event' : 'events'} here` : '';
  return (
    <>
      <Connector thumb={thumb} inset={inset} />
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
          minuteWords={(ms) => clock.minute(ms)}
          preview={preview.clip}
          overlaid
          className={styles.pictureThumbStill}
        />
        {/*
         * The kind on its picture, at the top left, only where the scale does not show it: events
         * of more than one kind, or a fold behind a count pill.
         */}
        {thumb.badge && <KindPictureBadge source={event.source} kind={event.kind} />}
        {hidden > 0 && (
          <span className={styles.pictureMore} aria-hidden="true">
            +{hidden}
          </span>
        )}
      </button>
    </>
  );
}

/** True while `atMs` lies in the event: from its start to its end, or on while it has not ended. */
function holds(event: BoxEventModel, atMs: number): boolean {
  const end = event.end === null ? Number.POSITIVE_INFINITY : Date.parse(event.end);
  return Date.parse(event.start) <= atMs && atMs <= end;
}

/**
 * An event card of a phone's strip: the picture, and beside it its words, the kind's glyph and
 * name, the time to the second and how long it lasted (on the grid, whose camera too); a fold of
 * several says how many and their kinds' glyphs instead. One button, as high as its picture: a tap
 * anywhere on it plays from the start less the pre-roll, as a picture's press does. The card the
 * playhead lies in is the current one (`aria-current`), marked as a list marks its current item.
 */
function Card({
  thumb,
  thumbPx,
  inset,
  cameraName,
  clock,
  playheadMs,
  onPlay,
}: {
  thumb: PlacedThumb;
  thumbPx: number;
  inset: number;
  cameraName: CameraNaming;
  clock: ZoneClock;
  playheadMs: number | null;
  onPlay: () => void;
}) {
  const { event, along, events } = thumb;
  const still = useEventStill(event);
  const preview = useHoverPreview(event);
  const startMs = Date.parse(event.start);
  const time = clock.clock(startMs);
  const look = kindLook(event.source, event.kind);
  const fold = events.length > 1;
  // A fold's kinds, each once, by their pictogram as the scale tells them apart.
  const looks = [
    ...new Map(
      events.map((one) => {
        const each = kindLook(one.source, one.kind);
        return [each.icon, each] as const;
      }),
    ).values(),
  ];
  const named = namesEach(cameraName);
  const cameras = [...new Set(events.map((one) => nameOf(cameraName, one)))].join(', ');
  const length = durationWords(startMs, event.end === null ? null : Date.parse(event.end));
  const current = playheadMs !== null && events.some((one) => holds(one, playheadMs));
  const what = fold ? `${String(events.length)} events` : look.label;
  const on = named ? ` on ${cameras}` : '';
  const label = fold
    ? `${what}${on}, from ${time}. Play`
    : `${what}${on} at ${time}, ${length}. Play`;
  const style: CSSProperties = { top: along + inset - thumbAlongPx(thumbPx) / 2 };
  return (
    <>
      <Connector thumb={thumb} inset={inset} />
      <button
        type="button"
        className={styles.pictureCard}
        style={style}
        data-testid="event-thumb"
        data-event-thumb=""
        data-card=""
        data-hidden={thumb.hidden > 0 ? thumb.hidden : undefined}
        aria-current={current ? 'true' : undefined}
        aria-label={label}
        onClick={onPlay}
        {...preview.handlers}
      >
        <span className={styles.pictureCardPicture}>
          {/* The card writes the time beside its picture: no chip on it. */}
          <StillImage
            cameraName={nameOf(cameraName, event)}
            time={time}
            still={still}
            words={(ms) => clock.clock(ms)}
            minuteWords={(ms) => clock.minute(ms)}
            preview={preview.clip}
            timeChip={false}
            overlaid
            className={styles.pictureThumbStill}
          />
        </span>
        <span className={styles.pictureCardWords} data-testid="event-card-words">
          <span className={styles.pictureCardKind}>
            {!fold && <EventGlyph look={look} />}
            <span className={styles.pictureCardName}>{what}</span>
          </span>
          {/* A fold's kinds go on a line of their own, so "3 events" is never cut short. */}
          {fold && (
            <span className={styles.pictureCardKinds}>
              {looks.map((each) => (
                <EventGlyph key={each.icon} look={each} />
              ))}
            </span>
          )}
          {named && <span className={styles.pictureCardCamera}>{cameras}</span>}
          <time className={styles.pictureCardLine} dateTime={event.start}>
            {time}
          </time>
          {!fold && <span className={styles.pictureCardLine}>{length}</span>}
        </span>
      </button>
    </>
  );
}
