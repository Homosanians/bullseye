import { expect, test } from 'vitest';
import {
  ALL_CAMERAS,
  cameraFilterOf,
  camerasTicked,
  cameraItemId,
  camerasMatching,
  camerasShown,
  cameraTreeChange,
  cameraTreeChecked,
} from './cameraTree';

const shown = ['door', 'gate', 'yard'];
const set = (...ids: string[]) => new Set(ids);
const rows = (...ids: string[]) => ids.map(cameraItemId);

test('the parent is ticked while any shown camera is, and clear while none is', () => {
  expect(cameraTreeChecked(shown, [])).toEqual(set());
  expect(cameraTreeChecked(shown, ['yard'])).toEqual(set(ALL_CAMERAS, ...rows('yard')));
  // A chosen camera that is not shown does not tick the parent.
  expect(cameraTreeChecked(shown, ['ghost'])).toEqual(set());
});

test('a clear parent ticks every shown camera', () => {
  const before = cameraTreeChecked(shown, []);
  expect(cameraTreeChange(shown, shown, [], before, set(ALL_CAMERAS))).toEqual(shown);
});

test('a mixed parent ticks the rest and a ticked parent clears them all', () => {
  const some = cameraTreeChecked(shown, ['yard']);
  const mixedClick = set(ALL_CAMERAS, ...rows(...shown));
  expect(cameraTreeChange(shown, shown, ['yard'], some, mixedClick)).toEqual([
    'yard',
    'door',
    'gate',
  ]);
  const all = cameraTreeChecked(shown, shown);
  expect(cameraTreeChange(shown, shown, shown, all, set())).toEqual([]);
});

test('one camera ticks or clears only itself', () => {
  const before = cameraTreeChecked(shown, ['yard']);
  expect(
    cameraTreeChange(shown, shown, ['yard'], before, set(ALL_CAMERAS, ...rows('yard', 'gate'))),
  ).toEqual(['yard', 'gate']);
  expect(cameraTreeChange(shown, shown, ['yard'], before, set(ALL_CAMERAS))).toEqual([]);
});

test('while the list is searched the chosen cameras stay listed and the parent acts on the matching ones only', () => {
  const cameras = [
    { id: 'door', name: 'Door' },
    { id: 'gate', name: 'Gate' },
    { id: 'hall', name: 'Hall' },
    { id: 'gantry', name: 'Gantry' },
  ];
  const matching = camerasMatching(cameras, ' GA ').map((camera) => camera.id);
  expect(matching).toEqual(['gate', 'gantry']);
  // Door is chosen and does not match: it stays in the list, in its place, so it can be cleared.
  const listed = camerasShown(cameras, ' GA ', ['door']).map((camera) => camera.id);
  expect(listed).toEqual(['door', 'gate', 'gantry']);

  // Door alone ticked shows the parent mixed; its click ticks the matching cameras.
  const before = cameraTreeChecked(listed, ['door']);
  expect(before).toEqual(set(ALL_CAMERAS, ...rows('door')));
  const mixedClick = set(ALL_CAMERAS, ...rows(...listed));
  const ticked = cameraTreeChange(listed, matching, ['door'], before, mixedClick);
  expect(ticked).toEqual(['door', 'gate', 'gantry']);
  // Cleared, the parent clears the matching cameras and leaves Door alone.
  const all = cameraTreeChecked(listed, ticked);
  expect(cameraTreeChange(listed, matching, ticked, all, set())).toEqual(['door']);
  // Door's own box clears it.
  expect(cameraTreeChange(listed, matching, ['door'], before, set(ALL_CAMERAS))).toEqual([]);
});

test('no camera filter ticks every camera, none ticks none, and a choice ticks only its cameras', () => {
  expect(camerasTicked(shown, { chosen: [], none: false })).toEqual(shown);
  expect(camerasTicked(shown, { chosen: [], none: true })).toEqual([]);
  expect(camerasTicked(shown, { chosen: ['gate'], none: false })).toEqual(['gate']);
});

test('all cameras ticked is no filter, none ticked shows none, and some ticked filters to them', () => {
  expect(cameraFilterOf(shown, ['yard', 'door', 'gate'])).toEqual({ chosen: [], none: false });
  expect(cameraFilterOf(shown, [])).toEqual({ chosen: [], none: true });
  expect(cameraFilterOf(shown, ['gate'])).toEqual({ chosen: ['gate'], none: false });
});
