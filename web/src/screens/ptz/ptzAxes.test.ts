/*
 * PTZ round 2: the keys, the joystick and the buttons go through one mapping (`steer`). A camera that acts on the sign of an axis
 * and not its size (the owner's NVT, whose joystick left and right went down) is sent an exact zero on an axis that is not asked for.
 */
import { expect, test, vi } from 'vitest';
import { ButtonPress, TAP_MS } from './ptzButtons';
import type { PtzVector } from './ptzHold';
import { KEY_SPEED, MIN_SPEED, SNAP_DEGREES, keyVelocity, padVelocity, steer } from './ptzMath';

const R = 60;

/** Where a direction points, as signs: what a sign-only camera would do. */
const signs = (velocity: { pan: number; tilt: number }) => ({
  pan: Math.sign(velocity.pan) + 0,
  tilt: Math.sign(velocity.tilt) + 0,
});

/** What a button sends while held, through its sink. */
function heldButton(direction: PtzVector, speed: number): Partial<PtzVector> {
  let sent: Partial<PtzVector> = {};
  const press = new ButtonPress(
    {
      hold: (part) => {
        sent = { ...sent, ...part };
      },
      nudge: () => undefined,
    },
    direction,
  );
  press.configure(speed, true);
  vi.useFakeTimers();
  press.press();
  vi.advanceTimersByTime(TAP_MS + 1);
  vi.useRealTimers();
  return sent;
}

const TABLE = [
  {
    name: 'left',
    keys: ['ArrowLeft'],
    drag: [-1, 0],
    button: { pan: -1, tilt: 0, zoom: 0 },
    want: { pan: -1, tilt: 0 },
  },
  {
    name: 'right',
    keys: ['ArrowRight'],
    drag: [1, 0],
    button: { pan: 1, tilt: 0, zoom: 0 },
    want: { pan: 1, tilt: 0 },
  },
  {
    name: 'up',
    keys: ['ArrowUp'],
    drag: [0, -1],
    button: { pan: 0, tilt: 1, zoom: 0 },
    want: { pan: 0, tilt: 1 },
  },
  {
    name: 'down',
    keys: ['ArrowDown'],
    drag: [0, 1],
    button: { pan: 0, tilt: -1, zoom: 0 },
    want: { pan: 0, tilt: -1 },
  },
] as const;

test.each(TABLE)(
  '$name is the same axis from the keys, the joystick and the buttons',
  ({ keys, drag, button, want }) => {
    expect(signs(keyVelocity(new Set(keys)))).toEqual(want);
    expect(signs(padVelocity(drag[0] * R, drag[1] * R, R))).toEqual(want);
    const held = heldButton(button, 0.5);
    expect(signs({ pan: held.pan ?? 0, tilt: held.tilt ?? 0 })).toEqual(want);
  },
);

test('a joystick drag a little off the horizontal sends no tilt at all', () => {
  // A thumb dragged left and a few pixels low (the NVT moved down for this).
  for (const below of [1, 4, 8, 15]) {
    const left = padVelocity(-R, below, R);
    const right = padVelocity(R, -below, R);
    expect(Object.is(left.tilt, 0)).toBe(true);
    expect(left.pan).toBeLessThan(0);
    expect(Object.is(right.tilt, 0)).toBe(true);
    expect(right.pan).toBeGreaterThan(0);
  }
});

test('a drag within the snap angle of an axis is that axis, and one between them is a real diagonal', () => {
  const angle = (degrees: number) => {
    const radians = (degrees * Math.PI) / 180;
    return padVelocity(Math.cos(radians) * R, -Math.sin(radians) * R, R);
  };
  expect(angle(SNAP_DEGREES - 1).tilt).toBe(0);
  expect(angle(90 - (SNAP_DEGREES - 1)).pan).toBe(0);
  const diagonal = angle(45);
  expect(diagonal.pan).toBeGreaterThan(0);
  expect(diagonal.tilt).toBeCloseTo(diagonal.pan, 3);
});

test('steer keeps the speed it is given and never sends a speed too small to move', () => {
  expect(steer(-1, 0, KEY_SPEED)).toEqual({ pan: -KEY_SPEED, tilt: 0 });
  expect(steer(0, 0, 0.5)).toEqual({ pan: 0, tilt: 0 });
  expect(steer(1, 0, 0)).toEqual({ pan: 0, tilt: 0 });
  expect(steer(1, 0, 0.001)).toEqual({ pan: MIN_SPEED, tilt: 0 });
  const two = steer(1, 1, KEY_SPEED);
  expect(Math.hypot(two.pan, two.tilt)).toBeCloseTo(KEY_SPEED, 3);
});
