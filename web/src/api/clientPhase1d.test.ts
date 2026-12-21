import { expect, test } from 'vitest';
import { MalformedResponseError } from './client';
import { isIntelligenceStatus, isZone } from './shapes';
import { clientWithAnswers } from './testClient';
import type { IntelligenceStatus, Zone } from './types';

/*
 * The zones and intelligence methods of the client: the zone list's round trip, the intelligence and the
 * addresses of the pictures; then the guards.
 */

const ZONE: Zone = {
  id: 'zone-1',
  name: 'Gate',
  kind: 'zone',
  points: [
    { x: 0.1, y: 0.1 },
    { x: 0.9, y: 0.1 },
    { x: 0.5, y: 0.9 },
  ],
  labels: ['person', 'vehicle'],
  minBoxHeight: 4,
  color: 'status-warning',
};
const STATUS: IntelligenceStatus = {
  running: true,
  siteId: 'site-1',
  device: 'openvino-gpu',
  model: 'm',
  modelVersion: '1',
  modelLoaded: true,
  models: [
    { name: 'm', version: '1', family: 'f', licence: 'l', trainingData: 't', refused: null },
  ],
  gpuBusy: null,
  gpuMemoryBytes: null,
  capacityEstimate: null,
  wrongDetections: { count: 1, bytes: 10 },
  cameras: [
    {
      camera: 'gate',
      enabled: true,
      wake: ['motion', 'camera_events'],
      decodeMsPerFrame: null,
      inferenceMs: null,
      decodedFps: null,
      rateInForce: null,
      shedFramesHour: null,
      feed: null,
      ptzAway: false,
      note: null,
      lowerSubFpsAdvised: false,
    },
  ],
};

test('the zone list round trips through put with every field', async () => {
  const { api, requests } = clientWithAnswers({ 'PUT devices/{id}/zones': [ZONE] });
  const kept = await api.putZones('gate', [ZONE]);
  expect(requests[0]).toMatchObject({ method: 'PUT', url: '/api/v1/devices/gate/zones' });
  expect(requests[0]?.body).toEqual([ZONE]);
  expect(kept).toEqual([ZONE]);
});

test('get zones reads a list', async () => {
  const { api } = clientWithAnswers({ 'GET devices/{id}/zones': [ZONE] });
  expect(await api.getZones('gate')).toEqual([ZONE]);
});

test('the guards refuse a zone with a point outside zero to one', () => {
  expect(isZone(ZONE)).toBe(true);
  expect(isZone({ ...ZONE, points: [...ZONE.points.slice(0, 2), { x: 1.2, y: 0.5 }] })).toBe(false);
  expect(isZone({ ...ZONE, points: [...ZONE.points.slice(0, 2), { x: 0.5, y: -0.1 }] })).toBe(
    false,
  );
});

test('the zone guard refuses a wrong kind, label or user of the zone', () => {
  expect(isZone({ ...ZONE, kind: 'other' })).toBe(false);
  expect(isZone({ ...ZONE, kind: 'alert' })).toBe(false);
  expect(isZone({ ...ZONE, labels: ['cat'] })).toBe(false);
  expect(isZone({ ...ZONE, usedBy: [{ id: 'f1' }] })).toBe(false);
  expect(isZone({ ...ZONE, usedBy: [{ id: 'f1', name: 'Gate people' }], minBoxHeight: null })).toBe(
    true,
  );
});

test('a put that the box answers with a bad zone is a malformed response', async () => {
  const { api } = clientWithAnswers({
    'GET devices/{id}/zones': [{ ...ZONE, points: [{ x: 2, y: 0 }] }],
  });
  await expect(api.getZones('gate')).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the intelligence guard accepts the status and refuses an unknown device', () => {
  expect(isIntelligenceStatus(STATUS)).toBe(true);
  expect(isIntelligenceStatus({ ...STATUS, device: 'cuda' })).toBe(true);
  expect(isIntelligenceStatus({ ...STATUS, device: 'tpu' })).toBe(false);
  expect(isIntelligenceStatus({ ...STATUS, running: false, device: null, model: null })).toBe(true);
});

test('the wrong-detection clear and the intelligence go to the routes the contract names', async () => {
  const { api, requests } = clientWithAnswers({
    'DELETE intelligence/wrong-detections': undefined,
    'GET intelligence': STATUS,
  });
  await api.clearWrongDetections();
  expect(await api.getIntelligence()).toEqual(STATUS);
  expect(requests.map((r) => `${r.method} ${r.url}`)).toEqual([
    'DELETE /api/v1/intelligence/wrong-detections',
    'GET /api/v1/intelligence',
  ]);
});

test('the picture addresses carry the width only when one is asked for', () => {
  const { api } = clientWithAnswers({});
  expect(api.snapshotUrl('gate')).toBe('/api/v1/devices/gate/snapshot');
  expect(api.snapshotUrl('gate', 640)).toBe('/api/v1/devices/gate/snapshot?width=640');
  expect(api.bestFrameUrl('obj-1')).toBe('/api/v1/objects/obj-1/best-frame');
  expect(api.bestFrameUrl('obj/1', 480)).toBe('/api/v1/objects/obj%2F1/best-frame?width=480');
});
