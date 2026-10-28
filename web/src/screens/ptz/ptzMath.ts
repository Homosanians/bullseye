/*
 * The joystick's arithmetic, pure: where the thumb is on the pad becomes a speed for the camera.
 * Velocities are what the API takes, -1..1 with pan right, tilt up and zoom in positive.
 */

/** Inside this share of the pad's radius the camera stands still: a thumb resting on the centre moves nothing. */
export const DEAD_ZONE = 0.15;
/** The speed rises with this power of the distance past the dead zone: fine control near the centre, full speed at the rim. */
export const SPEED_CURVE = 2;
/** The fastest the pad ever asks for: a full push is this share of the camera's range, never all of it. */
export const MAX_SPEED = 0.8;
/** The speed of a press on the optical zoom buttons or the zoom keys. */
export const ZOOM_SPEED = 0.4;
/** The speed of an arrow key on the pad: a steady, not a fast, move. */
export const KEY_SPEED = 0.4;

/**
 * A direction within this many degrees of an axis is that axis, with an exact zero on the other (PTZ round 2): a camera that acts on the sign of
 * each axis, as cheap ones do, moved down for a joystick dragged left a few pixels low. Between the snaps a diagonal is kept as dragged.
 */
export const SNAP_DEGREES = 20;
/** The least speed sent on an axis that moves: a camera told less than this does not move at all, or (a sign-only one) moves at full speed. */
export const MIN_SPEED = 0.05;

export interface Velocity {
  pan: number;
  tilt: number;
}

const round = (value: number) => Math.round(value * 1000) / 1000 + 0;

/**
 * The one mapping of a direction to a velocity, for the keys, the joystick and the buttons alike: `x` right and `y` up (any length) at `speed`
 * (0..1). Snapped to an axis within `SNAP_DEGREES`, never below `MIN_SPEED`, never negative zero.
 */
export function steer(x: number, y: number, speed: number): Velocity {
  const length = Math.hypot(x, y);
  if (length === 0 || !(speed > 0)) return { pan: 0, tilt: 0 };
  const size = Math.max(MIN_SPEED, Math.min(1, speed));
  const degrees = (Math.atan2(Math.abs(y), Math.abs(x)) * 180) / Math.PI;
  if (degrees <= SNAP_DEGREES) return { pan: round(Math.sign(x) * size), tilt: 0 };
  if (degrees >= 90 - SNAP_DEGREES) return { pan: 0, tilt: round(Math.sign(y) * size) };
  return { pan: round((x / length) * size), tilt: round((y / length) * size) };
}

/**
 * The velocity for a thumb `dx` right and `dy` down (screen pixels) from the centre of a pad of `radius` pixels.
 * Past the rim it is the rim's: dragging far out does not go faster. Tilt is up-positive, so `dy` flips.
 */
export function padVelocity(dx: number, dy: number, radius: number): Velocity {
  if (!(radius > 0)) return { pan: 0, tilt: 0 };
  const distance = Math.hypot(dx, dy);
  const share = Math.min(1, distance / radius);
  if (share <= DEAD_ZONE || distance === 0) return { pan: 0, tilt: 0 };
  const speed = MAX_SPEED * ((share - DEAD_ZONE) / (1 - DEAD_ZONE)) ** SPEED_CURVE;
  return steer(dx, -dy, speed);
}

/** The velocity of the arrow keys held now: left and down are negative on their axes; two keys are a diagonal at the same speed. */
export function keyVelocity(held: ReadonlySet<string>): Velocity {
  const axis = (plus: string, minus: string) =>
    (held.has(plus) ? 1 : 0) - (held.has(minus) ? 1 : 0);
  return steer(axis('ArrowRight', 'ArrowLeft'), axis('ArrowUp', 'ArrowDown'), KEY_SPEED);
}

/** The zoom velocity of the keys: `+` (or `=`) in, `-` out; both cancel. */
export function zoomKeyVelocity(held: ReadonlySet<string>): number {
  const inward = held.has('+') || held.has('=');
  const outward = held.has('-') || held.has('_');
  return (inward ? ZOOM_SPEED : 0) - (outward ? ZOOM_SPEED : 0);
}

/** Where the knob is drawn for a velocity, as fractions of the radius (screen y down): the inverse of the pad, roughly. */
export function knobOffset(velocity: Velocity): { x: number; y: number } {
  const speed = Math.hypot(velocity.pan, velocity.tilt);
  if (speed === 0) return { x: 0, y: 0 };
  const share = DEAD_ZONE + (1 - DEAD_ZONE) * Math.min(1, speed / MAX_SPEED) ** (1 / SPEED_CURVE);
  return { x: (velocity.pan / speed) * share, y: (-velocity.tilt / speed) * share };
}
