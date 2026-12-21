import { ImageOff, VideoOff } from 'lucide-react';
import { useRef } from 'react';
import { Icon } from '../components/Icon';
import { Skeleton } from '../components/Skeleton';
import { cx } from '../components/cx';
import { formatClock } from '../time/boxTime';
import type { PreviewClip } from './hoverPreview';
import { PreviewVideo } from './PreviewVideo';
import { stillTimeOf } from './stills';
import { useStill } from './useStill';
import styles from './StillImage.module.css';

export interface StillImageProps {
  /** The camera's name, shown on the empty slot. */
  cameraName: string;
  /** The moment in words (`3:05:12 PM`), shown on the empty slot. */
  time: string;
  /**
   * The still to ask for: its address (`footageStillUrl`), the moment it was asked at
   * (`stillMomentOf`) and, for an event's picture, the event's start, which its time chip shows.
   * Without it the slot keeps its empty state.
   */
  still?: { url: string; atMs: number; eventMs?: number };
  /** How the picture's moment is said in its time chip; the clock with seconds by default. */
  words?: (ms: number) => string;
  /**
   * The chip's words on a small picture (narrower than `--size-alert-picture`): the time to the
   * minute, so that the chip covers less of it; its title and spoken words keep `words`.
   * The box's clock by default; a caller that names `words`
   * names this too, or its chip keeps `words` at every size.
   */
  minuteWords?: (ms: number) => string;
  /**
   * Every picture shows its time in a chip at its bottom right. Only a screen that writes the
   * time right under the picture leaves it out (the Alert strip), with `false`.
   */
  timeChip?: boolean;
  /**
   * The event's clip while its hover preview plays (`useHoverPreview`): a muted loop over the
   * picture, the still staying under it until its first frame. Only over a picture.
   */
  preview?: PreviewClip | null;
  /**
   * The caller lays its own chips on the picture's corners (a kind badge at the top left, "+N" at
   * the top right), or writes the camera and the time beside it. With no picture the slot then draws as a picture does: a quiet surface, one
   * muted glyph in the middle and the time chip at the bottom right, and no words, which would run
   * under the chips. The words stay its accessible name.
   */
  overlaid?: boolean;
  /**
   * The slot's shape: a frame's 16:9 by default. A cut-out of a frame that is not a frame's shape
   * (a plate read's crop, `4 / 1`) gives its own, so it is never cut; a list of them still never jumps.
   */
  aspect?: string;
  className?: string;
}

/** The slot of a picture is always 16:9, whatever it holds, so that a list never jumps. */
export const STILL_ASPECT_RATIO = '16 / 9';

const NO_RECORDING = 'No recording at this time';

const clockWords = (ms: number) => formatClock(ms, { seconds: true });
const clockMinute = (ms: number) => formatClock(ms);

/**
 * The slot of a result's picture: the box's JPEG of the moment once it is there; a skeleton while
 * it is on its way; and whenever there is none, the camera's name and the time at the picture's size, so that a list
 * never jumps. It shows no codec message; only a moment with no recording says so. A slot narrower
 * than 96 px (a face, a member's picture) shows a glyph in their place, never words cut to a
 * letter or two; the words stay its name (PR 467).
 * Every picture shows its time in one chip at its bottom right: an event's picture the event's time,
 * any other its own, with no mark; a picture of another moment than the one asked says how far in
 * the chip's title and to a screen reader. Only `timeChip={false}` leaves it out.
 * The picture names the camera and the time; the waiting slot is decorative (the row or the card
 * around it says the same in words).
 */
export function StillImage({
  cameraName,
  time,
  still,
  words,
  minuteWords,
  timeChip = true,
  preview = null,
  overlaid = false,
  aspect = STILL_ASPECT_RATIO,
  className,
}: StillImageProps) {
  const slot = useRef<HTMLSpanElement>(null);
  const result = useStill(still?.url ?? null, slot);
  const style = { aspectRatio: aspect };

  if (result?.kind === 'picture' && still) {
    const said = words ?? clockWords;
    const minute = minuteWords ?? (words === undefined ? clockMinute : null);
    const shown = timeChip ? stillTimeOf(result, still.atMs, said, still.eventMs) : null;
    return (
      <span
        ref={slot}
        className={cx(styles.slot, styles.stillPicture, className)}
        style={style}
        data-still="picture"
      >
        <img
          className={styles.stillImage}
          src={result.url}
          alt={`${cameraName} at ${time}`}
          decoding="async"
          draggable={false}
        />
        {preview !== null && <PreviewVideo clip={preview} />}
        {shown !== null && (
          // The time alone, in a chip at the bottom right; the whole sentence, with how far a
          // picture of another moment is, is its title and is said to a screen reader.
          <span
            className={styles.stillCaption}
            title={shown.sentence}
            data-still-caption=""
            data-still-off={shown.offMs === null ? undefined : ''}
            data-still-minute={minute === null ? undefined : ''}
          >
            <span className="sr-only">{shown.sentence}</span>
            <span className={styles.stillTimeShown} aria-hidden="true">
              <span className={styles.stillTimeWords}>{said(shown.shownMs)}</span>
              {minute !== null && (
                <span className={styles.stillTimeMinute}>{minute(shown.shownMs)}</span>
              )}
            </span>
          </span>
        )}
      </span>
    );
  }

  if (still && result === null) {
    // On its way: a skeleton at the picture's size (design-system README › Skeleton).
    return (
      <span
        ref={slot}
        className={cx(styles.slot, styles.stillLoading, className)}
        style={style}
        data-still="loading"
        aria-hidden="true"
      >
        <Skeleton shape="block" width="100%" height="100%" />
      </span>
    );
  }

  const none = result?.kind === 'none' && result.reason === 'no-recording';
  // A picture's corners belong to its caller's chips: the empty slot keeps its time in the
  // picture's chip, said as on a picture (to the minute when small), and writes nothing else.
  const chipMs = still ? (still.eventMs ?? still.atMs) : null;
  const minute = minuteWords ?? (words === undefined ? clockMinute : null);
  return (
    <span
      ref={slot}
      className={cx(styles.slot, overlaid && styles.stillOverlaid, className)}
      style={style}
      data-still={none ? 'none' : 'empty'}
      data-still-overlaid={overlaid ? '' : undefined}
      {...(none
        ? { role: 'img', 'aria-label': `${cameraName} at ${time}. ${NO_RECORDING}` }
        : { 'aria-hidden': true })}
    >
      {overlaid ? (
        timeChip && (
          <span
            className={styles.stillCaption}
            title={time}
            data-still-caption=""
            data-still-minute={minute === null || chipMs === null ? undefined : ''}
            aria-hidden="true"
          >
            <span className={styles.stillTimeShown}>
              <span className={styles.stillTimeWords}>
                {chipMs === null ? time : (words ?? clockWords)(chipMs)}
              </span>
              {minute !== null && chipMs !== null && (
                <span className={styles.stillTimeMinute}>{minute(chipMs)}</span>
              )}
            </span>
          </span>
        )
      ) : (
        <span className={styles.words} data-still-words="">
          <span className={styles.camera}>{cameraName}</span>
          <span className={styles.time}>{time}</span>
          {none && <span className={styles.stillReason}>{NO_RECORDING}</span>}
        </span>
      )}
      {/* Under 96 px (or with the caller's chips, at any size) the glyph takes the words' place. */}
      <span className={styles.glyph} data-still-glyph="" aria-hidden="true">
        <Icon icon={none ? VideoOff : ImageOff} size="sm" />
      </span>
    </span>
  );
}
