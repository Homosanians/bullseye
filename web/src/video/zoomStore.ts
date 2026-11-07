import {
  IDENTITY,
  KEY_FACTOR,
  PAN_STEP,
  centerOn,
  clampView,
  fitRect,
  frameRect,
  DEFAULT_FIT,
  normalizedAt,
  panBy,
  pinchView,
  toggleAt,
  visibleRect,
  zoomAt,
  zoomBy,
  type PictureFit,
  type Point,
  type Rect,
  type Size,
  type View,
} from './zoom';

/**
 * The zoom of one picture box: the view, and what moves it. Kept outside React state so that a
 * turn of the wheel writes a transform and tells the few parts that show the level (the zoom
 * control, the minimap), not the whole tile. `attach` says how big the box is and how big the
 * picture in it is, read whenever a view changes.
 */
export class ZoomStore {
  private view: View = IDENTITY;
  /** Written at once: the transform on the box. */
  private readonly immediate = new Set<() => void>();
  /** Told once per frame: the parts of the screen that show the level. */
  private readonly listeners = new Set<() => void>();
  private frame: number | null = null;
  /** The middle of what is in view, as fractions of the picture: kept across a resize. */
  private anchor: Point | null = null;
  private geometry: { box: () => Size; media: () => Size | null; fit: () => PictureFit } = {
    box: () => ({ width: 0, height: 0 }),
    media: () => null,
    fit: () => DEFAULT_FIT,
  };

  /** For the DOM write that must not lag: called on every change. */
  readonly onChange = (listener: () => void): (() => void) => {
    this.immediate.add(listener);
    return () => {
      this.immediate.delete(listener);
    };
  };

  /** For React: a wheel makes many changes a frame, and these are told once. */
  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  readonly get = (): View => this.view;

  attach(
    box: () => Size,
    media: () => Size | null,
    fit: () => PictureFit = () => DEFAULT_FIT,
  ): void {
    this.geometry = { box, media, fit };
  }

  boxSize(): Size {
    return this.geometry.box();
  }

  content(): Rect {
    return fitRect(this.geometry.fit(), this.geometry.box(), this.geometry.media());
  }

  /** The visible part of the picture, as fractions of it. */
  visible(): Rect {
    return visibleRect(this.view, this.geometry.box(), this.content());
  }

  /** True while the view is held at 1x (a PTZ calibration measures the whole picture): only a reset changes it. */
  private locked = false;

  /** Holds the view at 1x while on: the wheel, a pinch, the keys and the zoom buttons change nothing. */
  lock(on: boolean): void {
    this.locked = on;
    if (on) this.reset();
  }

  private set(next: View): void {
    if (this.locked && next !== IDENTITY) return;
    const same =
      Math.abs(next.scale - this.view.scale) < 1e-9 &&
      Math.abs(next.x - this.view.x) < 1e-6 &&
      Math.abs(next.y - this.view.y) < 1e-6;
    if (same) return;
    this.view = next;
    if (this.ready()) {
      const seen = this.visible();
      this.anchor = { x: seen.x + seen.width / 2, y: seen.y + seen.height / 2 };
    }
    this.immediate.forEach((listener) => {
      listener();
    });
    this.schedule();
  }

  private schedule(): void {
    if (typeof requestAnimationFrame === 'undefined') {
      this.flush();
      return;
    }
    if (this.frame !== null) return;
    // A frame clock that answers at once has run the frame before it returns its id.
    let ran = false as boolean;
    const id = requestAnimationFrame(() => {
      ran = true;
      this.frame = null;
      this.flush();
    });
    this.frame = ran ? null : id;
  }

  private flush(): void {
    this.listeners.forEach((listener) => {
      listener();
    });
  }

  private center(): Point {
    const box = this.geometry.box();
    return { x: box.width / 2, y: box.height / 2 };
  }

  /** A box of no size (not laid out) cannot be zoomed: there is nothing to keep fixed. */
  private ready(): boolean {
    const box = this.geometry.box();
    return box.width > 0 && box.height > 0;
  }

  reset(): void {
    this.set(IDENTITY);
  }

  /** A view kept from another picture of the same camera (the event player's next event), inside this box's limits. */
  restore(view: View): void {
    if (this.ready()) this.set(clampView(view, this.geometry.box(), this.content()));
  }

  /** The box or the picture changed size: back inside the limits. */
  reclamp(): void {
    if (!this.ready()) return;
    // The middle of what was in view stays in view when the box or the picture changes size.
    const next =
      this.anchor !== null && this.view.scale > 1
        ? centerOn(this.view, this.anchor, this.geometry.box(), this.content())
        : clampView(this.view, this.geometry.box(), this.content());
    this.set(next);
  }

  zoomAt(scale: number, point: Point = this.center()): void {
    if (this.ready()) {
      this.set(zoomAt(this.view, scale, point, this.geometry.box(), this.content()));
    }
  }

  zoomBy(factor: number, point: Point = this.center()): void {
    if (this.ready()) {
      this.set(zoomBy(this.view, factor, point, this.geometry.box(), this.content()));
    }
  }

  /** One step of the `+` and `-` keys and buttons. */
  step(zoomIn: boolean, point?: Point): void {
    this.zoomBy(zoomIn ? KEY_FACTOR : 1 / KEY_FACTOR, point);
  }

  /** The part of the picture (0 to 1) under a point of the box, or null on a letterbox bar. For click-to-center. */
  pictureAt(point: Point): Point | null {
    const frame = frameRect(this.geometry.fit(), this.geometry.box(), this.geometry.media());
    return normalizedAt(this.view, point, frame);
  }

  /** Where a part of the picture (0 to 1) is drawn in the unzoomed box, in pixels: the inverse of `pictureAt` at 1x. */
  boxAt(point: Point): Point {
    const frame = frameRect(this.geometry.fit(), this.geometry.box(), this.geometry.media());
    return { x: frame.x + point.x * frame.width, y: frame.y + point.y * frame.height };
  }

  toggleAt(point: Point): void {
    if (this.ready()) this.set(toggleAt(this.view, point, this.geometry.box(), this.content()));
  }

  panBy(dx: number, dy: number): void {
    if (this.ready()) this.set(panBy(this.view, dx, dy, this.geometry.box(), this.content()));
  }

  /** An arrow key: `dx` and `dy` are -1, 0 or 1, the way the visible window goes. */
  arrow(dx: number, dy: number): void {
    const box = this.geometry.box();
    this.panBy(-dx * box.width * PAN_STEP, -dy * box.height * PAN_STEP);
  }

  centerOn(center: Point): void {
    if (this.ready()) this.set(centerOn(this.view, center, this.geometry.box(), this.content()));
  }

  pinch(
    start: View,
    startCenter: Point,
    startDistance: number,
    center: Point,
    distance: number,
  ): void {
    if (this.ready()) {
      this.set(
        pinchView(
          start,
          startCenter,
          startDistance,
          center,
          distance,
          this.geometry.box(),
          this.content(),
        ),
      );
    }
  }
}
