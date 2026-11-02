import { expect, test } from 'vitest';
import { MalformedResponseError } from './client';
import { isIntelligenceStatus, isReviewItemDetail, isReviewPage, isZone } from './shapes';
import { clientWithAnswers } from './testClient';
import type { IntelligenceStatus, ReviewItemDetail, ReviewItemModel, Zone } from './types';

/*
 * The Phase 1d methods of the client: the review query with its repeated parameters, the zone
 * list's round trip and the addresses of the pictures; then the guards.
 */

const WHEN = '2026-10-24T12:00:00.000Z';
const ZONE: Zone = {
  id: 'zone-1',
  name: 'Gate',
  kind: 'alert',
  points: [
    { x: 0.1, y: 0.1 },
    { x: 0.9, y: 0.1 },
    { x: 0.5, y: 0.9 },
  ],
  labels: ['person', 'vehicle'],
  schedule: Array.from({ length: 7 }, () => '000000000000000000111100'),
  minBoxHeight: 4,
  color: 'status-warning',
};
const ITEM: ReviewItemModel = {
  id: 'rev-1',
  camera: 'gate',
  start: WHEN,
  end: null,
  severity: 'alert',
  reviewed: false,
  wrong: false,
  labels: [{ source: 'server_analytics', label: 'person', count: 1 }],
  bestFrame: { objectId: 'obj-1', at: WHEN },
};
const DETAIL: ReviewItemDetail = {
  item: ITEM,
  objects: [
    {
      id: 'obj-1',
      camera: 'gate',
      source: 'server_analytics',
      label: 'person',
      subLabel: null,
      start: WHEN,
      end: null,
      maxScore: 0.9,
      zones: [{ zone: 'zone-1', in: WHEN, out: null }],
      path: [{ t: 0, x1: 0.1, y1: 0.1, x2: 0.2, y2: 0.3 }],
      bestFrame: WHEN,
      model: 'm',
      modelVersion: '1',
      ptzAway: false,
      links: [{ objectId: 'obj-2', reason: 'same_moment', score: null }],
    },
  ],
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

test('a review query sends filter reviewed and each camera as its own parameter', async () => {
  const { api, requests } = clientWithAnswers({ 'GET review': { items: [] } });
  await api.listReview({
    filter: 'alerts',
    reviewed: 'unreviewed',
    cameras: ['gate', 'yard'],
    before: 'rev-9',
    limit: 25,
  });
  const url = new URL(requests[0]?.url ?? '', 'https://box.example');
  expect(url.pathname).toBe('/api/v1/review');
  expect(url.searchParams.get('filter')).toBe('alerts');
  expect(url.searchParams.get('reviewed')).toBe('unreviewed');
  expect(url.searchParams.getAll('camera')).toEqual(['gate', 'yard']);
  expect(url.searchParams.get('before')).toBe('rev-9');
  expect(url.searchParams.get('limit')).toBe('25');
});

test('a review query with nothing set sends no parameters', async () => {
  const { api, requests } = clientWithAnswers({ 'GET review': { items: [] } });
  await api.listReview({});
  expect(requests[0]?.url).toBe('/api/v1/review');
});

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

test('the zone guard refuses a wrong kind label or schedule', () => {
  expect(isZone({ ...ZONE, kind: 'other' })).toBe(false);
  expect(isZone({ ...ZONE, labels: ['cat'] })).toBe(false);
  expect(isZone({ ...ZONE, schedule: ['1'] })).toBe(false);
  expect(isZone({ ...ZONE, schedule: null, minBoxHeight: null })).toBe(true);
});

test('a put that the box answers with a bad zone is a malformed response', async () => {
  const { api } = clientWithAnswers({
    'GET devices/{id}/zones': [{ ...ZONE, points: [{ x: 2, y: 0 }] }],
  });
  await expect(api.getZones('gate')).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the review guards accept the shapes and refuse a bad severity or label', () => {
  expect(isReviewPage({ items: [ITEM], next: 'rev-0' })).toBe(true);
  expect(isReviewPage({ items: [{ ...ITEM, severity: 'loud' }] })).toBe(false);
  expect(isReviewPage({ items: [{ ...ITEM, labels: [{ label: 'person', count: 1 }] }] })).toBe(
    false,
  );
  expect(isReviewItemDetail(DETAIL)).toBe(true);
  const [first] = DETAIL.objects;
  expect(isReviewItemDetail({ ...DETAIL, objects: [{ ...first, path: [{ t: 0 }] }] })).toBe(false);
});

test('the intelligence guard accepts the status and refuses an unknown device', () => {
  expect(isIntelligenceStatus(STATUS)).toBe(true);
  expect(isIntelligenceStatus({ ...STATUS, device: 'tpu' })).toBe(false);
  expect(isIntelligenceStatus({ ...STATUS, running: false, device: null, model: null })).toBe(true);
});

test('the review item and marks go to the routes the contract names', async () => {
  const { api, requests } = clientWithAnswers({
    'GET review/{id}': DETAIL,
    'PUT review/{id}/reviewed': undefined,
    'DELETE review/{id}/reviewed': undefined,
    'POST review/reviewed': { marked: 2 },
    'PUT review/{id}/wrong': undefined,
    'DELETE review/{id}/wrong': undefined,
    'DELETE intelligence/wrong-detections': undefined,
    'GET intelligence': STATUS,
  });
  expect(await api.getReviewItem('rev-1')).toEqual(DETAIL);
  await api.setReviewed('rev-1', true);
  await api.setReviewed('rev-1', false);
  expect(await api.markReviewed(['rev-1', 'rev-2'])).toEqual({ marked: 2 });
  await api.setWrongDetection('rev-1', true);
  await api.setWrongDetection('rev-1', false);
  await api.clearWrongDetections();
  expect(await api.getIntelligence()).toEqual(STATUS);
  expect(requests.map((r) => `${r.method} ${r.url}`)).toEqual([
    'GET /api/v1/review/rev-1',
    'PUT /api/v1/review/rev-1/reviewed',
    'DELETE /api/v1/review/rev-1/reviewed',
    'POST /api/v1/review/reviewed',
    'PUT /api/v1/review/rev-1/wrong',
    'DELETE /api/v1/review/rev-1/wrong',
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
