import { expect, test } from 'vitest';
import { ApiError, createApiClient } from '../../api/client';
import { createMockControlPlane } from '../../api/mock';
import {
  PROBLEM_CALIBRATION_NOT_PROPOSED,
  PROBLEM_MODULE_OFF,
  PROBLEM_VALIDATION,
} from '../../api/types';
import manifest from './manifest.json';
import { createFacesMock } from './mock';

const NOW = Date.parse('2026-11-04T12:00:00Z');

/** The demo box with the face models' tasks in its catalogue, which the real one has none of yet. */
function box() {
  return createApiClient({
    fetch: createMockControlPlane(NOW, { catalogued: manifest.models }).fetch,
  });
}

async function on() {
  const api = box();
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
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

const faces = async (api: ReturnType<typeof box>) =>
  (await api.listModules()).find((module) => module.id === 'faces');

test('with no face model in the catalogue, faces are not available and their switch is refused', async () => {
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  expect(await faces(api)).toMatchObject({ on: false, state: 'unavailable' });
  const problem = await problemOf(
    api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } }),
  );
  expect(problem.type).toBe(PROBLEM_VALIDATION);
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': false } });
});

test('face recognition is a module that is off on a new box, and on for one camera is on', async () => {
  const api = box();
  expect(await faces(api)).toMatchObject({
    on: false,
    state: 'off',
    onCameras: [],
    switch: 'analysis.face_recognition',
    apiPrefix: '/api/v1/faces',
  });
  await api.updateCameraSettings('gate', { values: { 'analysis.face_recognition': true } });
  // On, catalogued but not downloaded: the box says it needs them.
  expect(await faces(api)).toMatchObject({ on: true, state: 'needs_models', onCameras: ['gate'] });
});

test('a write while face recognition is off answers module-off, and its reads still answer', async () => {
  const api = box();
  expect((await problemOf(api.createFaceList({ name: 'VIP' }))).type).toBe(PROBLEM_MODULE_OFF);
  expect(await api.listFaceLists()).toHaveLength(1);
  expect((await api.listFaceSightings()).items).toHaveLength(4);
});

test('every claim carries its method and confidence, and none is "high" before calibration', async () => {
  const api = box();
  const { items } = await api.listFaceSightings();
  const named = items.find((one) => one.identity !== null);
  expect(named).toMatchObject({ method: 'face', confidence: 0.82, word: 'likely' });
  expect(named?.lists.map((list) => list.name)).toEqual(['Staff']);
  const suggested = items.find((one) => one.suggestion !== null);
  expect(suggested).toMatchObject({ identity: null, method: 'face_crops_body', word: null });
  expect(items.every((one) => one.word !== 'high')).toBe(true);
  expect((await api.listFaceSightings({ unknown: true })).items).toHaveLength(2);
  expect((await api.listFaceSightings({ list: 'face-list-staff' })).items).toHaveLength(2);
});

test("a camera's own match threshold decides its sightings' confidence word", async () => {
  const api = box();
  const named = async () =>
    (await api.listFaceSightings()).items.find((one) => one.id === 'face-1');
  expect((await named())?.word).toBe('likely');
  await api.updateCameraSettings('gate', { values: { 'faces.match_threshold': 0.9 } });
  expect((await named())?.word).toBeNull();
  await api.updateCameraSettings('yard', { values: { 'faces.match_threshold': 0.3 } });
  expect((await named())?.word).toBeNull();
});

test('a sighting enrols a person, who goes on a list and shows there', async () => {
  const api = await on();
  const person = await api.createFaceIdentity({ name: 'Person C', sightingId: 'face-3' });
  expect(person.samples).toHaveLength(1);
  expect(person.samples[0]).toMatchObject({ source: 'sighting', sightingId: 'face-3' });
  const list = await api.createFaceList({ name: 'VIP' });
  await api.addFaceListMember(list.id, { identityId: person.id });
  expect((await api.listFaceListMembers(list.id)).map((member) => member.name)).toEqual([
    'Person C',
  ]);
  await api.removeFaceListMember(list.id, person.id);
  expect(await api.listFaceListMembers(list.id)).toEqual([]);
});

test('a sample is removed by both ids', async () => {
  const api = await on();
  const sample = await api.addFaceSample('person-b', { sightingId: 'face-3' });
  expect((await api.getFaceIdentity('person-b')).samples).toHaveLength(2);
  await api.removeFaceSample('person-b', sample.id);
  expect((await api.getFaceIdentity('person-b')).samples).toHaveLength(1);
});

test('deleting a person takes their samples, list rows and every sighting that named or suggested them', async () => {
  const api = await on();
  await api.deleteFaceIdentity('person-a');
  expect((await api.listFaceIdentities()).map((person) => person.id)).toEqual(['person-b']);
  expect(await api.listFaceListMembers('face-list-staff')).toEqual([]);
  expect((await api.listFaceSightings()).items.map((one) => one.id)).toEqual(['face-3']);
});

test('naming an unknown group makes one person on the lists chosen, and the group is gone', async () => {
  const api = await on();
  const { items, truncated } = await api.listUnknownFaceGroups();
  expect(truncated).toBe(false);
  const [group] = items;
  expect(group).toMatchObject({ id: 'group-1', count: 6, cameras: ['gate', 'dune'] });
  const person = await api.nameFaceGroup(group?.id ?? '', {
    name: 'Person D',
    listIds: ['face-list-staff'],
  });
  // Its best 5 faces become the person's samples.
  expect(person.samples).toHaveLength(5);
  expect(person.lists.map((list) => list.name)).toEqual(['Staff']);
  expect((await api.listUnknownFaceGroups()).items.map((one) => one.id)).not.toContain('group-1');
  // The same request again a moment later (a double submit): the same person, not a second one.
  const again = await api.nameFaceGroup(group?.id ?? '', {
    name: 'Person D',
    listIds: ['face-list-staff'],
  });
  expect(again.id).toBe(person.id);
  expect((await api.listFaceIdentities()).filter((one) => one.name === 'Person D')).toHaveLength(1);
});

test('a group with no face fit to be a sample is not among the unknown faces', async () => {
  const api = await on();
  const ids = (await api.listUnknownFaceGroups()).items.map((one) => one.id);
  // Group 5's faces are all too blurry or too small to add to a person.
  expect(ids).not.toContain('group-5');
  expect(ids).toContain('group-1');
});

test('calibration proposes nothing until enough matches are reviewed', async () => {
  const api = await on();
  await api.setFaceVerdict('face-1', 'right');
  expect(await api.getFaceCalibration()).toEqual({
    reviewed: 1,
    wrong: 0,
    proposed: null,
    current: 0.28,
    calibrated: false,
    calibratedAt: null,
    calibratedThreshold: null,
    rule: null,
    lowerNeeds: null,
  });
  expect(await problemOf(api.acceptFaceCalibration(0.35))).toMatchObject({
    status: 409,
    type: PROBLEM_CALIBRATION_NOT_PROPOSED,
  });
  expect((await problemOf(api.setFaceVerdict('face-3', 'wrong'))).type).toBe(PROBLEM_VALIDATION);
});

test('a suggestion is reviewed too, and counts towards calibration', async () => {
  const api = await on();
  await api.setFaceVerdict('face-2', 'wrong');
  expect(await api.getFaceCalibration()).toMatchObject({ reviewed: 1, wrong: 1 });
});

test('a viewer reads unknown faces only from cameras whose recordings they may watch', () => {
  // A face is read with its camera's recordings, an unknown one too.
  const { handlers } = createFacesMock({
    now: NOW,
    mayPlayBack: (camera) => camera !== 'gate',
    level: () => 'view',
    isOn: () => true,
    threshold: () => 0.28,
    highMargin: () => 0.05,
    userName: () => 'Ann',
  });
  const query = new URLSearchParams();
  const groups = handlers['GET faces/unknown-groups'](undefined, '', query);
  if (groups.kind !== 'ok') throw new Error('unknown groups refused');
  expect(groups.body.items.length).toBeGreaterThan(0);
  expect(groups.body.items.flatMap((group) => group.cameras)).not.toContain('gate');
  expect(handlers['GET faces/sightings'](undefined, '', query)).toMatchObject({
    kind: 'ok',
    body: { items: [] },
  });
  // Nor is anyone counted as seen there.
  expect(handlers['GET faces/seen'](undefined, '', query)).toMatchObject({
    kind: 'ok',
    body: { items: [] },
  });
});

test('each person is counted as seen by the faces that named them, with the last time', async () => {
  const api = await on();
  const seen = await api.listFacesSeen();
  expect(seen).toEqual([
    { identityId: 'person-a', count: 2, lastAt: new Date(NOW - 4 * 60_000).toISOString() },
  ]);
});

test("the module's data goes with its delete-all", async () => {
  const api = box();
  await api.deleteModuleData('faces');
  expect((await api.listFaceSightings()).items).toEqual([]);
  expect(await api.listFaceIdentities()).toEqual([]);
});
