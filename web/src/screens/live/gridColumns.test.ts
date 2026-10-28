import { expect, test } from 'vitest';
import { gridColumns } from '../Live';

/** A phone held upright, 390 px wide: the grid's box is the width less the page's padding. */
const phone = { viewportWidth: 390, gridWidth: 358, landscapePhone: false, gap: 8 } as const;

test('the phone’s compact block over the grid timeline shows two columns on Auto', () => {
  expect(gridColumns({ ...phone, phoneBlock: true, count: 10, choice: 'auto' })).toBe(2);
});

test('the block never shows more columns than cameras', () => {
  expect(gridColumns({ ...phone, phoneBlock: true, count: 1, choice: 'auto' })).toBe(1);
});

test('a count chosen under View options wins over the block’s two', () => {
  expect(gridColumns({ ...phone, phoneBlock: true, count: 10, choice: 3 })).toBe(
    gridColumns({ ...phone, count: 10, choice: 3 }),
  );
  expect(gridColumns({ ...phone, phoneBlock: true, count: 10, choice: 1 })).toBe(1);
});
