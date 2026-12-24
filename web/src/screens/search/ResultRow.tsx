import { Ellipsis } from 'lucide-react';
import { useCallback, useRef, useState, type ReactNode } from 'react';
import type { EventHit } from '../../api/types';
import { cx } from '../../components/cx';
import { Icon } from '../../components/Icon';
import { EventGlyph } from '../../events/EventGlyph';
import { playFromMs, useEventLeadIn } from '../../events/playFrom';
import { isDrawnSource, kindLook } from '../../events/eventKinds';
import type { PreviewClip } from '../../search/hoverPreview';
import { StillImage } from '../../search/StillImage';
import { growHandlers, hoverGrowth } from '../../search/hoverGrowth';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { HitRead } from '../../modules/ModuleSearchFilters';
import { formatClock } from '../../time/boxTime';
import { liveHref } from '../liveAddress';
import { useDismiss } from '../useDismiss';
import {
  accessOf,
  asksPicture,
  durationWords,
  emptyGlyphOf,
  keptObjectOf,
  endedWords,
  kindWords,
  shortNoPlay,
  type ResultAccess,
} from './searchWords';
import styles from './search.module.css';

export interface ResultProps {
  hit: EventHit;
  cameraName: string;
  onOpen: (hit: EventHit) => void;
  /** After the kind: "Camera status" or "Server"; null for the camera's alarms (`kindTag`). */
  tag: string | null;
  /** It came in after the search was shown: it plays a short arrival. */
  fresh?: boolean;
  /** It is the one playing in the Events page's player pane (`aria-current`). */
  selected?: boolean;
  /**
   * Why a ranked result is there: one line under the facts, drawn by the module that
   * ranked it ("Red top, strong 0.91"). Absent on the newest-first results.
   */
  reason?: ReactNode;
}

/** The slot at the left of a row: the picture's, or a plain box where there is no picture to ask for. */
export function Slot({
  hit,
  access,
  cameraName,
  preview = null,
}: {
  hit: EventHit;
  access: ResultAccess;
  cameraName: string;
  /** The event's clip while its hover preview plays (`useHoverPreview`). */
  preview?: PreviewClip | null;
}) {
  const keptOf = keptObjectOf(hit);
  const still = useEventStill(hit.event, keptOf);
  const plays = access === 'play';
  // The camera and the time are written beside it, so an empty slot says neither again.
  return (
    <StillImage
      cameraName={cameraName}
      time={formatClock(hit.event.start, { seconds: true })}
      {...(asksPicture(access, keptOf) && still ? { still } : {})}
      preview={preview}
      timeChip={plays}
      overlaid
      emptyGlyph={emptyGlyphOf(access)}
      className={cx(
        styles.rowPicture,
        plays && hoverGrowth.hoverGrowPicture,
        plays && hoverGrowth.hoverGrowSelf,
      )}
    />
  );
}

/** The text of a result: camera and time, what and from which source, and how long. */
function Facts({
  hit,
  cameraName,
  access,
  tag,
}: {
  hit: EventHit;
  cameraName: string;
  access: ResultAccess;
  tag: string | null;
}) {
  const { event } = hit;
  // A glyph is the look of a timeline mark: the camera's alarms and Bullseye's detections have one,
  // Bullseye's plain motion does not.
  const look = isDrawnSource(event.source) ? kindLook(event.source, event.kind) : null;
  const start = Date.parse(event.start);
  const note = shortNoPlay(access);
  return (
    <span className={styles.rowText}>
      <span className={styles.rowTitle}>
        <span className={styles.rowCamera}>
          {event.cameraId === null ? 'The server' : cameraName}
        </span>{' '}
        <time dateTime={event.start}>{formatClock(start, { seconds: true })}</time>
      </span>
      <span className={styles.rowKind}>
        {/* A status report or a server event has no mark: the same room keeps the kinds in line. */}
        {look ? (
          <EventGlyph look={look} />
        ) : (
          <span className={styles.glyphRoom} aria-hidden="true" />
        )}
        <span className={styles.kind}>{kindWords(event.kind)}</span>{' '}
        {tag !== null && <span className={styles.source}>{tag}</span>}
      </span>
      <span className={styles.rowDuration}>
        {durationWords(start, event.end === null ? null : Date.parse(event.end))}
        {endedWords(event) !== null && (
          <span className={styles.rowNote}>, {endedWords(event)}</span>
        )}
        {note !== null && <span className={styles.rowNote}>, {note}</span>}
      </span>
      <HitRead hit={hit} cameraName={cameraName} place="row" />
    </span>
  );
}

const MENU_HEIGHT_PX = 64;

/** The pixels between an element and the bottom of what clips it: its scrolling parent, or the window. */
function roomBelow(element: HTMLElement): number {
  let bottom = window.innerHeight;
  for (let at = element.parentElement; at; at = at.parentElement) {
    const { overflowY } = getComputedStyle(at);
    if (overflowY === 'auto' || overflowY === 'scroll') {
      bottom = Math.min(bottom, at.getBoundingClientRect().bottom);
    }
  }
  return bottom - element.getBoundingClientRect().bottom;
}

/** The "More" menu of a row: what else can be done with a result. */
function More({ hit, name }: { hit: EventHit; name: string }) {
  const [open, setOpen] = useState(false);
  // "Open in timeline" plays from the box's lead-in, as every way into an event does.
  const leadInMs = useEventLeadIn();
  // Near the end of the scrolling list the menu would be cut off below: it opens above its button then.
  const [above, setAbove] = useState(false);
  const root = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const close = useCallback((byKeyboard: boolean) => {
    setOpen(false);
    if (byKeyboard) button.current?.focus();
  }, []);
  useDismiss(open, root, close);
  const { event } = hit;
  if (event.cameraId === null) return null;
  return (
    <span ref={root} className={styles.more}>
      <button
        ref={button}
        type="button"
        className={styles.moreButton}
        aria-label={name}
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => {
          if (!open && button.current) setAbove(roomBelow(button.current) < MENU_HEIGHT_PX);
          setOpen((last) => !last);
        }}
      >
        <Icon icon={Ellipsis} />
      </button>
      {open && (
        <ul role="menu" aria-label={name} className={cx(styles.menu, above && styles.menuAbove)}>
          <li role="none">
            <a
              role="menuitem"
              className={styles.menuItem}
              href={liveHref(event.cameraId, playFromMs(Date.parse(event.start), leadInMs))}
            >
              Open in timeline
            </a>
          </li>
        </ul>
      )}
    </span>
  );
}

/** One result on a phone: a row at least 72 px high. */
export function ResultRow({
  hit,
  cameraName,
  onOpen,
  tag,
  fresh = false,
  selected = false,
  reason,
}: ResultProps) {
  const access = accessOf(hit);
  // After a dwell on its picture (the focus: on the row), the picture loops the event's action.
  const preview = useHoverPreview(access === 'play' ? hit.event : null, {
    also: growHandlers,
    pointerOn: 'picture',
  });
  const open = () => {
    onOpen(hit);
  };
  return (
    <li
      className={cx(styles.row, hoverGrowth.hoverGrowLayer, fresh && styles.fresh)}
      data-event-id={hit.event.id}
      data-fresh={fresh || undefined}
      data-reason={reason === undefined ? undefined : true}
      aria-current={selected || undefined}
    >
      {access === 'no-camera' ? (
        <div className={styles.rowBody}>
          <Slot hit={hit} access={access} cameraName={cameraName} />
          <Facts hit={hit} cameraName={cameraName} access={access} tag={tag} />
        </div>
      ) : (
        <button
          type="button"
          // Its picture grows under the pointer, or with the focus, fitted to the list's visible box.
          className={cx(styles.rowBody, hoverGrowth.hoverGrowFocusHost)}
          onClick={open}
          {...preview.handlers}
        >
          <Slot hit={hit} access={access} cameraName={cameraName} preview={preview.clip} />
          <Facts hit={hit} cameraName={cameraName} access={access} tag={tag} />
        </button>
      )}
      {access === 'play' && (
        <More
          hit={hit}
          name={`More for ${kindWords(hit.event.kind)}, ${cameraName} at ${formatClock(hit.event.start, { seconds: true })}`}
        />
      )}
      {/* A line of its own under the row, beside the press: its (i) is a button of its own. */}
      {reason !== undefined && <div className={styles.reason}>{reason}</div>}
    </li>
  );
}
