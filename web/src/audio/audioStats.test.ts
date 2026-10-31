import { expect, test } from 'vitest';
import type { CameraAudio } from '../api/types';
import { formatName, liveSoundReading, recordedSoundReading, soundWords } from './audioStats';
import { FELL_BEHIND, NO_AUDIO_RECORDED, UNAVAILABLE_IN_BROWSER } from './useTileAudio';
import { audioInitFormat } from './liveAudio';

const camera = (codec: string, sampleRate: number, channels: number): CameraAudio => ({
  deviceId: 'gate',
  hasInput: true,
  streams: [{ role: 'main', state: 'on', codec, sampleRate, channels, recordable: true }],
  readAt: null,
  transcodeTarget: 'opus',
  talk: null,
});

const recorded = (view: string, codec: string, sampleRate: number, channels: number) =>
  recordedSoundReading(
    camera('AAC', 16000, 1),
    'on',
    null,
    view,
    { codec, sampleRate, channels, expired: false },
    null,
  )?.delivered;

test('a recorded file resampled to the view rate reads converted, never passed through', () => {
  expect(recorded('aac@16000/1', 'mp4a.40.2', 8000, 1)).toEqual({
    format: 'AAC 16 kHz mono',
    how: 'converted from 8 kHz',
  });
  expect(recorded('aac@16000/1', 'mp4a.40.2', 16000, 2)?.how).toBe('converted from stereo');
  expect(recorded('aac@16000/1', 'mp4a.40.2', 16000, 1)?.how).toBe('passed through');
  expect(recorded('opus@8000/1', 'alaw', 8000, 1)?.how).toBe('transcoded from G.711 A-law');
});

/** An init segment whose audio sample entry says `channels` at `rate`. */
function init(type: string, channels: number, rate: number): ArrayBuffer {
  const entry = new Uint8Array(36);
  const view = new DataView(entry.buffer);
  view.setUint32(0, 36);
  for (let index = 0; index < 4; index++) entry[4 + index] = type.charCodeAt(index);
  view.setUint16(24, channels);
  view.setUint16(26, 16);
  view.setUint32(32, rate * 65536);
  return new Uint8Array([0, 0, 0, 8, 0x6d, 0x6f, 0x6f, 0x76, ...entry]).buffer;
}

test('the init segment says the rate and channels of what the socket sends', () => {
  expect(audioInitFormat(init('Opus', 2, 48000))).toEqual({ sampleRate: 48000, channels: 2 });
  expect(audioInitFormat(init('mp4a', 1, 16000))).toEqual({ sampleRate: 16000, channels: 1 });
  expect(audioInitFormat(new Uint8Array([0, 0, 0, 8, 0x6d, 0x6f, 0x6f, 0x66]).buffer)).toBeNull();
});

test('live transcoded sound takes its channels from the socket init, not the camera', () => {
  const reading = liveSoundReading(camera('PCMA', 8000, 2), 'on', null, 'opus', {
    codec: 'opus',
    sampleRate: 48000,
    channels: 1,
    audioEnd: null,
    videoEnd: null,
    playhead: 0,
  });
  expect(reading?.delivered).toEqual({
    format: 'Opus 48 kHz mono',
    how: 'transcoded from G.711 A-law',
  });
});

test('the overlay flags a codec the box does not know', () => {
  expect(formatName('unsupported:G729', 8000, 1)).toBe('unsupported (G729) 8 kHz mono');
  expect(formatName('PCMA', 8000, 1)).toBe('G.711 A-law 8 kHz mono');
});

test('the overlay says an unavailable sound in the speaker’s own words', () => {
  for (const reason of [FELL_BEHIND, NO_AUDIO_RECORDED, UNAVAILABLE_IN_BROWSER]) {
    expect(soundWords({ sound: 'unavailable', reason })).toBe(reason);
  }
  expect(soundWords({ sound: 'unavailable', reason: null })).toBe(UNAVAILABLE_IN_BROWSER);
});
