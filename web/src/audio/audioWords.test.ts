import { expect, test } from 'vitest';
import { audioCodecWords, kilobitsPerSecond, kilohertz } from './audioWords';

test('an audio codec has one wording whichever spelling it comes in', () => {
  expect(audioCodecWords('PCMA')).toBe('G.711 A-law');
  expect(audioCodecWords('alaw')).toBe('G.711 A-law');
  expect(audioCodecWords('PCMU')).toBe('G.711 µ-law');
  expect(audioCodecWords('G711')).toBe('G.711');
  expect(audioCodecWords('G726')).toBe('G.726');
  expect(audioCodecWords('G726-32')).toBe('G.726 32 kbit/s');
  expect(audioCodecWords('AAC')).toBe('AAC');
  expect(audioCodecWords('mp4a.40.2')).toBe('AAC');
  expect(audioCodecWords('aac')).toBe('AAC');
  expect(audioCodecWords('OPUS')).toBe('Opus');
  expect(audioCodecWords('flac')).toBe('FLAC');
});

test('an unsupported codec is said by its own name', () => {
  expect(audioCodecWords('unsupported:G729')).toBe('G729');
  expect(audioCodecWords('unsupported:G726-24')).toBe('G.726 24 kbit/s');
});

test('rates and bitrates are said in kilohertz and kilobits per second', () => {
  expect(kilohertz(16_000)).toBe('16 kHz');
  expect(kilohertz(44_100)).toBe('44.1 kHz');
  expect(kilobitsPerSecond(63.6)).toBe('64 kbit/s');
  expect(kilobitsPerSecond(null)).toBe('– kbit/s');
});
