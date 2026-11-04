import {
  useEffect,
  useId,
  useRef,
  useState,
  type FocusEvent,
  type MouseEvent,
  type PointerEvent,
} from 'react';
import {
  PREVIEW_DWELL_MS,
  claimPreview,
  previewClipOf,
  releasePreview,
  type PreviewClip,
} from './hoverPreview';

/** A press held this long on a touch screen previews, as a dwell of the pointer does. */
export const PREVIEW_LONG_PRESS_MS = 500;
/** A finger that moves this far is a scroll, not a long press. */
const PREVIEW_LONG_PRESS_SLOP_PX = 8;

/** The handlers a picture's host (the button that holds it) spreads, its own composed in. */
export interface PreviewHostHandlers {
  onPointerEnter?: (event: PointerEvent<HTMLElement>) => void;
  onPointerLeave?: (event: PointerEvent<HTMLElement>) => void;
  onPointerOver?: (event: PointerEvent<HTMLElement>) => void;
  onPointerOut?: (event: PointerEvent<HTMLElement>) => void;
  onPointerDown?: (event: PointerEvent<HTMLElement>) => void;
  onFocus?: (event: FocusEvent<HTMLElement>) => void;
  onBlur?: (event: FocusEvent<HTMLElement>) => void;
  onClickCapture?: (event: MouseEvent<HTMLElement>) => void;
  onContextMenu?: (event: MouseEvent<HTMLElement>) => void;
}

function reducedMotion(): boolean {
  return (
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches
  );
}

/** The focus came by the keyboard (a press focuses a button too, and hovers it as well). */
function focusVisible(element: Element): boolean {
  try {
    return element.matches(':focus-visible');
  } catch {
    return true;
  }
}

/** The picture of the host, while it shows one (never over a waiting slot or an empty one). */
function pictureOf(host: Element): Element | null {
  return host.querySelector('[data-still="picture"]');
}

function onPicture(node: EventTarget | null, host: Element): boolean {
  return (
    node instanceof Element &&
    host.contains(node) &&
    node.closest('[data-still="picture"]') !== null
  );
}

/**
 * The hover preview of one event's picture (`hoverPreview.ts`): after `PREVIEW_DWELL_MS` with the
 * pointer on the host, or the keyboard's focus in it, or a long press on a touch screen, its
 * clip plays; leaving, the focus going, a press (which opens the event), another preview starting,
 * the host scrolling out of view or the picture going away stops it. Under reduced motion there
 * is none. `clip` is what the host's `StillImage` plays while it previews (`preview`).
 *
 * `pointerOn: 'picture'` is for a host whose picture grows under the pointer by itself
 * (`hoverGrowSelf`, a search row): the pointer previews only over the picture, the focus over the
 * whole row. `also` are the host's own handlers (`growHandlers`), run first.
 */
export function useHoverPreview(
  event: { cameraId: string | null; start: string; end: string | null } | null,
  {
    also = {},
    pointerOn = 'host',
  }: { also?: PreviewHostHandlers; pointerOn?: 'host' | 'picture' } = {},
): { clip: PreviewClip | null; handlers: PreviewHostHandlers } {
  const id = useId();
  const [clip, setClip] = useState<PreviewClip | null>(null);
  const dwell = useRef<ReturnType<typeof setTimeout> | null>(null);
  const watch = useRef<IntersectionObserver | null>(null);
  const press = useRef<(() => void) | null>(null);
  /** A long press previewed: the click that ends it opens nothing. */
  const swallow = useRef(false);
  const inside = useRef(false);
  /** This host's preview plays: `begin` has claimed it and its stop has not run. */
  const playing = useRef(false);

  const cancelDwell = () => {
    if (dwell.current !== null) clearTimeout(dwell.current);
    dwell.current = null;
  };
  const end = () => {
    cancelDwell();
    inside.current = false;
    releasePreview(id);
  };

  const begin = (host: HTMLElement) => {
    // Already previewing (a hover, then the keyboard's focus on the same host): it plays on, with
    // one listener and one observer, which its one stop removes.
    if (playing.current) return;
    if (event === null || reducedMotion() || pictureOf(host) === null) return;
    const next = previewClipOf(event, Date.now());
    if (next === null) return;
    setClip(next);
    // A press anywhere else stops it: a long press's preview has no pointer to leave.
    const elsewhere = (press: globalThis.PointerEvent) => {
      if (!(press.target instanceof Node) || !host.contains(press.target)) releasePreview(id);
    };
    document.addEventListener('pointerdown', elsewhere, true);
    playing.current = true;
    claimPreview(id, () => {
      playing.current = false;
      document.removeEventListener('pointerdown', elsewhere, true);
      watch.current?.disconnect();
      watch.current = null;
      setClip(null);
    });
    // Scrolled out of view, it stops.
    if (typeof IntersectionObserver !== 'undefined') {
      const observer = new IntersectionObserver((entries) => {
        if (entries.some((entry) => !entry.isIntersecting)) releasePreview(id);
      });
      observer.observe(host);
      watch.current = observer;
    }
  };
  const arm = (host: HTMLElement) => {
    cancelDwell();
    dwell.current = setTimeout(() => {
      dwell.current = null;
      begin(host);
    }, PREVIEW_DWELL_MS);
  };

  useEffect(
    () => () => {
      if (dwell.current !== null) clearTimeout(dwell.current);
      press.current?.();
      releasePreview(id);
    },
    [id],
  );

  const pointerHandlers: PreviewHostHandlers =
    pointerOn === 'host'
      ? {
          onPointerEnter: (pointer) => {
            also.onPointerEnter?.(pointer);
            if (pointer.pointerType !== 'touch') arm(pointer.currentTarget);
          },
          onPointerLeave: (pointer) => {
            also.onPointerLeave?.(pointer);
            // A finger lifting leaves too: a long press's preview stays until something else.
            if (pointer.pointerType !== 'touch') end();
          },
        }
      : {
          onPointerEnter: also.onPointerEnter,
          onPointerLeave: also.onPointerLeave,
          onPointerOver: (pointer) => {
            if (pointer.pointerType === 'touch' || inside.current) return;
            if (!onPicture(pointer.target, pointer.currentTarget)) return;
            inside.current = true;
            arm(pointer.currentTarget);
          },
          onPointerOut: (pointer) => {
            if (pointer.pointerType === 'touch' || !inside.current) return;
            if (onPicture(pointer.relatedTarget, pointer.currentTarget)) return;
            end();
          },
        };

  return {
    clip,
    handlers: {
      ...pointerHandlers,
      onFocus: (focus) => {
        also.onFocus?.(focus);
        if (focusVisible(focus.currentTarget)) arm(focus.currentTarget);
      },
      onBlur: (blur) => {
        also.onBlur?.(blur);
        end();
      },
      onPointerDown: (down) => {
        also.onPointerDown?.(down);
        swallow.current = false;
        if (down.pointerType !== 'touch') return;
        press.current?.();
        const host = down.currentTarget;
        const { pointerId, clientX, clientY } = down;
        const onMove = (move: globalThis.PointerEvent) => {
          if (move.pointerId !== pointerId) return;
          if (
            Math.hypot(move.clientX - clientX, move.clientY - clientY) > PREVIEW_LONG_PRESS_SLOP_PX
          ) {
            press.current?.();
          }
        };
        const onUp = (up: globalThis.PointerEvent) => {
          if (up.pointerId === pointerId) press.current?.();
        };
        document.addEventListener('pointermove', onMove, true);
        document.addEventListener('pointerup', onUp, true);
        document.addEventListener('pointercancel', onUp, true);
        const timer = setTimeout(() => {
          press.current?.();
          swallow.current = true;
          begin(host);
        }, PREVIEW_LONG_PRESS_MS);
        press.current = () => {
          clearTimeout(timer);
          document.removeEventListener('pointermove', onMove, true);
          document.removeEventListener('pointerup', onUp, true);
          document.removeEventListener('pointercancel', onUp, true);
          press.current = null;
        };
      },
      onClickCapture: (click) => {
        also.onClickCapture?.(click);
        if (swallow.current) {
          // The lift after a long press: the preview plays on, and nothing opens.
          swallow.current = false;
          click.preventDefault();
          click.stopPropagation();
          return;
        }
        // A press opens the event: its own player takes over.
        end();
      },
      onContextMenu: (menu) => {
        also.onContextMenu?.(menu);
        // A long press on a phone would open the browser's menu over the preview.
        if (swallow.current || press.current !== null) menu.preventDefault();
      },
    },
  };
}
