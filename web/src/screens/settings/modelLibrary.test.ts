import { expect, test } from 'vitest';
import type { ModelCard } from '../../api/types';
import { libraryRows, setFacts, setNeeds, testSize, toBgr } from './ModelLibrary';

const model = (name: string, extra: Partial<ModelCard> = {}): ModelCard => ({
  name,
  version: '1',
  task: 'image_embed',
  module: 'smart_search',
  family: 'embed',
  size: 100,
  licence: 'MIT',
  licenceUrl: null,
  trainingData: 'not recorded',
  state: 'installed',
  custom: false,
  downloadable: true,
  offered: false,
  inUse: false,
  done: null,
  inferenceMs: null,
  notTakenByAiHost: false,
  notLoadedByAiHost: false,
  refusedByAiHost: false,
  usage: 'not_used',
  choice: null,
  set: null,
  ...extra,
});
const set = (value: string, complete: boolean) => ({
  setting: 'smart_search.model',
  value,
  label: value.toUpperCase(),
  complete,
});
const choice = (value: string) => ({ setting: 'smart_search.model', value, label: value });

test('the models of a set are one row, where its first model stands; a model of no set keeps its own', () => {
  const rows = libraryRows([
    model('a-image', { set: set('a', true) }),
    model('lone'),
    model('b-image', { set: set('b', false) }),
    model('a-text', { set: set('a', true) }),
    model('b-text', { set: set('b', false) }),
  ]);
  expect(
    rows.map((row) => ('models' in row ? row.models.map((one) => one.name) : row.name)),
  ).toEqual([['a-image', 'a-text'], 'lone', ['b-image', 'b-text']]);
});

test('a set that cannot be used says why: the one model missing by name, both, or their versions', () => {
  const row = (complete: boolean, ...models: ModelCard[]) => ({
    key: 'k',
    set: set('a', complete),
    models,
  });
  expect(setNeeds(row(true, model('a-image'), model('a-text')))).toBeNull();
  expect(
    setNeeds(row(false, model('a-image'), model('a-text', { state: 'not_installed' }))),
  ).toEqual({ kind: 'one', model: 'a-text' });
  expect(
    setNeeds(
      row(
        false,
        model('a-image', { state: 'not_installed' }),
        model('a-text', { state: 'downloading' }),
      ),
    ),
  ).toEqual({ kind: 'all' });
  expect(setNeeds(row(false, model('a-image'), model('a-text', { version: '2' })))).toEqual({
    kind: 'sameVersion',
  });
});

test("a set's facts: one size, its state as a whole, and what its one action does", () => {
  const whole = setFacts([
    model('a-image', { usage: 'fallback', set: set('a', true), choice: choice('a') }),
    model('a-text', { usage: 'fallback', set: set('a', true), choice: choice('a') }),
  ]);
  expect(whole).toMatchObject({ size: 200, state: 'installed', usage: 'fallback', missing: [] });
  expect(whole.chooser?.name).toBe('a-image');

  const part = setFacts([
    model('b-image', { set: set('b', false) }),
    model('b-text', { set: set('b', false), state: 'not_installed', size: 50 }),
  ]);
  expect(part).toMatchObject({ size: 150, state: 'partly', usage: 'not_used', chooser: null });
  expect(part.missing.map((one) => one.name)).toEqual(['b-text']);

  const none = setFacts([
    model('c-image', { set: set('c', false), state: 'not_installed' }),
    model('c-text', { set: set('c', false), state: 'downloading', done: 10 }),
  ]);
  expect(none.state).toBe('downloading');
  expect(none.missing.map((one) => one.name)).toEqual(['c-image']);
  expect(none.downloading.map((one) => one.name)).toEqual(['c-text']);

  expect(
    setFacts([
      model('d-image', { set: set('d', true), usage: 'in_use' }),
      model('d-text', { set: set('d', true), usage: 'in_use' }),
    ]).usage,
  ).toBe('in_use');
});

test('a picture goes to the AI host as BGR rows', () => {
  const rgba = new Uint8ClampedArray([10, 20, 30, 255, 40, 50, 60, 255]);
  expect([...toBgr(rgba, 2, 1)]).toEqual([30, 20, 10, 60, 50, 40]);
});

test('a picture is tested at its own size, or smaller to fit the limits, keeping its shape', () => {
  expect(testSize(640, 480)).toEqual({ width: 640, height: 480 });
  expect(testSize(2560, 1440)).toEqual({ width: 1280, height: 720 });
  const square = testSize(2000, 2000);
  expect(square.width * square.height).toBeLessThanOrEqual(1280 * 960);
  expect(square.width).toBe(square.height);
});
