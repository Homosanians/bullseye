import type { Locator, Page } from '@playwright/test';
import { expect } from './fixtures';

/*
 * Layout comparisons for the specs. A box read once, straight after a page loads, can be a
 * mid-load layout (fonts not in, text not yet shaped), and a box at a fraction of a pixel differs
 * between two reads under load. So: wait for the fonts, take a baseline only once two reads in a
 * row agree, compare within 1 px, and poll the comparison instead of reading it once.
 */

/** The most two boxes may differ, in pixels, and still be the same box. */
export const TOLERANCE = 1;

export interface Box {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** Two boxes are the same when every edge is within 1 px. */
export function sameBox(a: Box, b: Box) {
  return (
    Math.abs(a.x - b.x) <= TOLERANCE &&
    Math.abs(a.y - b.y) <= TOLERANCE &&
    Math.abs(a.width - b.width) <= TOLERANCE &&
    Math.abs(a.height - b.height) <= TOLERANCE
  );
}

/** Two lists of `[x, y, width, height]` are the same when they are as long and each box matches. */
export function sameBoxes(a: readonly number[][], b: readonly number[][]) {
  return (
    a.length === b.length &&
    a.every((box, at) => {
      const other = b[at];
      return (
        !!other && box.every((value, edge) => Math.abs(value - (other[edge] ?? NaN)) <= TOLERANCE)
      );
    })
  );
}

/** The box of something that is on the screen; fails the test when it is not. */
async function read(locator: Locator): Promise<Box> {
  const box = await locator.boundingBox();
  if (!box) throw new Error('The element has no box: it is not on the screen.');
  return box;
}

/** Waits for the fonts: text is shaped, and the layout with it, before anything is measured. */
export async function fontsReady(page: Page) {
  await page.evaluate(() => document.fonts.ready);
}

/** The box of an element once two reads in a row agree: it has stopped moving. */
export async function settledBox(locator: Locator): Promise<Box> {
  let last = await read(locator);
  await expect
    .poll(async () => {
      const next = await read(locator);
      const steady = sameBox(next, last);
      last = next;
      return steady;
    })
    .toBe(true);
  return last;
}

/** A list of boxes (as `[x, y, width, height]`), once two reads in a row agree. */
export async function settledBoxes(readAll: () => Promise<number[][]>): Promise<number[][]> {
  let last = await readAll();
  await expect
    .poll(async () => {
      const next = await readAll();
      const steady = sameBoxes(next, last);
      last = next;
      return steady;
    })
    .toBe(true);
  return last;
}

/** Waits until an element's box is the one it was (within 1 px). */
export async function expectBoxKept(locator: Locator, before: Box, message = 'box') {
  await expect.poll(async () => sameBox(await read(locator), before), { message }).toBe(true);
}

/** Waits until a list of boxes is the one it was (within 1 px). */
export async function expectBoxesKept(
  readAll: () => Promise<number[][]>,
  before: readonly number[][],
  message = 'boxes',
) {
  await expect.poll(async () => sameBoxes(await readAll(), before), { message }).toBe(true);
}
