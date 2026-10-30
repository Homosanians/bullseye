import { useEffect, useId, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
import { Volume2, VolumeX } from 'lucide-react';
import { Icon } from '../components/Icon';
import { TIP_CLOSE_DELAY_MS } from '../components/InfoTip';
import { cx } from '../components/cx';
import { useMediaQuery } from '../components/useMediaQuery';
import type { TileSound } from './useTileAudio';
import styles from './SpeakerButton.module.css';

/** A precise pointer (a mouse): the speaker has its volume slider. A touch screen has none. */
export const FINE_POINTER_QUERY = '(pointer: fine)';

/**
 * The slider's own height with its padding, and room to spare: under this much room above the
 * button, it opens below. It is `.popover` in SpeakerButton.module.css, 6 × --size-slider-thumb
 * (96 px) plus 2 × --space-2 (112 px), and a --space-4 (16 px) of room: change them together.
 */
const SLIDER_ROOM_PX = 128;

/** Whether the browser shows this focus (`:focus-visible`); taken as shown where it cannot say. */
function focusShown(element: Element): boolean {
  try {
    return element.matches(':focus-visible');
  } catch {
    return true;
  }
}

interface SpeakerButtonProps {
  sound: TileSound;
  reason: string | null;
  onToggle: () => void;
  /** `tile`: over the picture, in a tile's corner (the tile places it); `bar`: an icon button of the bar. */
  size?: 'tile' | 'bar';
  /**
   * The volume, 0 to 1, and its change: with a mouse, hovering or focusing the
   * button opens a vertical slider of it. At 0 the glyph is the muted one, and the tile keeps its
   * turn; raising it from 0 on a muted tile turns the sound on. Without it there is no slider.
   */
  volume?: { value: number; onChange: (value: number) => void };
}

/**
 * The speaker: "Turn sound on" while muted, "Turn sound off" while on. Unavailable sound is a
 * disabled button whose reason is its tooltip and description; a camera without sound has none.
 */
export function SpeakerButton({
  sound,
  reason,
  onToggle,
  size = 'tile',
  volume,
}: SpeakerButtonProps) {
  const reasonId = useId();
  const sliderId = useId();
  const fine = useMediaQuery(FINE_POINTER_QUERY);
  const root = useRef<HTMLSpanElement>(null);
  const [open, setOpen] = useState(false);
  const [below, setBelow] = useState(false);
  const closing = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (closing.current !== null) clearTimeout(closing.current);
    },
    [],
  );
  if (sound === 'none') return null;
  const on = sound === 'on';
  const unavailable = sound === 'unavailable';
  const described = unavailable && reason !== null;
  const level = volume?.value ?? 1;
  // Silent either way: muted, or on at no volume (which keeps the tile's turn).
  const silent = !on || level === 0;
  const slider = volume !== undefined && fine && !unavailable;

  const keepOpen = () => {
    if (closing.current !== null) {
      clearTimeout(closing.current);
      closing.current = null;
    }
    if (open) return;
    // Above the button, or below it where there is no room above: on the screen, and inside the
    // tile it stands in, which cuts off what goes past its edge.
    const node = root.current;
    const top = node?.getBoundingClientRect().top ?? Infinity;
    const edge = node?.closest('figure')?.getBoundingClientRect().top ?? 0;
    setBelow(top - Math.max(0, edge) < SLIDER_ROOM_PX);
    setOpen(true);
  };
  const closeSoon = () => {
    if (closing.current !== null) clearTimeout(closing.current);
    closing.current = setTimeout(() => {
      closing.current = null;
      setOpen(false);
    }, TIP_CLOSE_DELAY_MS);
  };

  /** Escape shuts the slider, and only the slider (a view's own Escape is not reached). */
  const closeOnEscape = (event: KeyboardEvent) => {
    if (!open || event.key !== 'Escape') return;
    event.stopPropagation();
    setOpen(false);
  };

  return (
    <span
      ref={root}
      className={styles.speaker}
      // The bar's slot of the speaker (the mute of 1j's L10b).
      data-slot={size === 'bar' ? 'speaker' : undefined}
      onPointerEnter={
        slider
          ? (event) => {
              if (event.pointerType === 'mouse') keepOpen();
            }
          : undefined
      }
      onPointerLeave={slider ? closeSoon : undefined}
      onFocus={
        slider
          ? (event) => {
              // A focus the browser shows (the keyboard's), not a tap's on a touch screen laptop.
              if (focusShown(event.target)) keepOpen();
            }
          : undefined
      }
      onBlur={
        slider
          ? (event) => {
              // The focus moving between the button and the slider keeps it open.
              if (!root.current?.contains(event.relatedTarget)) closeSoon();
            }
          : undefined
      }
    >
      <button
        type="button"
        className={cx(styles.button, styles[size])}
        aria-label={on ? 'Turn sound off' : 'Turn sound on'}
        data-on={on ? '' : undefined}
        disabled={unavailable}
        title={described ? reason : undefined}
        aria-describedby={described ? reasonId : undefined}
        aria-controls={slider && open ? sliderId : undefined}
        onClick={onToggle}
        onKeyDown={closeOnEscape}
      >
        <Icon icon={silent ? VolumeX : Volume2} />
        {described ? (
          <span id={reasonId} className="sr-only">
            {reason}
          </span>
        ) : null}
      </button>
      {slider && open && (
        <span className={styles.popover} data-below={below ? '' : undefined}>
          <input
            id={sliderId}
            type="range"
            className={styles.volume}
            aria-label="Volume"
            min={0}
            max={100}
            step={5}
            value={Math.round(level * 100)}
            aria-valuetext={`${String(Math.round(level * 100))}%`}
            style={{ '--ratio': level } as CSSProperties}
            onKeyDown={closeOnEscape}
            onChange={(event) => {
              const next = Number(event.currentTarget.value) / 100;
              const raised = level === 0 && next > 0;
              volume.onChange(next);
              // Raised from nothing on a muted tile: that is asking for sound.
              if (raised && sound === 'muted') onToggle();
            }}
          />
        </span>
      )}
    </span>
  );
}
