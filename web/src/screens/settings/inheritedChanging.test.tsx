import { act, renderHook, waitFor } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { Settings } from '../../api/types';
import { useSettingsScope } from './useSettingsScope';

/*
 * A camera's own value equal to the one it inherits is saved only while the global value really
 * changes in the same save (module settings tabs, Task 2 review): a global draft toggled back to
 * what is stored changes nothing, so the camera's edit is no change either.
 */

const PATH = 'analysis.plates';

const layer = (source: 'global' | 'default', value: boolean): Settings => ({
  values: [{ path: PATH, value, source, unit: 'on/off', description: 'Plates.' }],
  revision: 1,
});

function useLayers() {
  const global = useSettingsScope({
    layer: 'global',
    load: () => Promise.resolve(layer('global', true)),
    update: () => Promise.resolve(layer('global', true)),
    ownPaths: [PATH],
    inheritedValue: () => false,
  });
  const camera = useSettingsScope({
    layer: 'camera',
    // The camera inherits the global value: on.
    load: () => Promise.resolve(layer('global', true)),
    update: () => Promise.resolve(layer('global', true)),
    ownPaths: [PATH],
    inheritedValue: (path) => global.stored(path)?.value,
    inheritedSettled: (path) => global.draft[path] === undefined,
    inheritedChanging: (path) => global.changed([path]).length > 0,
  });
  return { global, camera };
}

async function loaded() {
  const hook = renderHook(useLayers);
  await waitFor(() => {
    expect(hook.result.current.global.settings).not.toBeNull();
    expect(hook.result.current.camera.settings).not.toBeNull();
  });
  return hook;
}

test("a camera's value equal to the inherited one is kept while the global value changes", async () => {
  const { result } = await loaded();
  act(() => {
    result.current.global.setDraft(PATH, { wire: false, complete: true });
  });
  act(() => {
    result.current.camera.setDraft(PATH, { wire: true, complete: true });
  });
  expect(result.current.camera.changed()).toEqual([PATH]);
});

test('a global draft toggled back to its stored value makes the camera edit no change', async () => {
  const { result } = await loaded();
  act(() => {
    result.current.global.setDraft(PATH, { wire: false, complete: true });
  });
  act(() => {
    result.current.global.setDraft(PATH, { wire: true, complete: true });
  });
  act(() => {
    result.current.camera.setDraft(PATH, { wire: true, complete: true });
  });
  expect(result.current.global.changed()).toEqual([]);
  expect(result.current.camera.changed()).toEqual([]);
});
