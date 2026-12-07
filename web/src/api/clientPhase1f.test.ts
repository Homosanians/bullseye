import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { isModuleList, isPlateReadsPage, isTier2Backlog } from './shapes';
import { PLATES_MODULE } from './mockPhase1f';
import { PROBLEM_MODULE_OFF } from './types';

/*
 * The modules, plates and re-index methods of the client: the method, the path, the body, and the
 * answer's guard.
 */

interface Sent {
  method: string;
  url: string;
  body: unknown;
}

/** Answers every request with `body` and notes what was sent. */
function recording(status: number, body: unknown) {
  const sent: Sent[] = [];
  const api = createApiClient({
    fetch: (input: string, init?: RequestInit) => {
      sent.push({
        method: init?.method ?? 'GET',
        url: input,
        body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
      });
      return Promise.resolve(
        new Response(body === undefined ? null : JSON.stringify(body), {
          status,
          headers: {
            'Content-Type': status < 400 ? 'application/json' : 'application/problem+json',
          },
        }),
      );
    },
  });
  return { api, sent };
}

const url = (raw: string) => new URL(raw, 'https://box.example');
const WHEN = '2026-11-04T12:00:00.000Z';

// The plates module as the box lists it: the mock's own copy of its manifest's fields.
const PLATES = { ...PLATES_MODULE, on: false, onCameras: [], state: 'off' };

test('a module that lists no contributions or no permissions is refused', () => {
  expect(isModuleList([{ ...PLATES, contributes: undefined }])).toBe(false);
  expect(
    isModuleList([{ ...PLATES, permissions: [{ name: 'footage.read', level: 'root' }] }]),
  ).toBe(false);
  expect(isModuleList([{ ...PLATES, problems: undefined }])).toBe(false);
});

test('the module list is read from its path and checked', async () => {
  const { api, sent } = recording(200, [PLATES]);
  const modules = await api.listModules();
  expect(sent[0]?.method).toBe('GET');
  expect(url(sent[0]?.url ?? '').pathname).toBe('/api/v1/modules');
  expect(modules[0]?.switch).toBe('analysis.plates');
});

test('a module with a state this app does not know, or a screen without its menu, is refused', () => {
  expect(isModuleList([PLATES])).toBe(true);
  expect(isModuleList([{ ...PLATES, state: 'sleeping' }])).toBe(false);
  expect(isModuleList([{ ...PLATES, screens: [{ id: 'plates', route: '/plates' }] }])).toBe(false);
  expect(isModuleList([{ ...PLATES, budget: null }])).toBe(false);
});

test("deleting a module's data names the module twice: in the path and as the confirmation", async () => {
  const { api, sent } = recording(204, undefined);
  await api.deleteModuleData('plates');
  expect(sent[0]?.method).toBe('DELETE');
  const where = url(sent[0]?.url ?? '');
  expect(where.pathname).toBe('/api/v1/modules/plates/data');
  expect(where.searchParams.get('confirm')).toBe('plates');
});

test('the plate reads send the filters they are given, wildcards as typed', async () => {
  const { api, sent } = recording(200, { items: [], next: null });
  await api.listPlateReads({ camera: 'gate', text: 'A12?BC45', list: 'list-staff' });
  const where = url(sent[0]?.url ?? '');
  expect(where.pathname).toBe('/api/v1/plates/reads');
  expect(where.searchParams.get('text')).toBe('A12?BC45');
  expect(where.searchParams.get('camera')).toBe('gate');
  expect(where.searchParams.get('list')).toBe('list-staff');
  expect(where.searchParams.has('cursor')).toBe(false);
});

test('a read is checked whole: its lists, its vehicle and its pictures', () => {
  const read = {
    id: 'read-1',
    objectId: 'object-1',
    camera: 'gate',
    at: WHEN,
    text: 'ZZ1001',
    confidence: 0.96,
    lists: [{ id: 'list-staff', name: 'Staff' }],
    vehicle: null,
    cropUrl: 'api/v1/plates/reads/read-1/crop',
    contextUrl: 'api/v1/plates/reads/read-1/context',
  };
  expect(isPlateReadsPage({ items: [read], next: null })).toBe(true);
  expect(isPlateReadsPage({ items: [{ ...read, lists: ['Staff'] }], next: null })).toBe(false);
});

test('a list member is added to its list, and removed by both ids', async () => {
  const member = { identityId: 'vehicle-1', name: 'Grey van', texts: ['ZZ1001'] };
  const added = recording(201, member);
  await added.api.addPlateListMember('list-staff', { readId: 'read-1' });
  expect(added.sent[0]?.method).toBe('POST');
  expect(url(added.sent[0]?.url ?? '').pathname).toBe('/api/v1/plates/lists/list-staff/members');
  expect(added.sent[0]?.body).toEqual({ readId: 'read-1' });

  const removed = recording(204, undefined);
  await removed.api.removePlateListMember('list-staff', 'vehicle-1');
  expect(removed.sent[0]?.method).toBe('DELETE');
  expect(url(removed.sent[0]?.url ?? '').pathname).toBe(
    '/api/v1/plates/lists/list-staff/members/vehicle-1',
  );
});

test('a vehicle is saved with its name and plate texts', async () => {
  const vehicle = { id: 'vehicle-1', name: 'Grey van', texts: ['ZZ1001'], lists: [] };
  const { api, sent } = recording(200, vehicle);
  await api.saveVehicle('vehicle-1', { name: 'Grey van', texts: ['ZZ1001'] });
  expect(sent[0]?.method).toBe('PUT');
  expect(url(sent[0]?.url ?? '').pathname).toBe('/api/v1/plates/vehicles/vehicle-1');
  expect(sent[0]?.body).toEqual({ name: 'Grey van', texts: ['ZZ1001'] });
});

test('a write while the module is off reaches the caller as module-off', async () => {
  const { api } = recording(409, {
    type: PROBLEM_MODULE_OFF,
    title: 'Licence plates is off',
    module: 'plates',
  });
  const error = await api.createPlateList({ name: 'VIP' }).catch((caught: unknown) => caught);
  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).problem.type).toBe(PROBLEM_MODULE_OFF);
  // The module it names, so the page can say which is off and link to its tab.
  expect((error as ApiError).problem.module).toBe('plates');
});

test('the backlog needs every class counted', () => {
  const backlog = {
    rows: [
      {
        camera: 'gate',
        module: 'plates',
        queued: { alert: 0, detection: 2, catchup: 0, reindex: 0 },
        oldestAt: WHEN,
        skippedFootageGone: 1,
        usedSeconds: 12,
      },
    ],
  };
  expect(isTier2Backlog(backlog)).toBe(true);
  const short = { ...backlog, rows: [{ ...backlog.rows[0], queued: { alert: 0 } }] };
  expect(isTier2Backlog(short)).toBe(false);
});

test('a re-index job is started with its range and module', async () => {
  const job = {
    id: 'reindex-1',
    camera: 'gate',
    module: 'plates',
    from: WHEN,
    to: WHEN,
    state: 'queued',
    objectsDone: 0,
    objectsTotal: 0,
    footageGone: 0,
    objectsFailed: 0,
    objectsUnchanged: 0,
    modelVersion: '',
    requestedBy: 'Ann',
    requestedAt: WHEN,
  };
  const { api, sent } = recording(202, job);
  await api.startReindex({ camera: 'gate', from: WHEN, to: WHEN, module: 'plates' });
  expect(sent[0]?.method).toBe('POST');
  expect(url(sent[0]?.url ?? '').pathname).toBe('/api/v1/reindex');
});
