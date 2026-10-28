/*
 * What a press on a pad button means (Task 89): a tap (let go before TAP_MS) is a nudge, a small step; a press held
 * longer moves the camera at the button's fixed speed until it is let go, and then a Stop. A camera that takes steps
 * only (no continuous move) is nudged again and again while the button is held instead.
 *
 * Plain timers, so that fake timers drive it in a test. One of these per button; the part of the move a button owns is its
 * own axis, so two buttons held together (up and right) move the camera both ways.
 */
import type { PtzVector } from './ptzHold';
import { steer } from './ptzMath';

/** A press shorter than this is a tap. */
export const TAP_MS = 250;
/** How often a held button nudges a camera that cannot move continuously. */
export const NUDGE_REPEAT_MS = 450;

/** What a button needs of the page. */
export interface ButtonSink {
  /** Sets part of the held move (a continuous move at the button's speed, or zeros to let go of that axis). */
  hold: (part: Partial<PtzVector>, options?: { now?: boolean }) => void;
  /** Sends one nudge in the button's direction (-1, 0 or 1 on each axis). */
  nudge: (direction: PtzVector) => void;
}

/** The direction of a button: -1, 0 or 1 on each axis (pan right, tilt up, zoom in are positive). */
export type ButtonDirection = PtzVector;

export class ButtonPress {
  private timer: ReturnType<typeof setTimeout> | null = null;
  private repeat: ReturnType<typeof setInterval> | null = null;
  private down = false;
  private holding = false;

  /** The speed of a held button, 0.1 to 1 (`ptz.button_speed`). */
  private speed = 0.5;
  /** True when the camera takes a continuous move; false is a camera that takes steps only. */
  private continuous = true;

  constructor(
    private readonly sink: ButtonSink,
    private readonly direction: ButtonDirection,
  ) {}

  /** The speed and the kind of camera as they are now: a press already held keeps what it began with. */
  configure(speed: number, continuous: boolean): void {
    this.speed = speed;
    this.continuous = continuous;
  }

  /** True from the press to the release. */
  get pressed(): boolean {
    return this.down;
  }

  /** The pointer or the key went down. Pressing a button that is already down does nothing (a key repeating). */
  press(): void {
    if (this.down) return;
    this.down = true;
    this.timer = setTimeout(() => {
      this.timer = null;
      this.startHold();
    }, TAP_MS);
  }

  /** The pointer or the key came up: a tap if the hold had not begun, otherwise the end of the hold. */
  release(): void {
    if (!this.down) return;
    this.down = false;
    if (this.timer !== null) {
      clearTimeout(this.timer);
      this.timer = null;
      this.sink.nudge(this.direction);
      return;
    }
    this.endHold();
  }

  /**
   * The press ends in a way that is not a choice: the pointer was lost, the window lost the focus, the pad was turned off.
   * Nothing is nudged for a press that had not become a hold; a hold is let go of.
   */
  cancel(): void {
    if (!this.down) return;
    this.down = false;
    if (this.timer !== null) {
      clearTimeout(this.timer);
      this.timer = null;
      return;
    }
    this.endHold(true);
  }

  private startHold(): void {
    this.holding = true;
    if (this.continuous) {
      this.sink.hold(this.scaled(this.speed));
      return;
    }
    // A camera that takes steps only: one now, and one more every so often while the button is held.
    this.sink.nudge(this.direction);
    this.repeat = setInterval(() => {
      this.sink.nudge(this.direction);
    }, NUDGE_REPEAT_MS);
  }

  private endHold(now = false): void {
    if (!this.holding) return;
    this.holding = false;
    if (this.repeat !== null) {
      clearInterval(this.repeat);
      this.repeat = null;
      return;
    }
    this.sink.hold(this.scaled(0), { now });
  }

  /** The axes this button owns, at `speed`, through the one mapping the keys and the joystick use; the others are left to the other buttons. */
  private scaled(speed: number): Partial<PtzVector> {
    const part: Partial<PtzVector> = {};
    const moved = steer(this.direction.pan, this.direction.tilt, speed);
    if (this.direction.pan !== 0) part.pan = moved.pan;
    if (this.direction.tilt !== 0) part.tilt = moved.tilt;
    if (this.direction.zoom !== 0) part.zoom = this.direction.zoom * speed;
    return part;
  }
}
