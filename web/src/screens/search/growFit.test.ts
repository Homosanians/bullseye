import { describe, expect, test } from 'vitest';
import { growWithin, type Rect } from './growFit';

const ROOM: Rect = { left: 0, top: 0, width: 1000, height: 600 };

/** The box a picture covers once grown by `scale` about the origin it was given. */
function grownBox(picture: Rect, room: Rect, scale: number) {
  const { originX, originY, scale: grown } = growWithin(picture, room, scale);
  const left = picture.left + originX * (1 - grown);
  const top = picture.top + originY * (1 - grown);
  return {
    left,
    top,
    right: left + picture.width * grown,
    bottom: top + picture.height * grown,
    grown,
  };
}

describe('growWithin', () => {
  test('a picture with room on every side grows from its middle by the asked scale', () => {
    const picture = { left: 400, top: 200, width: 200, height: 100 };
    expect(growWithin(picture, ROOM, 1.5)).toEqual({ originX: 100, originY: 50, scale: 1.5 });
  });

  test('a picture at the right edge grows to the left and stays inside the room', () => {
    const picture = { left: 790, top: 200, width: 200, height: 100 };
    const box = grownBox(picture, ROOM, 1.5);
    expect(box.grown).toBe(1.5);
    expect(box.right).toBeCloseTo(1000);
    expect(box.left).toBeGreaterThanOrEqual(0);
  });

  test('a picture in the top left corner grows down and to the right', () => {
    const picture = { left: 10, top: 5, width: 200, height: 100 };
    const box = grownBox(picture, ROOM, 1.5);
    expect(box.left).toBeCloseTo(0);
    expect(box.top).toBeCloseTo(0);
    expect(box.right).toBeLessThanOrEqual(1000);
  });

  test('a picture at the bottom of the room grows upwards', () => {
    const picture = { left: 400, top: 540, width: 96, height: 54 };
    const box = grownBox(picture, ROOM, 1.8);
    expect(box.bottom).toBeCloseTo(600);
    expect(box.top).toBeGreaterThanOrEqual(0);
  });

  test('a room too small for the asked size makes the picture grow only as much as fits', () => {
    const room = { left: 0, top: 0, width: 300, height: 600 };
    const picture = { left: 20, top: 200, width: 260, height: 146 };
    const box = grownBox(picture, room, 1.5);
    expect(box.grown).toBeCloseTo(300 / 260);
    expect(box.left).toBeGreaterThanOrEqual(-0.001);
    expect(box.right).toBeLessThanOrEqual(300.001);
  });

  test('a picture wider than its room does not shrink', () => {
    const room = { left: 0, top: 0, width: 200, height: 600 };
    const picture = { left: 0, top: 0, width: 260, height: 146 };
    expect(growWithin(picture, room, 1.5).scale).toBe(1);
  });
});
