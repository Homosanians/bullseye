/*
 * What a press on a pad button means (the PTZ tap brief, 2026-10-27, as another recorder does it): the camera moves from the moment the button goes
 * down until it is let go, in one continuous move that starts slow and reaches the button speed (`RAMP_MS`), and the release sends the Stop and nothing else. There is no
 * tap and no hold to tell apart: a short press is a short move, which the hold keeps going for its shortest move (`MIN_MOVE_MS`) so that it
 * still shows. A camera that takes steps only (no continuous move) is nudged at once and again and again while the button is held.
 *
 * Plain timers, so that fake timers drive it in a test. One of these per button; the part of the move a button owns is its own axis, so two
 * buttons held together (up and right) move the camera both ways.
 */
import type { PtzVector } from './ptzHold';
import { steer } from './ptzMath';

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
  private repeat: ReturnType<typeof setInterval> | null = null;
  private down = false;
  /** How this press moves the camera, fixed when it went down: a held continuous move, or nudges. */
  private holding: 'move' | 'nudges' | null = null;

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

  /** The pointer or the key went down: the camera starts moving now. Pressing a button that is already down does nothing (a key repeating). */
  press(): void {
    if (this.down) return;
    this.down = true;
    if (this.continuous) {
      this.holding = 'move';
      this.sink.hold(this.scaled(this.speed));
      return;
    }
    // A camera that takes steps only: one now, and one more every so often while the button is held.
    this.holding = 'nudges';
    this.sink.nudge(this.direction);
    this.repeat = setInterval(() => {
      this.sink.nudge(this.direction);
    }, NUDGE_REPEAT_MS);
  }

  /** The pointer or the key came up: the Stop (after the shortest move, for a press shorter than it). Nothing else is sent. */
  release(): void {
    if (!this.down) return;
    this.down = false;
    this.end(false);
  }

  /** The press ends in a way that is not a choice: the pointer was lost, the window lost the focus, the pad was turned off. The Stop goes at once. */
  cancel(): void {
    if (!this.down) return;
    this.down = false;
    this.end(true);
  }

  private end(now: boolean): void {
    const holding = this.holding;
    this.holding = null;
    if (this.repeat !== null) {
      clearInterval(this.repeat);
      this.repeat = null;
    }
    if (holding === 'move') this.sink.hold(this.scaled(0), { now });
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
