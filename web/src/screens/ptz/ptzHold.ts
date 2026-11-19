/*
 * A held PTZ control, as the server wants it: a continuous move that is resent while the control is held and
 * that the server stops by itself after `MOVE_TIMEOUT_MS` if the client vanishes. The resends only keep the server's
 * watchdog alive: the camera hears one move, refreshed by the server, and moves without a break until the Stop. The first
 * move goes out in the same call that sets it, when the rate allows (a press moves the camera from the moment it goes
 * down). The client never sends faster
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
/**
 * The shortest move a press makes. A press let go of sooner still moves the camera this long from its first move, then stops it; one held
 * longer moves until it is let go. The box keeps the same minimum (`PtzOptions.MinMove`). It was 400 ms (PTZ round 2: short presses did not
 * register, because a slow camera's Stop overtook its move; a tap's Stop now waits for its move's answer instead). The owner (2026-10-28):
 * a short press is a small step, as in another recorder.
 */
export const MIN_MOVE_MS = 100;

/**
 * A held button starts slow and reaches its speed after this long: a tap is a small step, a hold soon moves at the
 * button speed. The first resend of the hold carries the full speed: the ramp ends a little before it, since a browser's timer can fire a
 * few ms early against `Date.now()`, which would otherwise hold the full speed back for one more resend.
 */
export const RAMP_MS = RESEND_MS - 20;

/** The share of the button speed a button starts at, never below the slowest button speed (`ptz.button_speed`'s floor). */
export const RAMP_START = 0.4;
const SLOWEST_BUTTON_SPEED = 0.1;

/** The vector a ramped hold sends `elapsed` ms after its first move. */
function ramped(vector: PtzVector, elapsed: number): PtzVector {
  if (elapsed >= RAMP_MS) return vector;
  const slow = (value: number) =>
    value === 0
      ? 0
      : Math.sign(value) *
        Math.max(Math.min(Math.abs(value), SLOWEST_BUTTON_SPEED), Math.abs(value) * RAMP_START);
  return { pan: slow(vector.pan), tilt: slow(vector.tilt), zoom: slow(vector.zoom) };
}

export interface PtzVector {
  pan: number;
  tilt: number;
  zoom: number;
}

/** What the hold needs of the API; a Stop is its own call, the last move is not awaited. */
export interface PtzSender {
  move: (request: PtzMoveRequest, signal: AbortSignal) => Promise<unknown>;
  /** A Stop; `letGo` when a person let go of a control (not an exit). */
  stop: (letGo?: boolean) => Promise<unknown>;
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
  /** When the first move of the hold went out; null until it has. */
  private firstSentAt: number | null = null;
  /** A Stop held back until the shortest move is over. */
  private stopTimer: ReturnType<typeof setTimeout> | null = null;
  /** True for a hold of a button or a key, which starts slow (`RAMP_MS`). */
  private ramp = false;

  constructor(
    private readonly sender: PtzSender,
    /** A move or a Stop that failed. A refused move ends the hold (nothing is moving to stop). */
    private onError: (error: unknown, during: 'move' | 'stop') => void = () => undefined,
  ) {}

  /** Who hears of a move or a Stop that failed. */
  onFailure(handler: (error: unknown, during: 'move' | 'stop') => void): void {
    this.onError = handler;
  }

  private onSent: () => void = () => undefined;

  /** Who hears of every move sent (a person steering: usePtz's `steering`). */
  onMove(handler: () => void): void {
    this.onSent = handler;
  }

  /** Who hears of a move the camera took. */
  onSuccess(handler: () => void): void {
    this.onOk = handler;
  }

  /** True while a move is held (the camera may be moving). */
  get active(): boolean {
    return this.moving;
  }

  /** Sets part of the vector (the pad's pan and tilt, or the zoom). All zeros is a Stop: with `now`, at once (an exit, not a let-go). */
  update(part: Partial<PtzVector>, options: { now?: boolean; ramp?: boolean } = {}): void {
    const next = { ...this.vector, ...part };
    if (options.now === true && isZero(next)) {
      // An exit: a Stop held back for the shortest move goes now too.
      this.release(options);
      return;
    }
    if (sameMove(next, this.vector)) return;
    if (isZero(next)) {
      // Released with the vector still held: a tap whose move had not gone out sends it (`release` reads what was held).
      this.release(options);
      return;
    }
    this.vector = next;
    if (this.stopTimer !== null) {
      // Pressed again within the shortest move: the camera was not stopped, and the hold goes on from where it is.
      clearTimeout(this.stopTimer);
      this.stopTimer = null;
    } else if (!this.moving) {
      this.firstSentAt = null;
    }
    if (!this.moving) {
      this.generation += 1;
      // A new hold: a button starts slow (`ramp`), the joystick at the speed the thumb gives.
      this.ramp = options.ramp === true;
    }
    this.moving = true;
    // The change goes out as soon as the rate allows (now, when it does: a press moves the camera from the moment it goes down); the timer then goes
    // on resending it.
    const wait = MIN_GAP_MS - (Date.now() - this.lastMoveAt);
    if (wait <= 0) {
      this.clear();
      this.tick();
      return;
    }
    this.arm(wait);
  }

  /**
   * Lets go: every part is zeroed and the camera is stopped. A press shorter than `MIN_MOVE_MS` still moves that long (its move goes out now
   * if it had not), then stops; `now` stops at once whatever the length (the tab hidden, the window left, the controls turned off).
   */
  release(options: { now?: boolean } = {}): void {
    // An exit (an unmount among them) waits for nothing: the timer that caps the wait for the first move goes with it.
    if (options.now === true) this.endTapCap?.();
    this.clear();
    this.waiting = false;
    const held = this.vector;
    this.vector = { pan: 0, tilt: 0, zoom: 0 };
    if (this.stopTimer !== null) {
      clearTimeout(this.stopTimer);
      this.stopTimer = null;
      // A Stop that was held back: an exit goes now, a second let-go changes nothing.
      if (options.now === true) this.sendStop();
      else this.armStop(this.firstSentAt ?? Date.now());
      return;
    }
    if (!this.moving) return;
    this.moving = false;
    this.generation += 1;
    if (options.now === true) {
      this.sendStop();
      return;
    }
    if (this.firstSentAt === null && !isZero(held)) {
      // A tap shorter than the rate: its move had not gone out. It goes now, and the Stop after the shortest move.
      this.firstSentAt = Date.now();
      this.lastMoveAt = this.firstSentAt;
      this.onSent();
      // Its Stop waits for its answer too (a first move that opens the camera's session can take longer than the shortest move), so that it cannot overtake it.
      this.tapMove = this.sender
        .move(
          { ...(this.ramp ? ramped(held, 0) : held), timeoutMs: MOVE_TIMEOUT_MS },
          AbortSignal.timeout(MOVE_TIMEOUT_MS),
        )
        .then(
          () => {
            this.onOk();
          },
          () => undefined,
        );
    }
    this.armStop(this.firstSentAt ?? Date.now());
  }

  /** Ends the cap on the wait for the first move of the hold (its timer cleared), while that wait is on. */
  private endTapCap: (() => void) | null = null;

  /** The move of a tap sent on its release, until it answered. */
  private tapMove: Promise<void> | null = null;

  /** Sends the let-go Stop when the shortest move from `since` is over (at once if it is), and not before a tap's own move answered. */
  private armStop(since: number): void {
    const send = () => {
      const tap = this.tapMove;
      this.tapMove = null;
      if (tap === null) {
        this.sendStop(false, true);
        return;
      }
      void tap.then(() => {
        this.sendStop(false, true);
      });
    };
    const wait = since + MIN_MOVE_MS - Date.now();
    if (wait <= 0) {
      send();
      return;
    }
    this.stopTimer = setTimeout(() => {
      this.stopTimer = null;
      send();
    }, wait);
  }

  /** `letGo`: the person let go of a control (the box then keeps a tap's shortest move too); otherwise an exit, which stops at once. */
  private sendStop(quiet = false, letGo = false): void {
    if (this.muted) return;
    this.sender.stop(letGo).catch((error: unknown) => {
      if (!quiet) this.onError(error, 'stop');
    });
  }

  /** True while a click-to-move calibration holds the camera: a Stop would cut the box's lease and end it. */
  private muted = false;

  /** Sends no Stop (nor a let-go) while on, whatever releases the hold: an unmount, a blur, the tab hidden. */
  mute(on: boolean): void {
    this.muted = on;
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
    // A button holds back its speed until the ramp is over, counted from the first move of the hold.
    const vector = this.ramp
      ? ramped(this.vector, this.firstSentAt === null ? 0 : Date.now() - this.firstSentAt)
      : this.vector;
    const generation = this.generation;
    const signal = AbortSignal.timeout(MOVE_TIMEOUT_MS);
    this.lastMoveAt = Date.now();
    const first = this.firstSentAt === null;
    this.firstSentAt ??= this.lastMoveAt;
    this.pending = true;
    this.waiting = false;
    const settled = () => {
      this.pending = false;
      if (this.waiting && this.moving) {
        this.waiting = false;
        this.arm(Math.max(0, MIN_GAP_MS - (Date.now() - this.lastMoveAt)));
      }
    };
    const sent = this.sender.move({ ...vector, timeoutMs: MOVE_TIMEOUT_MS }, signal);
    this.onSent();
    // The let-go Stop of the hold waits for its first move to answer (a quick tap's Stop must not reach the box before its move does, or the
    // box would stop a camera at rest and then start it), but never past that move's own abort.
    if (first) {
      // The cap on that wait is cleared once the move answers, or by an exit (an unmount among them): no timer outlives the hold.
      let resolveCap: () => void = () => undefined;
      const cap = new Promise<void>((resolve) => {
        resolveCap = resolve;
      });
      const capTimer = setTimeout(() => {
        resolveCap();
      }, MOVE_TIMEOUT_MS);
      const endCap = () => {
        clearTimeout(capTimer);
        if (this.endTapCap === endCap) this.endTapCap = null;
        resolveCap();
      };
      this.endTapCap = endCap;
      const waiting = Promise.race([
        sent.then(
          () => undefined,
          () => undefined,
        ),
        cap,
      ]);
      this.tapMove = waiting;
      void waiting.then(() => {
        endCap();
        if (this.tapMove === waiting) this.tapMove = null;
      });
    }
    sent.then(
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
