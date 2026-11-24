import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { isSystemMetrics } from './shapes';
import { PROBLEM_FORBIDDEN } from './types';

const NOW = Date.parse('2026-11-02T12:00:00Z');

function box(options: { as?: 'live' } = {}) {
  const plane = createMockControlPlane(NOW, options);
  return createApiClient({ fetch: plane.fetch });
}

test('the mock refuses a user without system settings', async () => {
  const error: unknown = await box({ as: 'live' })
    .getSystemMetrics('1h')
    .then(
      () => null,
      (reason: unknown) => reason,
    );

  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).problem.type).toBe(PROBLEM_FORBIDDEN);
});

test('the mock serves 8 cameras, the verdicts and a shape the guard accepts', async () => {
  const metrics = await box().getSystemMetrics('1h');

  expect(isSystemMetrics(metrics)).toBe(true);
  expect(isSystemMetrics({ ...metrics, version: undefined })).toBe(false);
  expect(metrics.nowUnixMs).toBe(NOW);
  expect(metrics.cameras).toHaveLength(8);
  expect(metrics.cameras.filter((camera) => camera.lostCause === 'disk too slow')).toHaveLength(1);
  expect(
    metrics.cameras.filter((camera) => camera.detecting && (camera.skippedPercent ?? 0) > 5),
  ).toHaveLength(1);
  expect(metrics.cameras.filter((camera) => !camera.detecting)).toHaveLength(1);
  expect(metrics.recording).toMatchObject({
    state: 'problem',
    sentence: '1 camera dropped frames: disk too slow',
  });
  expect(metrics.detection.state).toBe('warning');
  expect(metrics.detection.sentence).toBe('Detector is at capacity: 1 camera skips frames');
  expect(metrics.hardware.gpuName).toBeNull();
  expect(metrics.hardware.codecs).toEqual([
    { codec: 'h264', records: true, boxDecodes: 'hardware' },
    { codec: 'h265', records: true, boxDecodes: 'hardware' },
    { codec: 'av1', records: false, boxDecodes: 'software' },
  ]);
});

test('the mock sizes every series for the range like the server', async () => {
  const api = box();
  const sizes = {
    '1h': [5000, 720],
    '6h': [60_000, 360],
    '24h': [60_000, 1440],
    '7d': [300_000, 2016],
  } as const;

  for (const [range, [step, count]] of Object.entries(sizes)) {
    const metrics = await api.getSystemMetrics(range as keyof typeof sizes);
    expect(metrics.series.length).toBeGreaterThan(24);
    for (const series of metrics.series) {
      expect(series.stepMs).toBe(step);
      expect(series.values).toHaveLength(count);
    }
    expect(metrics.series.some((series) => series.values.includes(null))).toBe(true);
  }
  const keys = (await api.getSystemMetrics('1h')).series.map((series) => series.key);
  expect(keys).toContain('cpu.recording');
  expect(keys).toContain('cam.front-door.written');
});

test('the mock answers since with only the newer points and is repeatable', async () => {
  const api = box();
  const whole = await api.getSystemMetrics('1h');
  const first = whole.series[0];
  if (!first) throw new Error('no series');
  const since = first.startUnixMs + 5000 * 700;

  const newer = await api.getSystemMetrics('1h', since);

  const cpu = newer.series[0];
  expect(cpu?.values.length).toBeLessThan(first.values.length);
  expect(cpu?.startUnixMs).toBeGreaterThan(since);
  expect(cpu?.values).toEqual(first.values.slice(first.values.length - (cpu?.values.length ?? 0)));
  expect(await api.getSystemMetrics('1h')).toEqual(whole);
});

test('the mock has a detected camera the AI host has not reported, and one the media core has not', async () => {
  const metrics = await box().getSystemMetrics('1h');
  const sideGate = metrics.cameras.find((camera) => camera.id === 'side-gate');
  expect(sideGate).toMatchObject({
    detecting: true,
    decodedFps: null,
    analysedFps: null,
    detectMs: null,
    skippedPercent: null,
  });
  const backGarden = metrics.cameras.find((camera) => camera.id === 'back-garden');
  expect(backGarden).toMatchObject({
    inBitsPerSecond: null,
    receivedFps: null,
    writtenFps: null,
    lostPercent: null,
  });
});
