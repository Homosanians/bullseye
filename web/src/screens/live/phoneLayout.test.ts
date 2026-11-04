import { expect, test } from 'vitest';
import { liveLayout } from './phoneLayout';

test('a phone held upright hides the grid scroller and the camera strip, and shows the Alerts', () => {
  expect(liveLayout({ phoneUpright: true, landscape: false })).toEqual({
    gridScroller: 'hidden',
    alerts: true,
    alertsOverGrid: true,
    stageStrip: false,
    phoneScroller: true,
  });
});

test('an upright tablet stands the grid scroller up as a column, never on its side', () => {
  expect(liveLayout({ phoneUpright: false, landscape: false })).toEqual({
    gridScroller: 'column',
    alerts: false,
    alertsOverGrid: false,
    stageStrip: true,
    phoneScroller: false,
  });
});

test('a phone held sideways stands the grid scroller up too, even a small one that is also narrow', () => {
  for (const phoneUpright of [false, true]) {
    expect(liveLayout({ phoneUpright, landscape: true })).toEqual({
      gridScroller: 'column',
      alerts: false,
      alertsOverGrid: false,
      stageStrip: true,
      phoneScroller: false,
    });
  }
});

test('no shape lays the grid scroller on its side', () => {
  for (const phoneUpright of [false, true])
    for (const landscape of [false, true])
      for (const gridTimeline of [false, true])
        for (const gridPlayback of [false, true])
          expect(['column', 'hidden', 'phoneVertical']).toContain(
            liveLayout({ phoneUpright, landscape, gridTimeline, gridPlayback }).gridScroller,
          );
});

test('on a phone held upright the options stand the grid timeline under the cameras and bring the strip back', () => {
  const phone = { phoneUpright: true, landscape: false };
  // The one-camera view's standing scale, under a block of the cameras that takes the Alerts' place.
  expect(liveLayout({ ...phone, gridTimeline: true })).toMatchObject({
    gridScroller: 'phoneVertical',
    phoneScroller: true,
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

test('the grid’s phone scale is a phone held upright’s only: never on a tablet, a desktop or a phone held sideways', () => {
  for (const shape of [
    { phoneUpright: false, landscape: false },
    { phoneUpright: true, landscape: true },
    { phoneUpright: false, landscape: true },
  ]) {
    for (const option of [{ gridTimeline: true }, { gridPlayback: true }]) {
      expect(liveLayout({ ...shape, ...option }).gridScroller).toBe('column');
    }
  }
});

test('the options change nothing on a tablet, a desktop or a phone held sideways', () => {
  const options = { gridTimeline: true, gridPlayback: true, otherStrip: true };
  for (const shape of [
    { phoneUpright: false, landscape: false },
    { phoneUpright: true, landscape: true },
  ]) {
    expect(liveLayout({ ...shape, ...options })).toEqual(liveLayout(shape));
  }
});
