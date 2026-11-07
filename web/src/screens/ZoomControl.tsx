import { Minus, Plus, X, ZoomIn } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState, useSyncExternalStore } from 'react';
import { Icon } from '../components/Icon';
import { Slider } from '../components/Slider';
import { MAX_SCALE, MIN_SCALE, levelText } from '../video/zoom';
import type { ZoomStore } from '../video/zoomStore';
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

/** How long a level must stay before it is said: a wheel turn makes many in a second. */
export const ANNOUNCE_DEBOUNCE_MS = 400;

/** The slider is on a logarithmic scale, so that every step feels like the same amount of zoom. */
const LOG_MAX = Math.log2(MAX_SCALE);

export interface ZoomControlProps {
  name: string;
  store: ZoomStore;
  /** Says a change in the grid's polite region. */
  announce?: (text: string) => void;
  /** True where the camera also has a lens to zoom (PTZ): the tooltip then says this is the digital zoom. */
  digital?: boolean;
}

/**
 * The magnifier of the control bar: a small popover with − / a slider / + / Reset and the
 * level. The level is said politely after it has settled for a moment, wherever it was changed
 * (the wheel, the keys, a pinch or this popover).
 */
export function ZoomControl({ name, store, announce, digital = false }: ZoomControlProps) {
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const scale = useSyncExternalStore(store.subscribe, () => store.get().scale);
  const level = levelText(scale);

  const close = useCallback((byKeyboard: boolean) => {
    setOpen(false);
    if (byKeyboard) trigger.current?.focus();
  }, []);
  useDismiss(open, root, close);

  const said = useRef(level);
  // The announcer comes new with every render of the grid; the timer must not restart for it.
  const say = useRef(announce);
  useEffect(() => {
    say.current = announce;
  }, [announce]);
  useEffect(() => {
    if (said.current === level) return;
    const timer = setTimeout(() => {
      said.current = level;
      say.current?.(`${name}: zoom ${level}.`);
    }, ANNOUNCE_DEBOUNCE_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [level, name]);

  return (
    <span ref={root} className={styles.zoomControl}>
      <button
        ref={trigger}
        type="button"
        className={styles.stageButton}
        aria-label="Zoom"
        title={`${digital ? 'Digital zoom' : 'Zoom'}, ${level}`}
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        data-zoomed={scale > MIN_SCALE ? '' : undefined}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <Icon icon={ZoomIn} />
      </button>
      {open && (
        <section id={panelId} aria-label="Zoom" className={styles.zoomPanel}>
          <button
            type="button"
            className={styles.stageButton}
            aria-label="Zoom out"
            title="Zoom out"
            disabled={scale <= MIN_SCALE}
            onClick={() => {
              store.step(false);
            }}
          >
            <Icon icon={Minus} />
          </button>
          <Slider
            label="Zoom level"
            layout="inline"
            className={styles.zoomSlider}
            min={0}
            max={LOG_MAX}
            step={0.01}
            value={Math.log2(scale)}
            formatValue={() => level}
            onChange={(position) => {
              store.zoomAt(2 ** position);
            }}
          />
          <button
            type="button"
            className={styles.stageButton}
            aria-label="Zoom in"
            title="Zoom in"
            disabled={scale >= MAX_SCALE}
            onClick={() => {
              store.step(true);
            }}
          >
            <Icon icon={Plus} />
          </button>
          <button
            type="button"
            className={styles.zoomReset}
            disabled={scale <= MIN_SCALE}
            onClick={() => {
              store.reset();
            }}
          >
            Reset
          </button>
        </section>
      )}
    </span>
  );
}

/**
 * The map in the corner of the picture while it is zoomed: the whole frame in outline and a
 * rectangle for the part in view. Pressing or dragging on it moves the picture. Pointer only:
 * the arrow keys do the same for the keyboard.
 */
export function ZoomMinimap({
  store,
  compact = false,
}: {
  store: ZoomStore;
  /** A tile of the grid: smaller, and seen only while the tile is pointed at or holds the focus. */
  compact?: boolean;
}) {
  useSyncExternalStore(store.subscribe, store.get);
  const view = store.get();
  const map = useRef<HTMLDivElement>(null);
  if (view.scale <= MIN_SCALE) return null;
  const visible = store.visible();
  const content = store.content();
  const aspect = content.width > 0 && content.height > 0 ? content.width / content.height : 16 / 9;

  const moveTo = (event: { clientX: number; clientY: number }) => {
    const rect = map.current?.getBoundingClientRect();
    if (!rect || rect.width === 0 || rect.height === 0) return;
    store.centerOn({
      x: Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width)),
      y: Math.min(1, Math.max(0, (event.clientY - rect.top) / rect.height)),
    });
  };

  return (
    <div
      ref={map}
      className={styles.zoomMinimap}
      data-testid="zoom-minimap"
      data-compact={compact ? '' : undefined}
      aria-hidden="true"
      // Sized by the longer side, the other follows the picture's shape (tall ones too).
      style={{
        aspectRatio: String(aspect),
        ...(aspect >= 1
          ? { width: compact ? '4.5rem' : '9rem' }
          : { height: compact ? '4.5rem' : '9rem' }),
      }}
      onPointerDown={(event) => {
        event.stopPropagation();
        try {
          event.currentTarget.setPointerCapture(event.pointerId);
        } catch {
          // The drag then ends when the pointer leaves the map.
        }
        moveTo(event);
      }}
      onPointerMove={(event) => {
        if (event.buttons === 0 && event.pointerType === 'mouse') return;
        moveTo(event);
      }}
    >
      <div
        className={styles.zoomViewport}
        data-testid="zoom-viewport"
        style={{
          left: `${visible.x * 100}%`,
          top: `${visible.y * 100}%`,
          width: `${visible.width * 100}%`,
          height: `${visible.height * 100}%`,
        }}
      />
    </div>
  );
}

/**
 * The corner badge of a zoomed tile in the grid (Task 76) and of the event player's picture: the level, "LQ" where the tile could
 * not be given the main stream for it, and a button that puts the tile back to 1×. It subscribes
 * itself, so the tile does not render with every turn of the wheel.
 */
export function ZoomBadge({
  store,
  name,
  lowQuality,
  fallback,
}: {
  store: ZoomStore;
  name: string;
  /** The tile stays on the sub stream although it is zoomed (no place was free for main). */
  lowQuality: boolean;
  /**
   * The live stream fell back: the stream on screen ("LQ") and why. Said here while the badge
   * stands, in place of the tile's own fallback badge in the same corner.
   */
  fallback?: { text: string; reason: string };
}) {
  const scale = useSyncExternalStore(store.subscribe, () => store.get().scale);
  if (scale <= MIN_SCALE) return null;
  return (
    <div className={styles.zoomBadge} data-testid="zoom-badge">
      <span>{levelText(scale)}</span>
      {lowQuality ? (
        <span title="No place was free for the main stream: this tile stays on the sub stream">
          LQ
        </span>
      ) : (
        fallback && (
          <span role="img" title={fallback.reason} aria-label={fallback.reason}>
            {fallback.text}
          </span>
        )
      )}
      <button
        type="button"
        className={styles.zoomBadgeReset}
        aria-label={`Reset zoom of ${name}`}
        onClick={(event) => {
          store.reset();
          // The badge goes with the zoom: the focus goes back to the tile (a grid's), or to the
          // picture beside the badge (the event player's).
          const tile = event.currentTarget.closest('figure');
          const picture = event.currentTarget.parentElement?.parentElement;
          (
            tile?.querySelector<HTMLElement>('[data-open]') ??
            picture?.querySelector<HTMLElement>('[data-zoomable]')
          )?.focus();
        }}
      >
        <Icon icon={X} />
      </button>
    </div>
  );
}
