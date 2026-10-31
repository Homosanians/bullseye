import { afterEach, expect, test, vi } from 'vitest';
import { audioCodecFor, audioMime, mseCodec } from './audioSupport';

/** A browser that plays exactly these MSE codecs. */
function playing(...codecs: string[]) {
  const types = new Set(codecs.map(audioMime));
  return (mime: string) => types.has(mime);
}

const chrome = playing('mp4a.40.2', 'opus', 'flac');
const iphone = playing('mp4a.40.2', 'alaw', 'ulaw');

afterEach(() => {
  vi.unstubAllGlobals();
});

test('the codec asked for is aac for an aac camera on a browser that plays aac', () => {
  // The camera's own AAC plays, so it is passed through as it is.
  expect(audioCodecFor('AAC', null, chrome)).toBe('pass');
  expect(audioCodecFor('AAC', 'opus', iphone)).toBe('pass');
});

test("the codec asked for is the box's transcode target for pcma", () => {
  expect(audioCodecFor('PCMA', 'opus', chrome)).toBe('opus');
  expect(audioCodecFor('PCMU', 'mp4a.40.2', chrome)).toBe('aac');
  expect(audioCodecFor('PCMA', 'opus', iphone)).toBe('pass');
});

test('with no transcode target a pcma camera says sound unavailable in this browser', () => {
  expect(audioCodecFor('PCMA', null, chrome)).toBeNull();
});

test('a browser that plays none says sound unavailable in this browser', () => {
  expect(audioCodecFor('AAC', 'opus', playing())).toBeNull();
  // A target this browser does not play is no way out either.
  expect(audioCodecFor('PCMA', 'flac', playing('mp4a.40.2'))).toBeNull();
});

test('g.726 and unsupported codecs never pass', () => {
  expect(audioCodecFor('G726', null, () => true)).toBeNull();
  expect(audioCodecFor('unsupported:G726', 'opus', chrome)).toBe('opus');
  expect(mseCodec('unsupported:x')).toBeNull();
  expect(mseCodec('a"b')).toBeNull();
});

test('the camera codecs map to their mse types', () => {
  expect(audioMime(mseCodec('PCMA') ?? '')).toBe('audio/mp4; codecs="alaw"');
  expect(audioMime(mseCodec('PCMU') ?? '')).toBe('audio/mp4; codecs="ulaw"');
  expect(audioMime(mseCodec('AAC') ?? '')).toBe('audio/mp4; codecs="mp4a.40.2"');
  expect(audioMime(mseCodec('OPUS') ?? '')).toBe('audio/mp4; codecs="opus"');
});

test("the browser's own answer is managed media source's where media source is absent", () => {
  const asked: string[] = [];
  vi.stubGlobal('MediaSource', undefined);
  vi.stubGlobal('ManagedMediaSource', {
    isTypeSupported(mime: string) {
      asked.push(mime);
      return mime.includes('alaw');
    },
  });
  expect(audioCodecFor('PCMA', null)).toBe('pass');
  expect(audioCodecFor('OPUS', null)).toBeNull();
  expect(asked).toEqual(['audio/mp4; codecs="alaw"', 'audio/mp4; codecs="opus"']);
});

test('a browser with no media source plays no sound', () => {
  vi.stubGlobal('MediaSource', undefined);
  vi.stubGlobal('ManagedMediaSource', undefined);
  expect(audioCodecFor('AAC', 'opus')).toBeNull();
});
