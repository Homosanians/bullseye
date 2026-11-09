import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane, type MockOptions } from './mock';
import { PLATES_MODULE } from './mockPhase1f';
import { PROBLEM_MODULE_OFF, PROBLEM_VALIDATION } from './types';

const NOW = Date.parse('2026-11-04T12:00:00Z');

function box(options: MockOptions = {}) {
  return createApiClient({ fetch: createMockControlPlane(NOW, options).fetch });
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error.problem;
}

const plates = async (api: ReturnType<typeof box>) =>
  (await api.listModules()).find((module) => module.id === 'plates');

test('plates are off until their switch is on, and on for one camera is on', async () => {
  const api = box();
  expect(await plates(api)).toMatchObject({ on: false, state: 'off', onCameras: [] });

  await api.updateCameraSettings('gate', { values: { 'analysis.plates': true } });
  expect(await plates(api)).toMatchObject({ on: true, state: 'on', onCameras: ['gate'] });
});

test('switched on globally, plates are on', async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  expect((await plates(api))?.on).toBe(true);
});

test('a write while plates are off answers module-off, and its reads still answer', async () => {
  const api = box();
  expect((await problemOf(api.createPlateList({ name: 'VIP' }))).type).toBe(PROBLEM_MODULE_OFF);
  expect(await api.listPlateLists()).toHaveLength(1);
  expect((await api.listPlateReads()).items).toHaveLength(2);
});

test('a test can add a module of its own, after the built-in ones', async () => {
  const demo = {
    ...PLATES_MODULE,
    id: 'demo',
    name: 'Demo',
    on: true,
    onCameras: [],
    state: 'on' as const,
  };
  const api = box({ modules: [demo] });
  expect((await api.listModules()).map((module) => [module.id, module.on])).toEqual([
    ['plates', false],
    ['faces', false],
    ['detection', true],
    ['demo', true],
  ]);
});

test('a read added to a list makes its vehicle once, and the read then shows the list', async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const list = await api.createPlateList({ name: 'VIP' });
  const first = await api.addPlateListMember(list.id, { readId: 'read-2' });
  const again = await api.addPlateListMember(list.id, { text: 'qa 2002' });
  expect(again.identityId).toBe(first.identityId);
  const [read] = (await api.listPlateReads({ text: 'QA2002' })).items;
  expect(read?.lists.map((one) => one.name)).toEqual(['VIP']);
  expect(read?.vehicle?.id).toBe(first.identityId);
});

test('a member is removed from its list by both ids', async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const [member] = await api.listPlateListMembers('list-staff');
  expect(member?.identityId).toBe('vehicle-van');
  await api.removePlateListMember('list-staff', 'vehicle-van');
  expect(await api.listPlateListMembers('list-staff')).toEqual([]);
  expect((await problemOf(api.removePlateListMember('list-staff', 'vehicle-van'))).status).toBe(
    404,
  );
});

test('the plate filter takes ? for one character and * for any run', async () => {
  const api = box();
  const texts = async (text: string) =>
    (await api.listPlateReads({ text })).items.map((read) => read.text);
  expect(await texts('ZZ10?1')).toEqual(['ZZ1001']);
  expect(await texts('*2002')).toEqual(['QA2002']);
  expect(await texts('ZZ10?')).toEqual([]);
});

test("a module's data is deleted only with its id as the confirmation", async () => {
  const api = box();
  const refused = createApiClient({
    fetch: (input, init) =>
      createMockControlPlane(NOW).fetch(input.replace('confirm=plates', 'confirm=x'), init),
  });
  expect((await problemOf(refused.deleteModuleData('plates'))).type).toBe(PROBLEM_VALIDATION);
  await api.deleteModuleData('plates');
  expect((await api.listPlateReads()).items).toEqual([]);
});
