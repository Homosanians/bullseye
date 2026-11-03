import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';

/** A fresh browser's other choices: Alerts of every camera, and on a phone neither the docked grid timeline nor the strip. */
const ALERTS = {
  events: 'alerts',
  eventsHidden: [],
  gridTimeline: false,
  otherStrip: false,
  fitWhole: false,
};

/** The module as a page load sees it: nothing held yet, so the browser's storage is read anew. */
async function load() {
  vi.resetModules();
  return import('./livePrefs');
}

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  vi.restoreAllMocks();
  window.localStorage.clear();
});

test('a fresh browser has auto columns and the grid', async () => {
  const { getLivePrefs } = await load();
  expect(getLivePrefs()).toEqual({ columns: 'auto', list: false, thumbs: 'left', ...ALERTS });
});

test('the choice survives a reload', async () => {
  const before = await load();
  before.setLivePrefs({ columns: 4 });
  before.setLivePrefs({ list: true });
  expect(window.localStorage.getItem('bullseye.liveColumns')).toBe('4');
  expect(window.localStorage.getItem('bullseye.liveListMode')).toBe('1');

  const after = await load();
  expect(after.getLivePrefs()).toEqual({ columns: 4, list: true, thumbs: 'left', ...ALERTS });

  after.setLivePrefs({ columns: 'auto', list: false });
  const again = await load();
  expect(again.getLivePrefs()).toEqual({ columns: 'auto', list: false, thumbs: 'left', ...ALERTS });
});

test('the other cameras sit on the left until the browser keeps the bottom', async () => {
  const before = await load();
  expect(before.getLivePrefs().thumbs).toBe('left');
  before.setLivePrefs({ thumbs: 'bottom' });
  expect(window.localStorage.getItem('bullseye.liveThumbs')).toBe('bottom');

  const after = await load();
  expect(after.getLivePrefs().thumbs).toBe('bottom');

  window.localStorage.setItem('bullseye.liveThumbs', 'top');
  const odd = await load();
  expect(odd.getLivePrefs().thumbs).toBe('left');
});

test('a stored value that is not a choice reads as auto', async () => {
  window.localStorage.setItem('bullseye.liveColumns', '9');
  window.localStorage.setItem('bullseye.liveListMode', 'yes');
  const { getLivePrefs } = await load();
  expect(getLivePrefs()).toEqual({ columns: 'auto', list: false, thumbs: 'left', ...ALERTS });
});

test('storage that refuses gives auto and grid and breaks nothing', async () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  const { getLivePrefs, setLivePrefs, useLivePrefs } = await load();
  expect(getLivePrefs()).toEqual({ columns: 'auto', list: false, thumbs: 'left', ...ALERTS });

  const { result } = renderHook(() => useLivePrefs());
  expect(result.current[0]).toEqual({ columns: 'auto', list: false, thumbs: 'left', ...ALERTS });
  // The page still holds the choice for as long as it is open.
  act(() => {
    setLivePrefs({ columns: 2 });
  });
  expect(result.current[0].columns).toBe(2);
});

test('two readers see a change at once', async () => {
  const { useLivePrefs } = await load();
  const first = renderHook(() => useLivePrefs());
  const second = renderHook(() => useLivePrefs());
  expect(second.result.current[0].columns).toBe('auto');

  act(() => {
    first.result.current[1]({ columns: 3 });
  });
  expect(first.result.current[0].columns).toBe(3);
  expect(second.result.current[0].columns).toBe(3);
  expect(second.result.current[0].list).toBe(false);

  // An unchanged value is the same object: nothing renders again for it.
  const held = second.result.current[0];
  act(() => {
    first.result.current[1]({ columns: 3 });
  });
  expect(second.result.current[0]).toBe(held);
});

test('a change made in another tab while nothing listened shows when the options open again', async () => {
  const { getLivePrefs, useLivePrefs } = await load();
  expect(getLivePrefs().columns).toBe('auto');
  // No reader: the storage event of the other tab is not heard.
  window.localStorage.setItem('bullseye.liveColumns', '5');
  const { result } = renderHook(() => useLivePrefs());
  expect(result.current[0].columns).toBe(5);
});

test('a choice the browser would not keep is not undone by reading the browser again', async () => {
  const { setLivePrefs, useLivePrefs } = await load();
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('full');
  });
  setLivePrefs({ columns: 3 });
  const { result } = renderHook(() => useLivePrefs());
  expect(result.current[0].columns).toBe(3);
});

test('a change in another tab of the browser is picked up', async () => {
  const { useLivePrefs } = await load();
  const { result } = renderHook(() => useLivePrefs());
  act(() => {
    window.localStorage.setItem('bullseye.liveColumns', '6');
    window.dispatchEvent(new StorageEvent('storage', { key: 'bullseye.liveColumns' }));
  });
  expect(result.current[0].columns).toBe(6);
});

test('the grid timeline marks alerts of every camera until the browser keeps another choice', async () => {
  const before = await load();
  expect(before.getLivePrefs()).toMatchObject({ events: 'alerts', eventsHidden: [] });
  before.setLivePrefs({ events: 'off', eventsHidden: ['yard'] });
  expect(window.localStorage.getItem('bullseye.liveTimelineEvents')).toBe('off');
  expect(window.localStorage.getItem('bullseye.liveTimelineEventsHidden')).toBe('["yard"]');

  const after = await load();
  expect(after.getLivePrefs()).toMatchObject({ events: 'off', eventsHidden: ['yard'] });
});

test('a left-out list the browser cannot read leaves every camera in', async () => {
  window.localStorage.setItem('bullseye.liveTimelineEventsHidden', '{not json');
  const { getLivePrefs } = await load();
  expect(getLivePrefs().eventsHidden).toEqual([]);
});

test('a phone’s docked grid timeline and strip over one camera are off until chosen, and kept', async () => {
  const before = await load();
  expect(before.getLivePrefs()).toMatchObject({ gridTimeline: false, otherStrip: false });
  before.setLivePrefs({ gridTimeline: true, otherStrip: true });
  expect(window.localStorage.getItem('bullseye.liveGridTimeline')).toBe('1');
  expect(window.localStorage.getItem('bullseye.liveOtherStrip')).toBe('1');

  const after = await load();
  expect(after.getLivePrefs()).toMatchObject({ gridTimeline: true, otherStrip: true });
  after.setLivePrefs({ otherStrip: false });
  expect((await load()).getLivePrefs()).toMatchObject({ gridTimeline: true, otherStrip: false });
});

test('fit whole tiles is off until chosen, kept by the browser, and followed from another tab', async () => {
  const before = await load();
  expect(before.getLivePrefs().fitWhole).toBe(false);
  before.setLivePrefs({ fitWhole: true });
  expect(window.localStorage.getItem('bullseye.liveFitWhole')).toBe('1');

  const after = await load();
  expect(after.getLivePrefs().fitWhole).toBe(true);
  const { result } = renderHook(() => after.useLivePrefs());
  act(() => {
    window.localStorage.setItem('bullseye.liveFitWhole', '0');
    window.dispatchEvent(new StorageEvent('storage', { key: 'bullseye.liveFitWhole' }));
  });
  expect(result.current[0].fitWhole).toBe(false);
});
