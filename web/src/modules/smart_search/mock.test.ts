import { expect, test } from 'vitest';
import { ApiError, createApiClient } from '../../api/client';
import { createMockControlPlane } from '../../api/mock';
import { PROBLEM_VALIDATION } from '../../api/types';

const NOW = Date.parse('2026-11-15T12:00:00Z');

/** The demo box as `?modules=smart_search` starts it: the module's models are there, its switch on. */
async function on(options: { smartSearchWorkerAway?: boolean } = {}) {
  const api = createApiClient({
    fetch: createMockControlPlane(NOW, { modelsFor: ['smart_search'], ...options }).fetch,
  });
  await api.updateSettings({ values: { 'analysis.smart_search': true } });
  return api;
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error.problem;
}

const smartSearch = async (api: ReturnType<typeof createApiClient>) =>
  (await api.listModules()).find((module) => module.id === 'smart_search');

test('?modules=smart_search turns it on in the demo', async () => {
  const off = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  // Its models are in the catalogue (to upload, as on the box), so it is off, not unavailable.
  expect(await smartSearch(off)).toMatchObject({ on: false });

  expect(await smartSearch(await on())).toMatchObject({ on: true, state: 'on' });
});

test('a sentence ranks the red jacket on two cameras first, with its reasons and words', async () => {
  const api = await on();
  const answer = await api.smartSearch({ text: 'red jacket' });
  expect(answer.textNotRead).toBeNull();
  expect(
    answer.items
      .slice(0, 2)
      .map((item) => item.cameraId)
      .sort(),
  ).toEqual(['gate', 'yard']);
  const [first] = answer.items;
  // The result is its object's event: its label and type, as any result of that event.
  expect(first).toMatchObject({ label: 'person', type: 'server_analytics.person' });
  expect(first?.reasons).toContainEqual(
    expect.objectContaining({ kind: 'describes', word: 'strong' }),
  );
  expect(first?.reasons).toContainEqual(
    expect.objectContaining({ kind: 'attribute', label: 'upper_color:red', word: 'strong' }),
  );
});

test('a parked car is one scene, and scenes join only for a sentence', async () => {
  const api = await on();
  const scenes = (await api.smartSearch({ text: 'white car parked' })).items.filter(
    (item) => item.kind === 'scene',
  );
  expect(scenes.map((item) => item.id)).toEqual(['ss-scene-1']);
  const scene = await api.getSmartSearchScene('ss-scene-1');
  expect(Date.parse(scene.to) - Date.parse(scene.from)).toBeGreaterThan(2 * 3_600_000);

  const byCamera = await api.smartSearch({ cameras: ['dune'] });
  expect(byCamera.items.every((item) => item.kind === 'event')).toBe(true);
});

test('with the worker away, a sentence is answered as not read, and a too long one is refused', async () => {
  const api = await on({ smartSearchWorkerAway: true });
  const away = await api.smartSearch({ text: 'red jacket' });
  expect(away).toEqual({
    items: [],
    notSearched: [],
    textNotRead: 'worker_away',
    chips: [],
    missingFamily: null,
  });

  // As the box: past 200 characters the sentence is a field error, not a sentence not read.
  const refused = await problemOf(api.smartSearch({ text: 'x'.repeat(201) }));
  expect(refused.type).toBe(PROBLEM_VALIDATION);
});

test('unread, the other words answer newest first, and their items carry no score', async () => {
  const api = await on({ smartSearchWorkerAway: true });
  const answer = await api.smartSearch({ text: 'red jacket', cameras: ['gate', 'yard'] });
  expect(answer.textNotRead).toBe('worker_away');
  expect(answer.items.length).toBeGreaterThan(0);
  expect(answer.items.every((item) => item.score === undefined)).toBe(true);
  expect(answer.items.map((item) => item.from)).toEqual(
    answer.items
      .map((item) => item.from)
      .toSorted()
      .reverse(),
  );
});

test("a camera's name and a day word become chips, and a phrase kept stays in the sentence", async () => {
  const api = await on();
  const answer = await api.smartSearch({ text: 'red jacket at the gate yesterday' });
  expect(answer.chips).toEqual([
    expect.objectContaining({ kind: 'camera', phrase: 'gate', id: 'gate' }),
    expect.objectContaining({ kind: 'day', phrase: 'yesterday', id: null }),
  ]);
  // Yesterday holds none of the seed, which is of today.
  expect(answer.items).toEqual([]);

  const kept = await api.smartSearch({
    text: 'red jacket at the gate yesterday',
    keep: ['yesterday'],
  });
  expect(kept.chips?.map((chip) => chip.kind)).toEqual(['camera']);
  expect(kept.items.map((item) => item.cameraId)).toEqual(['gate']);

  expect(answer.chips).toBeDefined();
  expect((await problemOf(api.smartSearch({ text: 'car', keep: Array(17).fill('x') }))).type).toBe(
    PROBLEM_VALIDATION,
  );

  const russian = await api.smartSearch({ text: 'красная куртка вчера' });
  expect(russian.chips).toEqual([expect.objectContaining({ kind: 'day', phrase: 'вчера' })]);
});

test('cameras where it is off are listed as not searched', async () => {
  const api = createApiClient({
    fetch: createMockControlPlane(NOW, { modelsFor: ['smart_search'] }).fetch,
  });
  await api.updateCameraSettings('gate', { values: { 'analysis.smart_search': true } });
  const answer = await api.smartSearch({ text: 'red jacket' });
  expect(answer.items.map((item) => item.cameraId)).toEqual(['gate']);
  expect(answer.notSearched).toContainEqual(
    expect.objectContaining({ cameraId: 'yard', why: 'module_off' }),
  );
});

test('a search with nothing to find, or too many results asked, is refused', async () => {
  const api = await on();
  expect((await problemOf(api.smartSearch({}))).type).toBe(PROBLEM_VALIDATION);
  expect((await problemOf(api.smartSearch({ text: 'car', limit: 101 }))).type).toBe(
    PROBLEM_VALIDATION,
  );
});

test("an object's attributes carry their words, and the vocabulary its values", async () => {
  const api = await on();
  const object = await api.getSmartSearchObject('ss-object-1');
  expect(object.attributes).toContainEqual(
    expect.objectContaining({ attribute: 'lower_color', value: 'black', word: 'good' }),
  );
  const vocabulary = await api.getSmartSearchVocabulary();
  // Only what the box ships (`attributes.json`), and the probability Strong asks.
  expect(vocabulary.items.map((entry) => entry.attribute)).toEqual([
    'upper_color',
    'lower_color',
    'color',
    'direction',
  ]);
  expect(vocabulary.items.find((entry) => entry.attribute === 'direction')?.values).toContainEqual({
    value: 'towards',
    word: 'towards',
  });
  expect(vocabulary.attributeStrong).toBe(0.8);
});
