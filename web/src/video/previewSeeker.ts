/*
 * The seeks of a preview, while the handle of the time scroller is dragged (Task 71): at most one
 * in flight, at most one every 120 ms, a newer target replacing the one waiting, and a longer
 * wait after a seek that was slow. Pure, with its clock and timers given, so that a test can
 * drive it.
 */

/** The least time between the starts of two preview seeks. */
export const PREVIEW_MIN_INTERVAL_MS = 120;
/** A seek that takes longer than this is slow: the next target waits as long as it took. */
export const PREVIEW_SLOW_MS = 400;
/** The longest the wait after a slow seek is. */
export const PREVIEW_MAX_INTERVAL_MS = 1000;

export interface PreviewSeekerOptions {
  now: () => number;
  setTimer: (work: () => void, ms: number) => unknown;
  clearTimer: (timer: unknown) => void;
}

export class PreviewSeeker {
  private pending: number | null = null;
  private busy = false;
  private lastStart = Number.NEGATIVE_INFINITY;
  private interval = PREVIEW_MIN_INTERVAL_MS;
  private timer: unknown = null;
  private seek: ((timeMs: number) => Promise<void>) | null = null;

  constructor(private readonly options: PreviewSeekerOptions) {}

  /** A seek is running. */
  get inFlight(): boolean {
    return this.busy;
  }

  /** The moment to seek to when the running seek is done, or null. */
  get waiting(): number | null {
    return this.pending;
  }

  /**
   * Asks for the picture at a moment, with the function that seeks to it (settling when the
   * picture is there, or the seek is given up). It replaces the target that is waiting, if any.
   */
  request(timeMs: number, seek: (timeMs: number) => Promise<void>): void {
    this.seek = seek;
    this.pending = timeMs;
    this.pump();
  }

  /** Drops the target that waits. A seek in flight finishes (it cannot be taken back). */
  cancel(): void {
    this.pending = null;
    if (this.timer !== null) {
      this.options.clearTimer(this.timer);
      this.timer = null;
    }
  }

  private pump(): void {
    if (this.busy || this.timer !== null || this.pending === null) return;
    const wait = this.lastStart + this.interval - this.options.now();
    if (wait > 0) {
      this.timer = this.options.setTimer(() => {
        this.timer = null;
        this.pump();
      }, wait);
      return;
    }
    const target = this.pending;
    this.pending = null;
    this.busy = true;
    this.lastStart = this.options.now();
    const done = () => {
      const took = this.options.now() - this.lastStart;
      if (took > PREVIEW_SLOW_MS) {
        // A slow seek: the picture needs a breather, counted from now, as long as the seek took.
        this.interval = Math.min(took, PREVIEW_MAX_INTERVAL_MS);
        this.lastStart = this.options.now();
      } else {
        this.interval = PREVIEW_MIN_INTERVAL_MS;
      }
      this.busy = false;
      this.pump();
    };
    (this.seek?.(target) ?? Promise.resolve()).then(done, done);
  }
}
