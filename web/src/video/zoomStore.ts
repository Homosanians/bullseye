import {
  IDENTITY,
  KEY_FACTOR,
  PAN_STEP,
  centerOn,
  clampView,
  containRect,
  panBy,
  pinchView,
  toggleAt,
  visibleRect,
  zoomAt,
  zoomBy,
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
  private readonly listeners = new Set<() => void>();
  private geometry: { box: () => Size; media: () => Size | null } = {
    box: () => ({ width: 0, height: 0 }),
    media: () => null,
  };

  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  readonly get = (): View => this.view;

  attach(box: () => Size, media: () => Size | null): void {
    this.geometry = { box, media };
  }

  boxSize(): Size {
    return this.geometry.box();
  }

  content(): Rect {
    return containRect(this.geometry.box(), this.geometry.media());
  }

  /** The visible part of the picture, as fractions of it. */
  visible(): Rect {
    return visibleRect(this.view, this.geometry.box(), this.content());
  }

  private set(next: View): void {
    const same =
      Math.abs(next.scale - this.view.scale) < 1e-9 &&
      Math.abs(next.x - this.view.x) < 1e-6 &&
      Math.abs(next.y - this.view.y) < 1e-6;
    if (same) return;
    this.view = next;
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

  /** The box or the picture changed size: back inside the limits. */
  reclamp(): void {
    if (this.ready()) this.set(clampView(this.view, this.geometry.box(), this.content()));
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
