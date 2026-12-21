import { useEffect, useRef, useState, useSyncExternalStore, type RefObject } from 'react';
import {
  DEFAULT_FIT,
  QUALITY_SCALE,
  isZoomed,
  transformOf,
  wheelFactor,
  type Point,
  type PictureFit,
  type Size,
} from '../video/zoom';
import { ZoomStore } from '../video/zoomStore';
import { ownsGesture, releaseTouches, touchDown, touchUp } from '../video/touchOwner';
import { shortcutKey } from './shortcutKey';

/** A drag shorter than this (pixels) is a click, not a pan. */
export const DRAG_SLOP = 4;
/** Two touches within this long and this far apart (pixels) are a double-tap. */
const DOUBLE_TAP_MS = 300;
const DOUBLE_TAP_PX = 30;
/** The zoom keys by their character (`shortcutKey`), on any layout and on the number pad. */
const ZOOM_KEYS: Partial<Record<string, 'in' | 'out' | 'reset'>> = {
  '+': 'in',
  '=': 'in',
  '-': 'out',
  _: 'out',
  '0': 'reset',
};

/**
 * Where the picture is zoomed. The large picture takes everything: the plain wheel, double-click and
 * double-tap, the arrow keys. A tile of the grid takes only what the page does not need:
 * Ctrl+wheel and a pinch zoom, a drag pans a zoomed tile, and a click or a double-click stays what it
 * is there (it opens the camera).
 */
export type ZoomPlace = 'stage' | 'grid';

/** What names the picture region to a screen reader, hint included. */
export function pictureLabel(name: string): string {
  return `Picture of ${name}. Use plus and minus to zoom, arrows to move`;
}

type Gesture =
  | { kind: 'none' }
  | { kind: 'pan'; id: number; last: Point; start: Point; moved: boolean }
  | {
      kind: 'pinch';
      view: ReturnType<ZoomStore['get']>;
      center: Point;
      distance: number;
    };

/**
 * The digital zoom of the one-camera view. `picture` is the region that takes the wheel, the
 * touches and the keys; `layer` is the box inside it that holds every picture and carries the
 * transform. The store behind it is read by the zoom control and the minimap. Zoom ends (1×)
 * when the view stops being the large one.
 *
 * Only the box's transform is written while zooming: React does not render per wheel turn.
 */
export function useStageZoom<E extends HTMLElement = HTMLDivElement>(
  enabled: boolean,
  /**
   * While it holds a function, a double-click or double-tap hands the point of the picture (0 to 1) to it
   * instead of toggling the zoom (PTZ click-to-center), with where it was on the screen.
   */
  centering: RefObject<((point: Point, client?: Point) => void) | null>,
  media: () => Size | null,
  fit: PictureFit = DEFAULT_FIT,
  place: ZoomPlace = 'stage',
  /**
   * While true (PTZ click to move), a single click or tap of the large picture hands its point to
   * `centering` at once; a double-click then does nothing more.
   */
  singleClick?: RefObject<boolean>,
) {
  const [store] = useState(() => new ZoomStore());
  const picture = useRef<E>(null);
  const layer = useRef<E>(null);
  const mediaOf = useRef(media);
  const fitOf = useRef(fit);
  const placeOf = useRef(place);
  useEffect(() => {
    mediaOf.current = media;
  }, [media]);
  // Read when a gesture happens: the same tile is grid or stage in turn, and the view is kept.
  useEffect(() => {
    placeOf.current = place;
  }, [place]);
  // Another fit moves the limits: the view settles inside the new ones.
  useEffect(() => {
    fitOf.current = fit;
    store.reclamp();
  }, [fit, store]);

  // The transform follows the store; the box's size and the picture's size are read from the DOM.
  useEffect(() => {
    const region = picture.current;
    const box = layer.current;
    if (!region || !box) return;
    store.attach(
      () => {
        const rect = region.getBoundingClientRect();
        return { width: rect.width, height: rect.height };
      },
      () => mediaOf.current(),
      () => fitOf.current,
    );
    const apply = () => {
      const view = store.get();
      box.style.transform = transformOf(view);
      if (isZoomed(view)) region.setAttribute('data-zoomed', '');
      else region.removeAttribute('data-zoomed');
    };
    apply();
    return store.onChange(apply);
  }, [store]);

  useEffect(() => {
    const region = picture.current;
    if (!enabled || !region) {
      store.reset();
      return;
    }
    const point = (event: { clientX: number; clientY: number }): Point => {
      const rect = region.getBoundingClientRect();
      return { x: event.clientX - rect.left, y: event.clientY - rect.top };
    };
    const pointers = new Map<number, Point>();
    let gesture: Gesture = { kind: 'none' };
    let lastTap: { at: number; point: Point } | null = null;
    /** The last click to move (PTZ), so that a double-click moves the camera once. */
    let lastMove: { at: number; point: Point } | null = null;
    let toggledAt = 0;
    let dragged = false;
    /** Where the one finger went down: at 1× a drag past the slop (a swipe, a scroll) is no tap. */
    let downAt: Point | null = null;
    /** The finger travelled past the slop: its lift is no half of a double tap (the click stays). */
    let travelled = false;

    const two = (): [Point, Point] | null => {
      const [a, b] = [...pointers.values()];
      return a && b ? [a, b] : null;
    };
    const centreOf = (a: Point, b: Point): Point => ({ x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 });
    const distanceOf = (a: Point, b: Point) => Math.hypot(a.x - b.x, a.y - b.y);

    const capture = (id: number) => {
      try {
        region.setPointerCapture(id);
      } catch {
        // Not every environment can capture; the drag then ends when the pointer leaves.
      }
    };

    const startPan = (id: number, at: Point) => {
      gesture = isZoomed(store.get())
        ? { kind: 'pan', id, last: at, start: at, moved: false }
        : { kind: 'none' };
      downAt = at;
    };

    /** A double-click or double-tap: the camera is centred there when PTZ asks for it, else the picture zooms. */
    const doubled = (at: Point, client?: Point) => {
      const center = centering.current;
      if (!center) {
        store.toggleAt(at);
        return;
      }
      const spot = store.pictureAt(at);
      if (spot) center(spot, client);
    };

    // A gesture is the picture's that its first finger touched: a finger of it on another tile
    // neither pinches nor pans that tile (touchOwner.ts).
    const me = {};
    const onTouchDown = (event: PointerEvent) => {
      if (event.pointerType === 'touch') touchDown(me, event.pointerId, event.isPrimary);
    };
    const onTouchUp = (event: PointerEvent) => {
      if (event.pointerType === 'touch') touchUp(event.pointerId);
    };

    const onDown = (event: PointerEvent) => {
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      if (event.pointerType === 'touch' && !ownsGesture(me)) return;
      const at = point(event);
      pointers.set(event.pointerId, at);
      // A tile of the grid has a button over its picture whose click must stay its own: it takes
      // the pointer only once a pan or a pinch begins.
      if (placeOf.current === 'stage') capture(event.pointerId);
      const pair = two();
      if (pair) {
        capture(event.pointerId);
        gesture = {
          kind: 'pinch',
          view: store.get(),
          center: centreOf(...pair),
          distance: distanceOf(...pair),
        };
        dragged = true;
      } else {
        dragged = false;
        travelled = false;
        startPan(event.pointerId, at);
      }
    };

    const onMove = (event: PointerEvent) => {
      if (!pointers.has(event.pointerId)) return;
      const at = point(event);
      pointers.set(event.pointerId, at);
      if (gesture.kind === 'pinch') {
        const pair = two();
        if (pair) {
          store.pinch(
            gesture.view,
            gesture.center,
            gesture.distance,
            centreOf(...pair),
            distanceOf(...pair),
          );
        }
        return;
      }
      if (
        !travelled &&
        downAt !== null &&
        pointers.size === 1 &&
        Math.hypot(at.x - downAt.x, at.y - downAt.y) >= DRAG_SLOP
      ) {
        travelled = true;
      }
      if (gesture.kind === 'pan' && gesture.id === event.pointerId) {
        if (!gesture.moved) {
          if (Math.hypot(at.x - gesture.start.x, at.y - gesture.start.y) < DRAG_SLOP) return;
          gesture.moved = true;
          dragged = true;
          capture(event.pointerId);
        }
        store.panBy(at.x - gesture.last.x, at.y - gesture.last.y);
        gesture.last = at;
      }
    };

    const onUp = (event: PointerEvent) => {
      if (!pointers.has(event.pointerId)) return;
      const at = point(event);
      pointers.delete(event.pointerId);
      try {
        region.releasePointerCapture(event.pointerId);
      } catch {
        // Nothing was captured.
      }
      // A touch that lifts without having moved or pinched is a tap.
      const wasTap =
        placeOf.current === 'stage' &&
        event.type === 'pointerup' &&
        event.pointerType !== 'mouse' &&
        pointers.size === 0 &&
        !dragged &&
        !travelled;
      if (pointers.size === 1) {
        // One finger of a pinch is left: it pans on from where it is.
        const [id, rest] = [...pointers.entries()][0] ?? [0, at];
        startPan(id, rest);
        if (gesture.kind === 'pan') gesture.moved = true;
      } else if (pointers.size === 0) {
        gesture = { kind: 'none' };
      }
      // In click to move a tap is the click that follows it, not half of a double-tap.
      if (wasTap && !(singleClick?.current === true && centering.current)) {
        const now = Date.now();
        if (
          lastTap !== null &&
          now - lastTap.at <= DOUBLE_TAP_MS &&
          Math.hypot(at.x - lastTap.point.x, at.y - lastTap.point.y) <= DOUBLE_TAP_PX
        ) {
          doubled(at, { x: event.clientX, y: event.clientY });
          toggledAt = now;
          lastTap = null;
        } else {
          lastTap = { at: now, point: at };
        }
      }
    };

    // A drag is not a click: whatever a click on the picture would mean, the end of a pan is not it.
    const onClick = (event: MouseEvent) => {
      if (dragged) {
        event.stopPropagation();
        event.preventDefault();
        dragged = false;
        return;
      }
      // Click to move: the click (or the tap) is the camera's, and nothing else on the stage hears of it.
      const center = centering.current;
      if (placeOf.current === 'stage' && singleClick?.current === true && center) {
        event.stopPropagation();
        event.preventDefault();
        const at = point(event);
        const now = Date.now();
        // The second click of a double-click is not a second move: from the same, now stale, point it would send the camera twice as far.
        const second =
          lastMove !== null &&
          now - lastMove.at <= DOUBLE_TAP_MS &&
          Math.hypot(at.x - lastMove.point.x, at.y - lastMove.point.y) <= DOUBLE_TAP_PX;
        lastMove = second ? null : { at: now, point: at };
        if (second) return;
        const spot = store.pictureAt(at);
        if (spot) center(spot, { x: event.clientX, y: event.clientY });
      }
    };

    const onDoubleClick = (event: MouseEvent) => {
      // In the grid a double-click is two clicks of the tile: nothing to add.
      if (placeOf.current === 'grid') return;
      // A double-tap already toggled, and the browser says it again as a double-click.
      if (Date.now() - toggledAt < 600) return;
      // Click to move moved the camera on each of the two clicks already.
      if (singleClick?.current === true && centering.current) return;
      doubled(point(event), { x: event.clientX, y: event.clientY });
    };

    // The grid's tile takes the wheel and the pinch over its whole face (badge, map, label and
    // switch too), or Ctrl+wheel over them would zoom the page; the large picture only its own region.
    const host = region.closest('figure') ?? region;
    const mine = (event: Event) =>
      placeOf.current === 'grid' || (event.target instanceof Node && region.contains(event.target));

    const onWheel = (event: WheelEvent) => {
      if (!mine(event)) return;
      // In the grid only Ctrl+wheel (a trackpad pinch too) zooms: a plain wheel is the page scrolling.
      if (placeOf.current === 'grid' && !event.ctrlKey) return;
      // At 1× a plain wheel down is the page scrolling, not a zoom out (there is none to make).
      if (!isZoomed(store.get()) && !event.ctrlKey && event.deltaY > 0) return;
      event.preventDefault();
      const height = store.boxSize().height;
      const lines = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? height : 1;
      store.zoomBy(wheelFactor(event.deltaY * lines, event.ctrlKey), point(event));
    };

    // Safari (macOS and iOS) pinches with gesture events rather than pointer events or ctrl+wheel;
    // the scale is relative to where the gesture began.
    let gestureFrom = 1;
    const gesturePoint = (event: Event): Point | undefined => {
      const { clientX, clientY } = event as Partial<MouseEvent>;
      return typeof clientX === 'number' && typeof clientY === 'number'
        ? point({ clientX, clientY })
        : undefined;
    };
    // Safari sends them to the tile under each finger: only the gesture's own picture zooms, but
    // none lets the page zoom.
    const onGestureStart = (event: Event) => {
      if (!mine(event)) return;
      event.preventDefault();
      gestureFrom = store.get().scale;
    };
    const onGestureChange = (event: Event) => {
      if (!mine(event)) return;
      event.preventDefault();
      if (!ownsGesture(me)) return;
      const scale = (event as Event & { scale?: number }).scale;
      if (typeof scale !== 'number') return;
      store.zoomAt(gestureFrom * scale, gesturePoint(event));
    };
    const onGestureEnd = (event: Event) => {
      if (!mine(event)) return;
      event.preventDefault();
    };

    const onKey = (event: KeyboardEvent) => {
      // The grid's tile holds the focus on the button over its picture.
      const onTile =
        event.target === region ||
        (placeOf.current === 'grid' &&
          event.target instanceof Element &&
          event.target.hasAttribute('data-open'));
      if (!onTile || event.ctrlKey || event.metaKey || event.altKey) return;
      // The number pad's 0 with Num Lock off is Insert: no shortcut character, no reset.
      const character = shortcutKey(event);
      const zoom = character === null ? undefined : ZOOM_KEYS[character];
      if (zoom !== undefined) {
        if (zoom === 'reset') store.reset();
        else store.step(zoom === 'in');
        event.preventDefault();
        return;
      }
      switch (event.key) {
        case 'ArrowLeft':
        case 'ArrowRight':
        case 'ArrowUp':
        case 'ArrowDown':
          // At 1× the keys are left alone (the page may scroll); zoomed, they move the picture.
          if (!isZoomed(store.get())) return;
          store.arrow(
            event.key === 'ArrowLeft' ? -1 : event.key === 'ArrowRight' ? 1 : 0,
            event.key === 'ArrowUp' ? -1 : event.key === 'ArrowDown' ? 1 : 0,
          );
          break;
        default:
          return;
      }
      event.preventDefault();
    };

    // Captured on the whole tile, before the picture hears the finger: a finger on its badge or
    // switch counts too.
    host.addEventListener('pointerdown', onTouchDown, true);
    host.addEventListener('pointerup', onTouchUp, true);
    host.addEventListener('pointercancel', onTouchUp, true);
    region.addEventListener('pointerdown', onDown);
    region.addEventListener('pointermove', onMove);
    region.addEventListener('pointerup', onUp);
    region.addEventListener('pointercancel', onUp);
    region.addEventListener('click', onClick, true);
    region.addEventListener('dblclick', onDoubleClick);
    // Not passive: a wheel over the picture zooms it, it does not scroll the page.
    host.addEventListener('wheel', onWheel, { passive: false });
    region.addEventListener('keydown', onKey);
    host.addEventListener('gesturestart', onGestureStart);
    host.addEventListener('gesturechange', onGestureChange);
    host.addEventListener('gestureend', onGestureEnd);

    // The box or the picture changed size (full screen, a window resize, the other stream): the
    // view is kept inside the picture's new edges.
    const reclamp = () => {
      store.reclamp();
    };
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(reclamp);
    observer?.observe(region);
    const videos = [...region.querySelectorAll('video')];
    videos.forEach((video) => {
      video.addEventListener('resize', reclamp);
    });

    return () => {
      host.removeEventListener('pointerdown', onTouchDown, true);
      host.removeEventListener('pointerup', onTouchUp, true);
      host.removeEventListener('pointercancel', onTouchUp, true);
      releaseTouches(me);
      region.removeEventListener('pointerdown', onDown);
      region.removeEventListener('pointermove', onMove);
      region.removeEventListener('pointerup', onUp);
      region.removeEventListener('pointercancel', onUp);
      region.removeEventListener('click', onClick, true);
      region.removeEventListener('dblclick', onDoubleClick);
      host.removeEventListener('wheel', onWheel);
      region.removeEventListener('keydown', onKey);
      host.removeEventListener('gesturestart', onGestureStart);
      host.removeEventListener('gesturechange', onGestureChange);
      host.removeEventListener('gestureend', onGestureEnd);
      observer?.disconnect();
      videos.forEach((video) => {
        video.removeEventListener('resize', reclamp);
      });
      store.reset();
    };
  }, [enabled, store, centering, singleClick]);

  return { store, picture, layer };
}

/** True while the picture is zoomed in past where `auto` quality wants the main stream. */
export function useZoomedIn(store: ZoomStore): boolean {
  return useSyncExternalStore(store.subscribe, () => store.get().scale > QUALITY_SCALE);
}
