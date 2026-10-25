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

export interface Velocity {
  pan: number;
  tilt: number;
}

const round = (value: number) => Math.round(value * 1000) / 1000 + 0;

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
  return { pan: round((dx / distance) * speed), tilt: round((-dy / distance) * speed) };
}

/** The velocity of the arrow keys held now: left and down are negative on their axes. */
export function keyVelocity(held: ReadonlySet<string>): Velocity {
  const axis = (plus: string, minus: string) =>
    (held.has(plus) ? 1 : 0) - (held.has(minus) ? 1 : 0);
  return {
    pan: axis('ArrowRight', 'ArrowLeft') * KEY_SPEED,
    tilt: axis('ArrowUp', 'ArrowDown') * KEY_SPEED,
  };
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
