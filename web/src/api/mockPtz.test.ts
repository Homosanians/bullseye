import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { BUILT_IN_SHARES, MOCK_TRUE_SHARES, applyAxes, calibrationLanding } from './mockPtz';
import {
  PROBLEM_AUTOTRACK_NOTHING_THERE,
  PROBLEM_AUTOTRACK_OFF,
  PROBLEM_PTZ_BUSY,
  PROBLEM_PTZ_CALIBRATION_INVERTED,
  PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  PROBLEM_PTZ_CALIBRATION_NO_ROOM,
  PROBLEM_PTZ_CALIBRATION_UNCLEAR,
  PROBLEM_PTZ_CANNOT_SAVE_PRESETS,
  PROBLEM_PTZ_PRESET_IN_USE,
  PROBLEM_PTZ_SLOT_TAKEN,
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

test('a slot camera saves in the slot asked, refuses one it lists, and picks the next free one when none is asked', async () => {
  const { client } = box();
  await client.testPtz('orchard', true);

  const asked = await client.savePtzPreset('orchard', 'Porch', '7');
  expect(asked.preset).toMatchObject({ key: 'slot:7', token: '7', name: 'Porch' });

  const taken = await problemOf(client.savePtzPreset('orchard', 'Again', '7'));
  expect(taken).toMatchObject({ status: 409, type: PROBLEM_PTZ_SLOT_TAKEN });
  expect(taken.title).toContain('Porch');

  // Slots 1 and 2 are seeded: the camera picks 3, then 4.
  const picked = await client.savePtzPreset('orchard', 'Gate');
  expect(picked.preset?.token).toBe('3');
  const empty = await client.savePtzPreset('orchard', 'Shed', '');
  expect(empty.preset?.token).toBe('4');
  const tokens = (await client.listPtzPresets('orchard')).presets.map((preset) => preset.token);
  expect(tokens).toEqual(['1', '2', '7', '3', '4']);
});

test('a rewrite saves the current view over a preset, and one that something uses needs force', async () => {
  const { client } = box();
  await client.testPtz('yard', true);

  await client.nudgePtz('yard', { pan: 1 });
  const rewritten = await client.rewritePtzPreset('yard', 'slot:1');
  expect(rewritten.result).toMatchObject({ ok: true, verified: true });
  expect(rewritten.result.preset).toMatchObject({ key: 'slot:1', name: 'Door' });
  const door = (await client.listPtzPresets('yard')).presets.find(
    (preset) => preset.key === 'slot:1',
  );
  expect(door?.position).toEqual(rewritten.result.position);

  await client.setPtzHome('yard');
  const used = await problemOf(client.rewritePtzPreset('yard', 'pos:home'));
  expect(used).toMatchObject({ status: 409, type: PROBLEM_PTZ_PRESET_IN_USE });
  expect(used.uses?.length).toBeGreaterThan(0);
  const forced = await client.rewritePtzPreset('yard', 'pos:home', true);
  expect(forced.result.ok).toBe(true);
  expect(forced.uses.length).toBeGreaterThan(0);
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

test('a calibration turns the camera, measures each share from the click and stores it in the camera’s setting', async () => {
  const { client } = box();

  expect(await client.startPtzCalibration('yard')).toEqual({
    panShare: BUILT_IN_SHARES.pan,
    tiltShare: BUILT_IN_SHARES.tilt,
    panCalibrated: false,
    tiltCalibrated: false,
    swapAxes: false,
  });
  expect(await client.stepPtzCalibration('yard', 'pan')).toEqual({
    axis: 'pan',
    direction: 'positive',
    reached: 1,
  });
  const pan = await client.pointPtzCalibration(
    'yard',
    'pan',
    calibrationLanding('pan', BUILT_IN_SHARES.pan),
  );
  expect(pan).toEqual({ axis: 'pan', share: MOCK_TRUE_SHARES.pan, measured: MOCK_TRUE_SHARES.pan });

  // "I can't find it": half the turn, and the old middle lands half as far.
  await client.stepPtzCalibration('yard', 'tilt', 0.5);
  const tilt = await client.pointPtzCalibration(
    'yard',
    'tilt',
    calibrationLanding('tilt', BUILT_IN_SHARES.tilt, 0.5),
  );
  expect(tilt).toEqual({
    axis: 'tilt',
    share: MOCK_TRUE_SHARES.tilt,
    measured: MOCK_TRUE_SHARES.tilt,
  });
  await client.endPtzCalibration('yard');

  const settings = await client.getCameraSettings('yard');
  const value = (path: string) => settings.values.find((entry) => entry.path === path);
  expect(value('ptz.view_pan_share')).toMatchObject({ value: 0.41, source: 'camera' });
  expect(value('ptz.view_tilt_share')).toMatchObject({ value: 0.27, source: 'camera' });
  // The next start says what was measured.
  expect(await client.startPtzCalibration('yard')).toEqual({
    panShare: 0.41,
    tiltShare: 0.27,
    panCalibrated: true,
    tiltCalibrated: true,
    swapAxes: false,
  });
});

test('a click on the wrong side says which Invert setting to turn on, and a click at the middle is unclear', async () => {
  const { client } = box();
  await client.startPtzCalibration('yard');
  await client.stepPtzCalibration('yard', 'pan');

  const inverted = await problemOf(client.pointPtzCalibration('yard', 'pan', { x: 0.7, y: 0.5 }));
  expect(inverted).toMatchObject({ status: 422, type: PROBLEM_PTZ_CALIBRATION_INVERTED });
  expect(inverted.detail).toContain('Turn on Invert left and right');
  expect(inverted).toMatchObject({ setting: 'ptz.invert_pan', turnOn: true });

  const unclear = await problemOf(client.pointPtzCalibration('yard', 'pan', { x: 0.49, y: 0.5 }));
  expect(unclear).toMatchObject({ status: 422, type: PROBLEM_PTZ_CALIBRATION_UNCLEAR });
});

test('a step or a point without a started calibration is a 409, and a camera that cannot go to a position cannot start one', async () => {
  const { client } = box();

  expect(await problemOf(client.stepPtzCalibration('yard', 'pan'))).toMatchObject({
    status: 409,
    type: PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  });
  await client.startPtzCalibration('yard');
  await client.endPtzCalibration('yard');
  expect(
    await problemOf(client.pointPtzCalibration('yard', 'pan', { x: 0.3, y: 0.5 })),
  ).toMatchObject({ status: 409, type: PROBLEM_PTZ_CALIBRATION_NOT_STARTED });
  expect(await problemOf(client.startPtzCalibration('orchard'))).toMatchObject({
    status: 422,
    type: PROBLEM_PTZ_UNSUPPORTED,
  });
});

test('a turn smaller than a tenth of the first is refused', async () => {
  const { client } = box();
  await client.startPtzCalibration('yard');
  expect(await problemOf(client.stepPtzCalibration('yard', 'pan', 0.05))).toMatchObject({
    status: 422,
    type: PROBLEM_VALIDATION,
  });
});

test('a step asked one way turns that way, the click is measured either way, and the share the other way is averaged in', async () => {
  const { client } = box();
  await client.startPtzCalibration('yard');

  expect(await client.stepPtzCalibration('yard', 'pan', 1, undefined, 'negative')).toEqual({
    axis: 'pan',
    direction: 'negative',
    reached: 1,
  });
  const back = await client.pointPtzCalibration(
    'yard',
    'pan',
    calibrationLanding('pan', BUILT_IN_SHARES.pan, 1, 'negative'),
    undefined,
    0.45,
  );
  expect(back).toEqual({ axis: 'pan', share: 0.43, measured: MOCK_TRUE_SHARES.pan });
});

test('a step toward an end with no room is refused and the other way still turns', async () => {
  const { client } = box();
  for (let i = 0; i < 4; i++) await client.centerPtz('yard', { x: 1, y: 0.5 });
  await client.startPtzCalibration('yard');

  expect(
    await problemOf(client.stepPtzCalibration('yard', 'pan', 1, undefined, 'positive')),
  ).toMatchObject({
    status: 422,
    type: PROBLEM_PTZ_CALIBRATION_NO_ROOM,
    detail: 'The camera is at the end of its turn this way. Turn the other way.',
  });
  expect(await client.stepPtzCalibration('yard', 'pan', 1, undefined, 'negative')).toMatchObject({
    direction: 'negative',
  });
});

test('the response measurement is kept with the capabilities, and its speeds follow the calibration', async () => {
  const { client } = box();

  expect(await problemOf(client.measurePtzResponse('orchard'))).toMatchObject({
    status: 422,
    type: PROBLEM_PTZ_UNSUPPORTED,
  });
  const measured = await client.measurePtzResponse('yard');

  expect(measured.stepDelayMs).toBeGreaterThan(0);
  expect(measured.panSpeeds).toEqual([]);
  expect(measured.panContinuous).toBe(false);
  expect(measured.missing.calibration).toContain('Calibrate the view');
  expect((await client.getPtzCapabilities('yard')).response).toEqual(measured);

  // A calibration made after the measurement gives the speeds at once.
  await client.updateCameraSettings('yard', {
    values: { 'ptz.view_pan_share': 0.25, 'ptz.view_tilt_share': 0.25 },
  });
  const calibrated = (await client.getPtzCapabilities('yard')).response;
  expect(calibrated?.panSpeeds.at(-1)?.imageSpeed).toBe(1);
  expect(calibrated?.missing).toEqual({});
  expect(calibrated?.panContinuous).toBe(true);
});

test('a follow is refused with the reason until autotrack and detection are on, then follows the person clicked', async () => {
  const { client } = box();
  const reasonOf = async (deviceId: string) => {
    const problem = await problemOf(client.followPtz(deviceId, 0.5, 0.5));
    expect(problem).toMatchObject({ status: 409, type: PROBLEM_AUTOTRACK_OFF });
    return (problem as { reason?: string }).reason;
  };

  expect(await reasonOf('yard')).toBe('autotrack_off');
  await client.updateSettings({ values: { 'autotrack.enabled': true } });
  expect(await reasonOf('yard')).toBe('detection_off');
  await client.updateSettings({ values: { 'detection.enabled': true } });
  expect(await reasonOf('gate')).toBe('no_ptz');

  expect(await problemOf(client.followPtz('yard', 0.05, 0.05))).toMatchObject({
    status: 422,
    type: PROBLEM_AUTOTRACK_NOTHING_THERE,
  });
  expect(await problemOf(client.followPtz('yard', 1.5, 0.5))).toMatchObject({
    status: 422,
    type: PROBLEM_VALIDATION,
  });
  expect((await client.getPtzFollow('yard')).state).toBe('idle');

  const followed = await client.followPtz('yard', 0.5, 0.5);
  expect(followed.label).toBe('person');
  expect(await client.getPtzFollow('yard')).toMatchObject({
    state: 'following',
    trackId: followed.trackId,
    startedBy: 'person',
  });
  await client.stopPtzFollow('yard');
  expect((await client.getPtzFollow('yard')).state).toBe('idle');
  expect(client.ptzFollowSocketUrl('yard')).toMatch(
    /^wss?:.*\/devices\/yard\/ptz\/follow\/stream$/,
  );
});

test('a person pressing a control takes the camera from a follow', async () => {
  const { client } = box();
  await client.updateSettings({ values: { 'autotrack.enabled': true, 'detection.enabled': true } });
  await client.followPtz('yard', 0.5, 0.5);

  await client.movePtz('yard', { pan: 0.5 });

  expect((await client.getPtzFollow('yard')).state).toBe('idle');
});

test('continuous autotrack moves wait for a measurement that found them', async () => {
  const { client } = box();
  const continuous = { values: { 'autotrack.move_mode': 'continuous' } };

  const unmeasured = await problemOf(client.updateCameraSettings('yard', continuous));
  expect(unmeasured).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  expect(unmeasured.errors?.[0]?.message).toContain('has not been measured');

  // What the measurement found counts, whatever the calibration (the speeds' table comes with it).
  await client.measurePtzResponse('yard');
  await client.updateCameraSettings('yard', continuous);
  const settings = await client.getCameraSettings('yard');
  expect(settings.values.find((value) => value.path === 'autotrack.move_mode')?.value).toBe(
    'continuous',
  );
});

test('the return preset is a use of its preset', async () => {
  const { client } = box();
  await client.updateCameraSettings('yard', { values: { 'autotrack.return_preset': 'slot:1' } });

  const used = await problemOf(client.deletePtzPreset('yard', 'slot:1'));

  expect(used).toMatchObject({ status: 409, type: PROBLEM_PTZ_PRESET_IN_USE });
  expect(used.uses?.map((use) => use.kind)).toEqual(['autotrack-return']);
});

test('a follow checks the point before why the camera may not follow, as the box does', async () => {
  const { client } = box();

  const problem = await problemOf(client.followPtz('yard', 2, 0.5));

  expect(problem).toMatchObject({ status: 422, type: PROBLEM_VALIDATION });
  expect(problem.errors?.map((error) => error.path)).toEqual(['x']);
});

test('a camera whose steps do not turn it is clicked by short turns, approximate, until Try steps again; one nothing turns cannot follow', async () => {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });

  const gantry = await client.getPtzCapabilities('gantry');
  const clicked = await client.centerPtz('gantry', { x: 0.8, y: 0.5 });
  const reset = await client.resetPtzSteps('gantry');
  const dune = await client.getPtzCapabilities('dune');

  expect(gantry.offer.center).toBe(true);
  expect(gantry.offer.centerApproximate).toBe(true);
  expect(gantry.steps).toMatchObject({ route: 'pulses', steps: 'ignored', pulses: 'works' });
  expect(clicked.method).toBe('pulse');
  expect(reset.steps).toMatchObject({ route: 'steps', steps: 'unknown' });
  expect(reset.offer.centerApproximate).toBe(false);
  expect(dune.offer).toMatchObject({ center: false, follow: false, move: false });
  expect(dune.steps?.route).toBe('none');
});
