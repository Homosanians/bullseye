import { expect, test } from 'vitest';
import { niceMax, smoothPath, smoothPathWithGaps, tooltipLeft } from './chartScale';

test('niceMax rounds up to 1, 2, 2.5 or 5 times a power of ten', () => {
  expect(niceMax(93)).toBe(100);
  expect(niceMax(7100)).toBe(10000);
  expect(niceMax(0)).toBe(1);
  expect(niceMax(100)).toBe(100);
  expect(niceMax(1.7)).toBe(2);
  expect(niceMax(2.1)).toBe(2.5);
  expect(niceMax(3)).toBe(5);
  expect(niceMax(0.3)).toBe(0.5);
  expect(niceMax(-4)).toBe(1);
  expect(niceMax(Number.NaN)).toBe(1);
});

test('smoothPath joins the points with cubic curves through the midpoints', () => {
  expect(smoothPath([])).toBe('');
  expect(smoothPath([[0, 10]])).toBe('M0,10');
  expect(
    smoothPath([
      [0, 10],
      [10, 20],
    ]),
  ).toBe('M0,10 C5,10 5,20 10,20');
});

test('a null value splits the line', () => {
  const d = smoothPathWithGaps([
    [0, 10],
    [1, 20],
    [2, null],
    [3, 30],
    [4, 40],
  ]);

  expect(d.match(/M/g)).toHaveLength(2);
  expect(d).toContain('M3,30');
  expect(d).not.toContain('NaN');
  expect(d).not.toMatch(/null/);
});

test('the tooltip sits beside the crosshair and never outside its box', () => {
  expect(tooltipLeft(10, 50, 200)).toBe(18);
  expect(tooltipLeft(190, 50, 200)).toBe(132);
  expect(tooltipLeft(100, 150, 160)).toBe(10);
  expect(tooltipLeft(20, 150, 160)).toBe(0);
  expect(tooltipLeft(100, 300, 200)).toBe(0);
});
