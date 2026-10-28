import { afterEach, expect, test } from 'vitest';
import { readStripOpen, writeStripOpen } from '../timeline/stripOpen';
import { swipeCloses, SWIPE_CLOSE_PX } from './GridTimelineSheet';
import { liveLayout } from './phoneLayout';

afterEach(() => {
  window.localStorage.clear();
});

test('a phone held upright stands the one-camera scroller up and hides the grid scroller in a sheet', () => {
  expect(liveLayout({ phoneUpright: true, stacked: true, landscape: false })).toEqual({
    stageScroller: 'vertical',
    gridScroller: 'sheet',
    picturesByDefault: true,
    compactBar: true,
  });
});

test('an upright tablet keeps the scrollers on their side, as before', () => {
  expect(liveLayout({ phoneUpright: false, stacked: true, landscape: false })).toEqual({
    stageScroller: 'horizontal',
    gridScroller: 'row',
    picturesByDefault: false,
    compactBar: false,
  });
});

test('a phone held sideways keeps the scrollers on their side, even a small one that is also narrow', () => {
  for (const phoneUpright of [false, true]) {
    expect(liveLayout({ phoneUpright, stacked: phoneUpright, landscape: true })).toEqual({
      stageScroller: 'horizontal',
      gridScroller: 'row',
      picturesByDefault: false,
      compactBar: false,
    });
  }
});

test('a desktop keeps the standing scroller and the grid column', () => {
  expect(liveLayout({ phoneUpright: false, stacked: false, landscape: false })).toEqual({
    stageScroller: 'vertical',
    gridScroller: 'column',
    picturesByDefault: false,
    compactBar: false,
  });
});

test('the event pictures follow the layout until the browser chooses, and then the choice', () => {
  expect(readStripOpen()).toBe(false);
  expect(readStripOpen(true)).toBe(true);
  writeStripOpen(false);
  expect(readStripOpen(true)).toBe(false);
  writeStripOpen(true);
  expect(readStripOpen(false)).toBe(true);
});

test('a swipe down the sheet closes it only past the threshold', () => {
  expect(swipeCloses(100, 100 + SWIPE_CLOSE_PX)).toBe(true);
  expect(swipeCloses(100, 100 + SWIPE_CLOSE_PX - 1)).toBe(false);
  expect(swipeCloses(300, 100)).toBe(false);
});
