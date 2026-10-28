import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type FocusEvent,
  type MouseEvent,
  type PointerEvent,
} from 'react';
import type { BoxEventModel } from '../../api/types';

/** The id of the one preview on the page: the mark it shows for names it (`aria-describedby`). */
export const PREVIEW_ID = 'event-mark-preview';
/** A pointer rests this long on a mark before its preview shows. */
export const PREVIEW_DELAY_MS = 250;
/** The preview stays this long after the pointer leaves, so that it can be reached and pressed. */
export const PREVIEW_LINGER_MS = 150;
/** A touch held this long on a mark without moving shows its preview (a phone has no hover). */
export const LONG_PRESS_MS = 500;
/** A touch that moves further than this is a pan, not a long press. */
const LONG_PRESS_SLOP_PX = 8;

export interface PreviewState {
  key: string;
  events: BoxEventModel[];
  anchor: HTMLElement;
  /** Shown by a long press: it stays until a press elsewhere, as there is no pointer to leave. */
  pinned: boolean;
}

type Timer = ReturnType<typeof setTimeout>;

/**
 * Whether the last input was a key: a focus that follows one shows the preview, a focus that
 * follows a press does not (the press opens the dialog). Watched once, for the whole page.
 */
let byKeyboard = false;
let watching = false;
function watchModality() {
  if (watching || typeof document === 'undefined') return;
  watching = true;
  document.addEventListener(
    'keydown',
    () => {
      byKeyboard = true;
    },
    true,
  );
  document.addEventListener(
    'pointerdown',
    () => {
      byKeyboard = false;
    },
    true,
  );
}

/**
 * When a mark's preview shows: after a pointer rests on it, when the keyboard focuses it, or after
 * a long press on a touch screen. It goes when the pointer leaves both the mark and the preview,
 * on blur, on Escape, on a press elsewhere, and when the scale moves (`closeKey`).
 */
export function usePreview(closeKey: string) {
  const [state, setState] = useState<PreviewState | null>(null);
  const current = useRef<PreviewState | null>(null);
  const showTimer = useRef<Timer | null>(null);
  const hideTimer = useRef<Timer | null>(null);
  const press = useRef<{ timer: Timer; stop: () => void } | null>(null);
  /** A long press showed the preview: the click that ends it opens nothing. */
  const swallow = useRef(false);
  const [seenKey, setSeenKey] = useState(closeKey);

  const set = useCallback((next: PreviewState | null) => {
    current.current = next;
    setState(next);
  }, []);
  const clearTimers = useCallback(() => {
    if (showTimer.current !== null) clearTimeout(showTimer.current);
    if (hideTimer.current !== null) clearTimeout(hideTimer.current);
    showTimer.current = null;
    hideTimer.current = null;
  }, []);
  const cancelPress = useCallback(() => {
    press.current?.stop();
    press.current = null;
  }, []);
  const hide = useCallback(() => {
    clearTimers();
    set(null);
  }, [clearTimers, set]);
  const keep = useCallback(() => {
    if (hideTimer.current !== null) clearTimeout(hideTimer.current);
    hideTimer.current = null;
  }, []);
  const leave = useCallback(() => {
    if (current.current?.pinned) return;
    keep();
    hideTimer.current = setTimeout(() => {
      hideTimer.current = null;
      set(null);
    }, PREVIEW_LINGER_MS);
  }, [keep, set]);

  if (seenKey !== closeKey) {
    setSeenKey(closeKey);
    if (state !== null) setState(null);
  }
  // What the handlers read: the preview as it was last drawn.
  useEffect(() => {
    current.current = state;
  });

  // Escape closes it; a press outside the preview and its mark closes one a long press pinned.
  useEffect(() => {
    if (state === null) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') hide();
    };
    const onPointer = (event: globalThis.PointerEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (state.anchor.contains(target)) return;
      if (document.getElementById(PREVIEW_ID)?.contains(target)) return;
      hide();
    };
    document.addEventListener('keydown', onKey);
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [state, hide]);

  useEffect(watchModality, []);

  useEffect(
    () => () => {
      clearTimers();
      press.current?.stop();
    },
    [clearTimers],
  );

  const handlers = (key: string, events: BoxEventModel[]) => ({
    onPointerEnter: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerType === 'touch') return;
      keep();
      if (current.current?.key === key) return;
      const anchor = event.currentTarget;
      if (showTimer.current !== null) clearTimeout(showTimer.current);
      showTimer.current = setTimeout(() => {
        showTimer.current = null;
        set({ key, events, anchor, pinned: false });
      }, PREVIEW_DELAY_MS);
    },
    onPointerLeave: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerType === 'touch') return;
      if (showTimer.current !== null) clearTimeout(showTimer.current);
      showTimer.current = null;
      if (current.current?.key === key) leave();
    },
    onFocus: (event: FocusEvent<HTMLElement>) => {
      if (byKeyboard) set({ key, events, anchor: event.currentTarget, pinned: false });
    },
    onBlur: () => {
      if (current.current?.key === key && !current.current.pinned) hide();
    },
    onPointerDown: (event: PointerEvent<HTMLElement>) => {
      swallow.current = false;
      if (event.pointerType !== 'touch') return;
      cancelPress();
      const anchor = event.currentTarget;
      const { pointerId, clientX, clientY } = event;
      // Watched on the document: the scale may take the pointer for a pan as soon as it moves.
      const onMove = (move: globalThis.PointerEvent) => {
        if (move.pointerId !== pointerId) return;
        if (Math.hypot(move.clientX - clientX, move.clientY - clientY) > LONG_PRESS_SLOP_PX) {
          cancelPress();
        }
      };
      const onEnd = (end: globalThis.PointerEvent) => {
        if (end.pointerId === pointerId) cancelPress();
      };
      document.addEventListener('pointermove', onMove, true);
      document.addEventListener('pointerup', onEnd, true);
      document.addEventListener('pointercancel', onEnd, true);
      const timer = setTimeout(() => {
        press.current?.stop();
        press.current = null;
        swallow.current = true;
        set({ key, events, anchor, pinned: true });
      }, LONG_PRESS_MS);
      press.current = {
        timer,
        stop: () => {
          clearTimeout(timer);
          document.removeEventListener('pointermove', onMove, true);
          document.removeEventListener('pointerup', onEnd, true);
          document.removeEventListener('pointercancel', onEnd, true);
        },
      };
    },
    onContextMenu: (event: MouseEvent<HTMLElement>) => {
      // A long press on a phone would open the browser's menu over the preview.
      if (swallow.current || press.current !== null) event.preventDefault();
    },
  });

  return {
    state,
    hide,
    keep,
    leave,
    handlers,
    shownFor: (key: string) => state?.key === key,
    /** True once, for the click that ends a long press: it opens nothing. */
    swallowClick: () => {
      if (!swallow.current) return false;
      swallow.current = false;
      return true;
    },
  };
}
