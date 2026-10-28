import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { applyAxes } from './mockPtz';
import {
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
  PROBLEM_PTZ_UNSUPPORTED,
  PROBLEM_VALIDATION,
} from './types';

function box() {
  const plane = createMockControlPlane(Date.parse('2026-10-22T12:00:00Z'));
  return { plane, client: createApiClient({ fetch: plane.fetch }) };
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error.problem;
}

test('a camera without a PTZ says so, and a camera with one offers the basics before it is tested', async () => {
  const { client } = box();

  const none = await client.getPtzCapabilities('gate');
  const fresh = await client.getPtzCapabilities('yard');

  expect(none.hasPtz).toBe(false);
  expect(none.offer.move).toBe(false);
  expect(fresh).toMatchObject({ hasPtz: true, tested: false });
  expect(fresh.offer).toMatchObject({ move: true, center: true, presets: true, savePreset: false });
  expect(fresh.offer).toMatchObject({ removePreset: true, goHome: false, selfTest: true });
});

test('a camera that has no PTZ refuses its moves in the box’s words', async () => {
  const { client } = box();

  const problem = await problemOf(client.movePtz('gate', { pan: 0.5 }));

  expect(problem).toMatchObject({ status: 422, type: PROBLEM_PTZ_UNSUPPORTED });
  expect(await problemOf(client.getPtzCapabilities('nowhere'))).toMatchObject({ status: 404 });
});

test('a preset is not saved before the test, and the test needs consent', async () => {
  const { client } = box();

  expect(await problemOf(client.savePtzPreset('yard', 'Porch'))).toMatchObject({
    status: 422,
    type: PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
  });
  const refused = await problemOf(client.testPtz('yard', false));
  expect(refused).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  expect(refused.errors?.[0]?.path).toBe('consent');
});

test('after the test the camera that reports its position saves positions and the other saves slots', async () => {
  const { client } = box();

  const yard = (await client.testPtz('yard', true)).capabilities;
  const orchard = await client.testPtz('orchard', true);

  expect(yard.offer).toMatchObject({
    savePreset: true,
    saveStorage: 'position',
    homeKind: 'camera',
  });
  expect(orchard.capabilities.offer).toMatchObject({
    savePreset: true,
    saveStorage: 'camera',
    removePreset: false,
    homeKind: null,
  });
  expect(orchard.capabilities.reasons.canReportPosition).toBe(
    'The camera does not tell where it points.',
  );
  expect(orchard.capabilities.leftoverTestPreset).toBe('9');
  expect(orchard.notes[0]).toContain('remains on it');
});

test('a saved position is listed, gone to with its position seen, renamed in Bullseye and deleted', async () => {
  const { client } = box();
  await client.testPtz('yard', true);
  await client.centerPtz('yard', { x: 1, y: 0.5 });

  const saved = await client.savePtzPreset('yard', 'Porch');
  const key = saved.preset?.key ?? '';
  const went = await client.goToPtzPreset('yard', key);
  const renamed = await client.renamePtzPreset('yard', key, 'Back porch');
  const deleted = await client.deletePtzPreset('yard', key);

  expect(key).toMatch(/^pos:/);
  expect(saved).toMatchObject({ ok: true, verified: true });
  expect(went).toMatchObject({ ok: true, verified: true });
  expect(renamed.presets.find((preset) => preset.key === key)?.name).toBe('Back porch');
  expect(deleted.result.verified).toBe(true);
  expect((await client.listPtzPresets('yard')).presets.some((preset) => preset.key === key)).toBe(
    false,
  );
});

test('a camera with fixed slots keeps the name given in Bullseye and shows the one the camera chose', async () => {
  const { client } = box();
  await client.testPtz('orchard', true);

  const saved = await client.savePtzPreset('orchard', 'Front gate');

  expect(saved.preset).toMatchObject({ kind: 'camera', name: 'Front gate' });
  expect(saved.preset?.cameraName).toMatch(/^Preset\d{3}$/);
  expect(saved.note).toContain('The camera calls it');
  expect(await problemOf(client.deletePtzPreset('orchard', saved.preset?.key ?? ''))).toMatchObject(
    {
      status: 422,
      type: PROBLEM_PTZ_UNSUPPORTED,
    },
  );
});

test('home on a camera that reports its position is set and gone to, and a camera that cannot has none', async () => {
  const { client } = box();
  await client.testPtz('yard', true);
  const home = await client.setPtzHome('yard');
  const wentHome = await client.goPtzHome('yard');
  expect(home.ok).toBe(true);
  expect(wentHome.verified).toBe(true);

  expect(await problemOf(client.goPtzHome('orchard'))).toMatchObject({
    type: PROBLEM_PTZ_UNSUPPORTED,
  });
});

test('someone else holding the camera is a 409 with who and for how long', async () => {
  const { plane, client } = box();
  plane.holdPtz('yard', 'rule', 20);

  const problem = await problemOf(client.movePtz('yard', { pan: 0.5 }));

  expect(problem).toMatchObject({
    status: 409,
    type: PROBLEM_PTZ_BUSY,
    heldBy: 'rule',
    retryAfterSeconds: 20,
  });
});

test('a move outside the ranges is refused with the field named', async () => {
  const { client } = box();

  const problem = await problemOf(client.movePtz('yard', { pan: 2, timeoutMs: 5000 }));

  expect(problem.type).toBe(PROBLEM_VALIDATION);
  expect(problem.errors?.map((error) => error.path)).toEqual(['pan', 'timeoutMs']);
});

test('the keys of presets with a colon travel in the path', async () => {
  const { client } = box();
  const presets = await client.listPtzPresets('yard');
  const key = presets.presets[0]?.key ?? '';

  const went = await client.goToPtzPreset('yard', key);

  expect(key).toBe('slot:1');
  expect(went.ok).toBe(true);
});

test('the capabilities say whether home can be gone to and set, and agree with the offer', async () => {
  const { client } = box();

  const untested = await client.getPtzCapabilities('yard');
  await client.testPtz('yard', true);
  const tested = await client.getPtzCapabilities('yard');
  await client.testPtz('orchard', true);
  const slots = await client.getPtzCapabilities('orchard');
  const none = await client.getPtzCapabilities('gate');

  expect(untested.home).toEqual({ supported: false, settable: false });
  expect(tested.home).toEqual({ supported: true, settable: true });
  expect(slots.home).toEqual({ supported: false, settable: false });
  expect(none.home).toEqual({ supported: false, settable: false });
});

test('a nudge of a camera that moves continuously is a timed move; it needs a direction inside the range, and a camera that has PTZ', async () => {
  const { plane, client } = box();

  const caps = await client.getPtzCapabilities('yard');
  const nudged = await client.nudgePtz('yard', { tilt: 1 });
  const none = await problemOf(client.nudgePtz('gate', { tilt: 1 }));
  const empty = await problemOf(client.nudgePtz('yard', {}));
  const wild = await problemOf(client.nudgePtz('yard', { pan: 2 }));

  expect(caps.offer.nudge).toBe(true);
  expect(nudged.ok).toBe(true);
  expect(nudged.method).toBe('timed');
  expect(plane.ptzTold('yard')).toEqual([{ pan: 0, tilt: 1, zoom: 0, kind: 'nudge' }]);
  expect(none.type).toBe(PROBLEM_PTZ_UNSUPPORTED);
  expect(empty.type).toBe(PROBLEM_VALIDATION);
  expect(wild.type).toBe(PROBLEM_VALIDATION);
});

test.each([
  [
    { swap: false, invertPan: false, invertTilt: false },
    { pan: 1, tilt: 0 },
    { pan: 1, tilt: 0 },
  ],
  [
    { swap: true, invertPan: false, invertTilt: false },
    { pan: 1, tilt: 0 },
    { pan: 0, tilt: 1 },
  ],
  [
    { swap: false, invertPan: true, invertTilt: false },
    { pan: 1, tilt: 0.5 },
    { pan: -1, tilt: 0.5 },
  ],
  [
    { swap: false, invertPan: false, invertTilt: true },
    { pan: 1, tilt: 0.5 },
    { pan: 1, tilt: -0.5 },
  ],
  [
    { swap: true, invertPan: false, invertTilt: true },
    { pan: 0, tilt: 1 },
    { pan: -1, tilt: 0 },
  ],
])(
  'the mock applies the axis settings as the box does: %j turns %j into %j',
  (axes, asked, sent) => {
    expect(applyAxes(axes, asked.pan, asked.tilt)).toEqual(sent);
  },
);

test('the camera follows the axis settings saved for it, and goes back to a plain camera when they are given up', async () => {
  const { plane, client } = box();

  await client.updateCameraSettings('yard', {
    values: { 'ptz.swap_axes': true, 'ptz.invert_pan': true },
  });
  await client.movePtz('yard', { pan: 1, timeoutMs: 1000 });
  await client.updateCameraSettings('yard', { inherit: ['ptz.swap_axes', 'ptz.invert_pan'] });
  await client.movePtz('yard', { pan: 1, timeoutMs: 1000 });

  expect(plane.ptzTold('yard')).toEqual([
    { pan: 0, tilt: -1, zoom: 0, kind: 'move' },
    { pan: 1, tilt: 0, zoom: 0, kind: 'move' },
  ]);
});
