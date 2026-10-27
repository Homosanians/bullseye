import { expect, test } from 'vitest';
import {
  ALL_CAMERAS,
  cameraItemId,
  camerasMatching,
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
  expect(cameraTreeChange(shown, [], before, set(ALL_CAMERAS))).toEqual(shown);
});

test('a mixed parent ticks the rest and a ticked parent clears them all', () => {
  const some = cameraTreeChecked(shown, ['yard']);
  const mixedClick = set(ALL_CAMERAS, ...rows(...shown));
  expect(cameraTreeChange(shown, ['yard'], some, mixedClick)).toEqual(['yard', 'door', 'gate']);
  const all = cameraTreeChecked(shown, shown);
  expect(cameraTreeChange(shown, shown, all, set())).toEqual([]);
});

test('one camera ticks or clears only itself', () => {
  const before = cameraTreeChecked(shown, ['yard']);
  expect(
    cameraTreeChange(shown, ['yard'], before, set(ALL_CAMERAS, ...rows('yard', 'gate'))),
  ).toEqual(['yard', 'gate']);
  expect(cameraTreeChange(shown, ['yard'], before, set(ALL_CAMERAS))).toEqual([]);
});

test('while the list is searched the parent acts on the matching cameras only', () => {
  const cameras = [
    { id: 'door', name: 'Door' },
    { id: 'gate', name: 'Gate' },
    { id: 'gantry', name: 'Gantry' },
  ];
  const matching = camerasMatching(cameras, ' GA ').map((camera) => camera.id);
  expect(matching).toEqual(['gate', 'gantry']);
  // Door stays chosen when the matching cameras are ticked, then cleared.
  const before = cameraTreeChecked(matching, ['door']);
  expect(before).toEqual(set());
  const ticked = cameraTreeChange(matching, ['door'], before, set(ALL_CAMERAS));
  expect(ticked).toEqual(['door', 'gate', 'gantry']);
  const all = cameraTreeChecked(matching, ticked);
  expect(cameraTreeChange(matching, ticked, all, set())).toEqual(['door']);
});
