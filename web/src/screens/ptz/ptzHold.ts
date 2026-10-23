/*
 * A held PTZ control, as the server wants it: a continuous move that is resent while the control is held and
 * that the camera drops by itself after `MOVE_TIMEOUT_MS` if the client vanishes. The client never sends faster
 * than four a second, and a Stop goes out at once, never behind a move that is still in flight.
 *
 * Plain timers and `Date.now`, so that fake timers drive it in a test. The pad, the zoom buttons and the keys
 * each set their own part of the vector; the camera stops when all of them are zero.
 */
import type { PtzMoveRequest } from '../../api/types';

/** A held move is sent again this often (well inside the timeout). */
export const RESEND_MS = 300;
/** How long the camera keeps moving without the next command. */
export const MOVE_TIMEOUT_MS = 1000;
/** The least time between two moves: four a second at most. */
export const MIN_GAP_MS = 250;

export interface PtzVector {
  pan: number;
  tilt: number;
  zoom: number;
}

/** What the hold needs of the API; a Stop is its own call, the last move is not awaited. */
export interface PtzSender {
  move: (request: PtzMoveRequest, signal: AbortSignal) => Promise<unknown>;
  stop: () => Promise<unknown>;
}

const isZero = (vector: PtzVector) => vector.pan === 0 && vector.tilt === 0 && vector.zoom === 0;

export class PtzHold {
  private vector: PtzVector = { pan: 0, tilt: 0, zoom: 0 };
  /** True from the first move of a hold until its Stop: the camera may be moving. */
  private moving = false;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private lastMoveAt = Number.NEGATIVE_INFINITY;
  /** Counts holds: a failure of a move from an earlier hold never ends a newer one. */
  private generation = 0;
  /** True while a move has not answered: no second one is sent behind it. */
  private pending = false;
  private onOk: () => void = () => undefined;

  constructor(
    private readonly sender: PtzSender,
    /** A move or a Stop that failed. A refused move ends the hold (nothing is moving to stop). */
    private onError: (error: unknown, during: 'move' | 'stop') => void = () => undefined,
  ) {}

  /** Who hears of a move or a Stop that failed. */
  onFailure(handler: (error: unknown, during: 'move' | 'stop') => void): void {
    this.onError = handler;
  }

  /** Who hears of a move the camera took. */
  onSuccess(handler: () => void): void {
    this.onOk = handler;
  }

  /** True while a move is held (the camera may be moving). */
  get active(): boolean {
    return this.moving;
  }

  /** Sets part of the vector (the pad's pan and tilt, or the zoom). All zeros is a Stop. */
  update(part: Partial<PtzVector>): void {
    const next = { ...this.vector, ...part };
    if (
      next.pan === this.vector.pan &&
      next.tilt === this.vector.tilt &&
      next.zoom === this.vector.zoom
    ) {
      return;
    }
    this.vector = next;
    if (isZero(next)) {
      this.release();
      return;
    }
    if (!this.moving) this.generation += 1;
    this.moving = true;
    // The change goes out as soon as the rate allows; the timer then goes on resending it.
    this.arm(Math.max(0, MIN_GAP_MS - (Date.now() - this.lastMoveAt)));
  }

  /** Stops at once: every part is zeroed, and the Stop is sent now if a move was held. */
  release(): void {
    this.clear();
    this.vector = { pan: 0, tilt: 0, zoom: 0 };
    if (!this.moving) return;
    this.moving = false;
    this.generation += 1;
    this.sendStop();
  }

  private sendStop(quiet = false): void {
    this.sender.stop().catch((error: unknown) => {
      if (!quiet) this.onError(error, 'stop');
    });
  }

  private clear(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
  }

  private arm(delay: number): void {
    this.clear();
    this.timer = setTimeout(() => {
      this.timer = null;
      this.tick();
    }, delay);
  }

  private tick(): void {
    if (!this.moving || isZero(this.vector)) return;
    if (this.pending) {
      // One move in flight at most: look again soon, the latest vector is the one that goes.
      this.arm(MIN_GAP_MS);
      return;
    }
    const vector = this.vector;
    const generation = this.generation;
    const signal = AbortSignal.timeout(MOVE_TIMEOUT_MS);
    this.lastMoveAt = Date.now();
    this.pending = true;
    const settled = () => {
      this.pending = false;
    };
    this.sender.move({ ...vector, timeoutMs: MOVE_TIMEOUT_MS }, signal).then(
      () => {
        settled();
        this.onOk();
      },
      (error: unknown) => {
        settled();
        // A move that timed out, or one of an earlier hold, ends nothing now.
        if (signal.aborted || generation !== this.generation || !this.moving) return;
        // Refused (another user has the camera, the camera said no): the hold ends, with a best-effort Stop in case
        // the camera took an earlier move.
        this.clear();
        this.moving = false;
        this.vector = { pan: 0, tilt: 0, zoom: 0 };
        this.generation += 1;
        this.sendStop(true);
        this.onError(error, 'move');
      },
    );
    this.arm(RESEND_MS);
  }
}
