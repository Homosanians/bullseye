import { expect, test } from 'vitest';
import { MalformedResponseError, createApiClient } from './client';
import { isAudioEncoder, isAudioEncoderApplied, isCameraAudio, isRecordedSegment } from './shapes';
import { clientWithAnswers } from './testClient';
import type { AudioEncoder, CameraAudio } from './types';

/*
 * The Phase 1e methods of the client: the audio routes, the addresses of the audio socket and
 * the recording's views; then the guards.
 */

const START = Date.parse('2026-10-24T12:00:00.000Z');

const NONE: CameraAudio = {
  deviceId: 'dune',
  hasInput: false,
  streams: [
    {
      role: 'main',
      state: 'none',
      codec: null,
      sampleRate: null,
      channels: null,
      recordable: true,
    },
    { role: 'sub', state: 'none', codec: null, sampleRate: null, channels: null, recordable: true },
  ],
  readAt: null,
  transcodeTarget: null,
  talk: null,
};
const ENCODER: AudioEncoder = {
  role: 'main',
  state: 'on',
  current: { encoding: 'G711', sampleRateKhz: 8, bitrateKbps: 64 },
  options: [{ encoding: 'AAC', sampleRatesKhz: [16], bitratesKbps: [64] }],
  canTurnOn: true,
  recommendAac: true,
  notes: [],
};

test('a camera with no audio input has no streams with audio', async () => {
  const { api } = clientWithAnswers({ 'GET devices/{id}/audio': NONE });
  const audio = await api.getCameraAudio('dune');
  expect(audio.hasInput).toBe(false);
  expect(audio.streams.filter((stream) => stream.state !== 'none')).toEqual([]);
});

test('the guards refuse an audio encoder with an unknown state', () => {
  expect(isAudioEncoder(ENCODER)).toBe(true);
  expect(isAudioEncoder({ ...ENCODER, state: 'muted' })).toBe(false);
  expect(isCameraAudio({ ...NONE, streams: [{ ...NONE.streams[0], state: 'muted' }] })).toBe(false);
  expect(isCameraAudio({ ...NONE, talk: {} })).toBe(false);
  expect(isAudioEncoderApplied({ applied: null, differences: [{ field: 'x' }] })).toBe(false);
  expect(
    isRecordedSegment({
      start: '2026-10-24T12:00:00.000Z',
      durationMs: 1,
      sizeBytes: 1,
      open: false,
      audio: { codec: 'mp4a.40.2', sampleRate: 16000, channels: 1 },
    }),
  ).toBe(false);
});

test('an audio answer that does not fit is a malformed response', async () => {
  const { api } = clientWithAnswers({
    'GET devices/{id}/streams/{role}/audio-encoder': { ...ENCODER, state: 'muted' },
  });
  await expect(api.getAudioEncoder('yard', 'main')).rejects.toBeInstanceOf(MalformedResponseError);
});

test('put audio encoder sends only the members that change', async () => {
  const { api, requests } = clientWithAnswers({
    'PUT devices/{id}/streams/{role}/audio-encoder': {
      applied: { encoding: 'AAC' },
      differences: [],
    },
  });
  await api.putAudioEncoder('yard', 'sub', { encoding: 'AAC' });
  expect(requests).toHaveLength(1);
  expect(requests[0]).toMatchObject({
    method: 'PUT',
    url: '/api/v1/devices/yard/streams/sub/audio-encoder',
    body: { encoding: 'AAC' },
  });
  expect(requests[0]?.body).toEqual({ encoding: 'AAC' });
});

test('refresh camera audio posts and reads the answer', async () => {
  const { api, requests } = clientWithAnswers({ 'POST devices/{id}/audio/refresh': NONE });
  expect(await api.refreshCameraAudio('dune')).toEqual(NONE);
  expect(requests[0]).toMatchObject({
    method: 'POST',
    url: '/api/v1/devices/dune/audio/refresh',
  });
});

const plain = createApiClient({ baseUrl: '/api/v1' });

test("a recording url without a view is exactly today's", () => {
  const today = plain.segmentUrl('gate', 'main', new Date(START).toISOString());
  expect(plain.recordingUrl('gate', 'main', START)).toBe(today);
  expect(today).toBe(`/api/v1/devices/gate/recordings/main/${START}.mp4`);
});

test('a both tracks recording url carries after only when given', () => {
  const without = new URL(
    plain.recordingUrl('gate', 'main', START, { tracks: 'all', audio: 'aac@16000/1' }),
    'https://box.example',
  );
  expect(without.pathname).toBe(`/api/v1/devices/gate/recordings/main/${START}.mp4`);
  expect(without.searchParams.get('tracks')).toBe('all');
  expect(without.searchParams.get('audio')).toBe('aac@16000/1');
  expect(without.searchParams.has('after')).toBe(false);

  const withAfter = new URL(
    plain.recordingUrl('gate', 'main', START, { tracks: 'all', audio: 'pass', after: 0 }),
    'https://box.example',
  );
  expect(withAfter.searchParams.get('audio')).toBe('pass');
  expect(withAfter.searchParams.get('after')).toBe('0');
});

test('the live audio url is a socket on this origin with the codec and the start', () => {
  const url = new URL(plain.liveAudioUrl('gate', 'sub', 'aac', START));
  expect(url.protocol).toMatch(/^wss?:$/);
  expect(url.pathname).toBe('/api/v1/devices/gate/live/sub/audio');
  expect(url.searchParams.get('codec')).toBe('aac');
  expect(url.searchParams.get('from')).toBe(String(START));
});

test('the live audio url without a start leaves the start to the player', () => {
  const url = new URL(plain.liveAudioUrl('gate', 'main', 'pass'));
  expect(url.searchParams.get('codec')).toBe('pass');
  expect(url.searchParams.has('from')).toBe(false);
});

test('the talk url is a socket on this origin for the camera', () => {
  const url = new URL(plain.talkUrl('front door'));
  expect(url.protocol).toMatch(/^wss?:$/);
  expect(url.pathname).toBe('/api/v1/devices/front%20door/talk');
  expect(url.search).toBe('');
});

test('the guards take talk facts that are supported or not, and refuse half of them', () => {
  const backchannel = {
    supported: true,
    how: 'onvif_backchannel',
    vendorApi: null,
    codec: 'PCMU',
    sampleRate: 8000,
  };
  const vendor = { ...backchannel, how: 'vendor', vendorApi: 'dahua' };
  expect(isCameraAudio({ ...NONE, talk: backchannel })).toBe(true);
  expect(isCameraAudio({ ...NONE, talk: vendor })).toBe(true);
  expect(isCameraAudio({ ...NONE, talk: { supported: false } })).toBe(true);
  expect(isCameraAudio({ ...NONE, talk: { ...backchannel, how: 'smoke' } })).toBe(false);
  expect(isCameraAudio({ ...NONE, talk: { supported: true } })).toBe(false);
  expect(isCameraAudio({ ...NONE, talk: { ...backchannel, sampleRate: '8000' } })).toBe(false);
});
