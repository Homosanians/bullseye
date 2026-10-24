/*
 * A held PTZ control, as the server wants it: a continuous move that is resent while the control is held and
 * that the camera drops by itself after `MOVE_TIMEOUT_MS` if the client vanishes. The client never sends faster
 * than eight a second (a new direction goes out as soon as the gap since the last one allows, and when the move
 * before it has answered), and a Stop goes out at once, never behind a move that is still in flight.
 *
 * Plain timers and `Date.now`, so that fake timers drive it in a test. The pad, the zoom buttons and the keys
 * each set their own part of the vector; the camera stops when all of them are zero.
 */
import type { PtzMoveRequest } from '../../api/types';

/** A held move is sent again this often (well inside the timeout). */
export const RESEND_MS = 300;
/** How long the camera keeps moving without the next command. */
export const MOVE_TIMEOUT_MS = 1000;
/**
 * The least time between two moves: eight a second at most, above the 100 ms the box keeps between two sends of one
 * move (Task 89; it was 250 ms, which made a change of direction wait a quarter of a second).
 */
export const MIN_GAP_MS = 120;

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

/** A change of speed smaller than this, on an axis that was moving and still is, is no change: the thumb trembles, the camera does not need to hear. */
export const SPEED_STEP = 0.04;

/** Whether `next` is the move the camera already has: the same directions, and speeds within a step of one another. */
function sameMove(next: PtzVector, held: PtzVector): boolean {
  return (['pan', 'tilt', 'zoom'] as const).every(
    (axis) =>
      next[axis] === held[axis] ||
      (next[axis] !== 0 &&
        held[axis] !== 0 &&
        Math.sign(next[axis]) === Math.sign(held[axis]) &&
        Math.abs(next[axis] - held[axis]) < SPEED_STEP),
  );
}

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
  /** True when the time to send came while a move was in flight: the latest vector goes the moment that move answers. */
  private waiting = false;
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
    if (sameMove(next, this.vector)) return;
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
    this.waiting = false;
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
      // One move in flight at most: the latest vector goes the moment it answers, not at the next look of a timer.
      this.waiting = true;
      return;
    }
    const vector = this.vector;
    const generation = this.generation;
    const signal = AbortSignal.timeout(MOVE_TIMEOUT_MS);
    this.lastMoveAt = Date.now();
    this.pending = true;
    this.waiting = false;
    const settled = () => {
      this.pending = false;
      if (this.waiting && this.moving) {
        this.waiting = false;
        this.arm(Math.max(0, MIN_GAP_MS - (Date.now() - this.lastMoveAt)));
      }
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
