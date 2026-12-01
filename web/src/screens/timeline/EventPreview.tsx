import { useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { createPortal } from 'react-dom';
import type { BoxEventModel } from '../../api/types';
import { EventGlyph } from '../../events/EventGlyph';
import { kindLook } from '../../events/eventKinds';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import { durationWords } from '../search/searchWords';
import { useStageZoom } from '../useStageZoom';
import type { Point, Size } from '../../video/zoom';
import type { ZoneClock } from '../zoneClock';
import { nameOf, namesEach, type CameraNaming } from './cameraNaming';
import styles from './eventPictures.module.css';

const EDGE_PX = 8;
const GAP_PX = 6;
/** The still zooms by itself; a double tap stays the press that plays (the grid's way). */
const NO_CENTERING: RefObject<((point: Point) => void) | null> = { current: null };

interface EventPreviewProps {
  id: string;
  /** The events of the mark, newest first: the picture is of the first; a fold says how many more. */
  events: readonly BoxEventModel[];
  cameraName: CameraNaming;
  clock: ZoneClock;
  /** The mark it shows for: it sits beside it, wherever there is room. */
  anchor: HTMLElement;
  /** A press on it plays the event from its start less the pre-roll. */
  onPlay: (event: BoxEventModel) => void;
  onPointerEnter: () => void;
  onPointerLeave: () => void;
}

/**
 * What hovering, focusing or long-pressing a mark shows: the event's still (`stillMomentOf`, as
 * search and push notifications show it), its kind, its time and how long it lasted. It is a
 * preview, not a dialog: it takes no focus, and a press on it plays the event. Pressing the mark
 * still opens the dialog with "Play from here" for the keyboard and for a fold of several events.
 */
export function EventPreview(props: EventPreviewProps) {
  const [first] = props.events;
  return first ? <Preview {...props} first={first} /> : null;
}

function Preview({
  first,
  id,
  events,
  cameraName,
  clock,
  anchor,
  onPlay,
  onPointerEnter,
  onPointerLeave,
}: EventPreviewProps & { first: BoxEventModel }) {
  const card = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<{ top: number; left: number } | null>(null);
  const still = useEventStill(first);
  // The still pinches to zoom (Ctrl+wheel with a mouse), as a tile of the grid does: in the
  // installed app the page itself does not zoom (pinchGuard.ts), and a still is worth a closer
  // look. A press still plays the event; a pinch is not a press.
  const { picture, layer } = useStageZoom<HTMLSpanElement>(
    true,
    NO_CENTERING,
    (): Size | null => {
      const image: HTMLImageElement | null | undefined = card.current?.querySelector('img');
      return image && image.naturalWidth > 0
        ? { width: image.naturalWidth, height: image.naturalHeight }
        : null;
    },
    'cover',
    'grid',
  );

  useLayoutEffect(() => {
    const mark = anchor.getBoundingClientRect();
    const box = card.current?.getBoundingClientRect();
    if (!box) return;
    const width = window.innerWidth;
    const height = window.innerHeight;
    const clampTop = (top: number) =>
      Math.max(EDGE_PX, Math.min(top, height - box.height - EDGE_PX));
    const clampLeft = (left: number) =>
      Math.max(EDGE_PX, Math.min(left, width - box.width - EDGE_PX));
    const middleY = mark.top + mark.height / 2 - box.height / 2;
    const middleX = mark.left + mark.width / 2 - box.width / 2;
    // Beside the mark where there is room (left of a scroller at the right, right of one at the
    // left), else above or under it (a scale on its side).
    if (mark.left - GAP_PX - box.width >= EDGE_PX) {
      setPlace({ top: clampTop(middleY), left: mark.left - GAP_PX - box.width });
    } else if (mark.right + GAP_PX + box.width <= width - EDGE_PX) {
      setPlace({ top: clampTop(middleY), left: mark.right + GAP_PX });
    } else if (mark.top - GAP_PX - box.height >= EDGE_PX) {
      setPlace({ top: mark.top - GAP_PX - box.height, left: clampLeft(middleX) });
    } else {
      setPlace({ top: clampTop(mark.bottom + GAP_PX), left: clampLeft(middleX) });
    }
  }, [anchor]);

  const look = kindLook(first.source, first.kind);
  const startMs = Date.parse(first.start);
  const endMs = first.end === null ? null : Date.parse(first.end);
  const more = events.length - 1;
  const time = clock.clock(startMs);
  const name = nameOf(cameraName, first);

  return createPortal(
    <div
      ref={card}
      id={id}
      role="tooltip"
      className={styles.preview}
      data-testid="event-preview"
      style={place ?? { top: 0, left: 0, opacity: 0 }}
      onPointerEnter={onPointerEnter}
      onPointerLeave={onPointerLeave}
    >
      {/* Not a stop of its own: the mark is the stop, and Enter on it opens the dialog. */}
      <button
        type="button"
        tabIndex={-1}
        className={styles.previewPlay}
        aria-label={
          namesEach(cameraName)
            ? `Play ${look.label} on ${name} at ${time}`
            : `Play ${look.label} at ${time}`
        }
        onClick={() => {
          onPlay(first);
        }}
      >
        <span ref={picture} className={styles.previewZoom} data-zoomable="">
          <span ref={layer} className={styles.previewZoomLayer}>
            <StillImage
              cameraName={name}
              time={time}
              still={still}
              words={(ms) => clock.clock(ms)}
              minuteWords={(ms) => clock.minute(ms)}
              className={styles.previewStill}
            />
          </span>
        </span>
        <span className={styles.previewKind}>
          <EventGlyph look={look} /> {look.label}
          {more > 0 && <span className={styles.previewMore}> and {more} more</span>}
        </span>
        {/* On the grid's timeline the marks are several cameras': the preview says whose. */}
        {namesEach(cameraName) && (
          <span className={styles.previewCamera} data-testid="preview-camera">
            {name}
          </span>
        )}
        <span className={styles.previewTime}>
          <time dateTime={first.start}>{clock.full(startMs)}</time>, {durationWords(startMs, endMs)}
        </span>
      </button>
    </div>,
    document.body,
  );
}
