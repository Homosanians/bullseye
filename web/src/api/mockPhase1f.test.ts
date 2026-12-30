import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane, type MockOptions } from './mock';
import { MOCK_PLATE_READS, PLATES_MODULE } from './mockPhase1f';
import { PROBLEM_MODULE_FILTER, PROBLEM_MODULE_OFF, PROBLEM_VALIDATION } from './types';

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
  // On, and the demo box has no plate models yet: the box says it needs them.
  expect(await plates(api)).toMatchObject({ on: true, state: 'needs_models', onCameras: ['gate'] });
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
  expect((await api.listPlateReads()).items).toHaveLength(MOCK_PLATE_READS.length);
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
    ['smart_search', false],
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

test('a read below the confidence setting is marked low, as the box recorded it', async () => {
  const api = box();
  const reads = (await api.listPlateReads()).items;
  expect(reads.some((read) => read.low === true)).toBe(true);
  expect(reads.some((read) => read.low === false)).toBe(true);
});

test('a text search says how each read matched; without a text there is nothing to say', async () => {
  const api = box();
  const exact = (await api.listPlateReads({ text: 'zz-1001' })).items;
  expect(exact.map((read) => [read.text, read.match])).toEqual([['ZZ1001', 'exact']]);
  // O and 0 fold alike: the same plate, read with a similar character.
  const similar = (await api.listPlateReads({ text: 'ZZ1OO1' })).items;
  expect(similar.map((read) => [read.text, read.match])).toEqual([['ZZ1001', 'similar']]);
  expect((await api.listPlateReads()).items.every((read) => read.match === null)).toBe(true);
});

test('creating a list creates its filter, named as the list; deleting the list deletes it', async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const list = await api.createPlateList({ name: 'Blacklist' });
  expect(list.ruleId).not.toBeNull();
  const named = async () =>
    (await api.listFilters()).filters.filter((filter) => filter.id === list.ruleId);
  expect((await named()).map((filter) => filter.name)).toEqual(['Blacklist']);
  await api.deletePlateList(list.id);
  expect(await named()).toEqual([]);
});

test("a list's filter is its module's: in the module's group, renamed and deleted only with the list", async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const list = await api.createPlateList({ name: 'Blacklist' });
  const read = async () => {
    const all = await api.listFilters();
    return { filter: all.filters.find((one) => one.id === list.ruleId), groups: all.groups };
  };
  const { filter, groups } = await read();
  expect(filter).toMatchObject({ module: 'plates', group: 'plates', name: 'Blacklist' });
  expect(groups?.find((group) => group.id === 'plates')?.label).toBe('Plate lists');

  const id = list.ruleId ?? '';
  expect(await problemOf(api.deleteFilter(id))).toMatchObject({
    status: 409,
    type: PROBLEM_MODULE_FILTER,
  });
  expect(await problemOf(api.updateFilter(id, { name: 'Other' }))).toMatchObject({
    status: 409,
    type: PROBLEM_MODULE_FILTER,
  });
  // Its conditions may be narrowed.
  await api.updateFilter(id, {
    name: 'Blacklist',
    conditions: { version: 1, all: [{ kind: 'camera', include: ['gate'], leaveOut: [] }] },
  });
  await api.savePlateList(list.id, { name: 'Unwanted' });
  expect((await read()).filter?.name).toBe('Unwanted');
});

test("a module that is off shows none of its lists' filters and no group; they are back when it is on", async () => {
  const api = box();
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const list = await api.createPlateList({ name: 'Visitors' });
  const shown = async () => {
    const all = await api.listFilters();
    return [
      all.filters.some((one) => one.id === list.ruleId),
      all.groups?.some((group) => group.id === 'plates'),
    ];
  };
  expect(await shown()).toEqual([true, true]);
  await api.updateSettings({ values: { 'analysis.plates': false } });
  expect(await shown()).toEqual([false, false]);
  await api.updateSettings({ values: { 'analysis.plates': true } });
  expect(await shown()).toEqual([true, true]);
});
