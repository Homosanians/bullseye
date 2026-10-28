import { afterEach, expect, test } from 'vitest';
import { readStripOpen, writeStripOpen } from '../timeline/stripOpen';
import { liveLayout } from './phoneLayout';

afterEach(() => {
  window.localStorage.clear();
});

test('a phone held upright stands the one-camera scroller up, hides the grid scroller and the camera strip, and shows the Alerts', () => {
  expect(liveLayout({ phoneUpright: true, stacked: true, landscape: false })).toEqual({
    stageScroller: 'vertical',
    gridScroller: 'hidden',
    picturesByDefault: true,
    alerts: true,
    alertsOverGrid: true,
    stageStrip: false,
    phoneScroller: true,
  });
});

test('an upright tablet keeps the scrollers on their side, as before', () => {
  expect(liveLayout({ phoneUpright: false, stacked: true, landscape: false })).toEqual({
    stageScroller: 'horizontal',
    gridScroller: 'row',
    picturesByDefault: false,
    alerts: false,
    alertsOverGrid: false,
    stageStrip: true,
    phoneScroller: false,
  });
});

test('a phone held sideways keeps the scrollers on their side, even a small one that is also narrow', () => {
  for (const phoneUpright of [false, true]) {
    expect(liveLayout({ phoneUpright, stacked: phoneUpright, landscape: true })).toEqual({
      stageScroller: 'horizontal',
      gridScroller: 'row',
      picturesByDefault: false,
      alerts: false,
      alertsOverGrid: false,
      stageStrip: true,
      phoneScroller: false,
    });
  }
});

test('a desktop keeps the standing scroller and the grid column', () => {
  expect(liveLayout({ phoneUpright: false, stacked: false, landscape: false })).toEqual({
    stageScroller: 'vertical',
    gridScroller: 'column',
    picturesByDefault: false,
    alerts: false,
    alertsOverGrid: false,
    stageStrip: true,
    phoneScroller: false,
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

test('on a phone held upright the options stand the grid timeline under the cameras and bring the strip back', () => {
  const phone = { phoneUpright: true, stacked: true, landscape: false };
  // The one-camera view's standing scale, under a block of the cameras that takes the Alerts' place.
  expect(liveLayout({ ...phone, gridTimeline: true })).toMatchObject({
    gridScroller: 'phoneVertical',
    phoneScroller: true,
    picturesByDefault: true,
    alerts: true,
    alertsOverGrid: false,
    stageStrip: false,
  });
  expect(liveLayout({ ...phone, otherStrip: true })).toMatchObject({
    gridScroller: 'hidden',
    alertsOverGrid: true,
    stageStrip: true,
  });
  // The grid playing a recording (Recordings) stands it there whatever the option.
  expect(liveLayout({ ...phone, gridPlayback: true })).toMatchObject({
    gridScroller: 'phoneVertical',
    alertsOverGrid: false,
  });
});

test('the grid’s standing scale is a phone held upright’s only: never on a tablet, a desktop or a phone held sideways', () => {
  for (const shape of [
    { phoneUpright: false, stacked: true, landscape: false },
    { phoneUpright: false, stacked: false, landscape: false },
    { phoneUpright: true, stacked: true, landscape: true },
    { phoneUpright: false, stacked: false, landscape: true },
  ]) {
    for (const option of [{ gridTimeline: true }, { gridPlayback: true }]) {
      expect(liveLayout({ ...shape, ...option }).gridScroller).not.toBe('phoneVertical');
    }
  }
});

test('the options change nothing on a tablet, a desktop or a phone held sideways', () => {
  const options = { gridTimeline: true, gridPlayback: true, otherStrip: true };
  for (const shape of [
    { phoneUpright: false, stacked: true, landscape: false },
    { phoneUpright: false, stacked: false, landscape: false },
    { phoneUpright: true, stacked: true, landscape: true },
  ]) {
    expect(liveLayout({ ...shape, ...options })).toEqual(liveLayout(shape));
  }
});
