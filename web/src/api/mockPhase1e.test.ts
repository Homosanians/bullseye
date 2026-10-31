import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { segmentAudioOf } from './mockPhase1e';
import { PROBLEM_FORBIDDEN, PROBLEM_NOT_FOUND, PROBLEM_VALIDATION } from './types';

const NOW = Date.parse('2026-10-24T12:00:00Z');

function box(options: { as?: 'live' } = {}) {
  const plane = createMockControlPlane(NOW, options);
  return { plane, client: createApiClient({ fetch: plane.fetch }) };
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error;
}

test('the mock gives gate aac on both streams and dune no audio', async () => {
  const { client } = box();
  const gate = await client.getCameraAudio('gate');
  expect(gate.streams.map((stream) => [stream.codec, stream.sampleRate])).toEqual([
    ['AAC', 16_000],
    ['AAC', 16_000],
  ]);
  expect(gate.transcodeTarget).toBe('opus');
  expect(gate.talk).toEqual({
    supported: true,
    how: 'onvif_backchannel',
    vendorApi: null,
    codec: 'PCMU',
    sampleRate: 8000,
  });
  const dune = await client.getCameraAudio('dune');
  expect(dune.hasInput).toBe(false);
  expect(dune.streams.every((stream) => stream.state === 'none')).toBe(true);
  expect(dune.talk).toEqual({ supported: false });
});

test('the mock gives yard pcma at 8 khz and porch g726 that is recordable, as on the server', async () => {
  const { client } = box();
  const yard = await client.getCameraAudio('yard');
  expect(yard.streams[0]).toMatchObject({ codec: 'PCMA', sampleRate: 8000, recordable: true });
  const porch = await client.getCameraAudio('porch');
  expect(porch.streams[0]).toMatchObject({ codec: 'G726', recordable: true });
});

test('the mock recommends aac for yard and not for gate', async () => {
  const { client } = box();
  expect((await client.getAudioEncoder('yard', 'main')).recommendAac).toBe(true);
  expect((await client.getAudioEncoder('gate', 'main')).recommendAac).toBe(false);
});

test('putting aac on yard changes what its stream carries and stops the recommendation', async () => {
  const { client } = box();
  const answer = await client.putAudioEncoder('yard', 'main', { encoding: 'AAC' });
  expect(answer.applied?.encoding).toBe('AAC');
  expect(answer.differences).toEqual([]);
  expect((await client.getAudioEncoder('yard', 'main')).recommendAac).toBe(false);
  const audio = await client.getCameraAudio('yard');
  expect(audio.streams[0]?.codec).toBe('AAC');
  expect(audio.streams[1]?.codec).toBe('PCMA');
});

test('a sample rate the camera does not take is listed as a difference', async () => {
  const { client } = box();
  const answer = await client.putAudioEncoder('gate', 'main', { sampleRateKhz: 22 });
  expect(answer.differences).toEqual([{ field: 'sampleRateKhz', wanted: '22', actual: '16' }]);
});

test('an unknown camera is a 404 and a camera with no input refuses an encoder change', async () => {
  const { client } = box();
  expect((await problemOf(client.getCameraAudio('nowhere'))).problem.type).toBe(PROBLEM_NOT_FOUND);
  const refused = await problemOf(client.putAudioEncoder('dune', 'main', { encoding: 'AAC' }));
  expect(refused.problem.type).toBe(PROBLEM_VALIDATION);
});

test('a live-only user sees the audio of gate but may not tune it', async () => {
  const { client, plane } = box({ as: 'live' });
  expect((await client.getCameraAudio('gate')).hasInput).toBe(true);
  const refused = await problemOf(client.getAudioEncoder('gate', 'main'));
  expect(refused.problem.type).toBe(PROBLEM_FORBIDDEN);
  // The server's refresh, which no screen calls: the mock refuses it as the server would.
  const refresh = await plane.fetch('/api/v1/devices/gate/audio/refresh', { method: 'POST' });
  expect(refresh.status).toBe(403);
});

test('half the segments of gate have audio and no other camera has any', async () => {
  const { client } = box();
  const query = {
    stream: 'main' as const,
    from: new Date(NOW - 3_600_000).toISOString(),
    to: new Date(NOW).toISOString(),
  };
  const gate = await client.listSegments('gate', query);
  const withAudio = gate.filter((segment) => segment.audio !== null);
  expect(gate.length).toBeGreaterThan(10);
  expect(Math.abs(withAudio.length - gate.length / 2)).toBeLessThanOrEqual(1);
  expect(segmentAudioOf('yard', NOW)).toBeNull();
});
