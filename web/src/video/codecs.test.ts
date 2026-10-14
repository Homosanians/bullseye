import { afterEach, expect, test, vi } from 'vitest';
import { canPlay, codecName, codecWords, mediaSourceClass, mimeType } from './codecs';

afterEach(() => {
  vi.unstubAllGlobals();
});

test('a codec string becomes the type a source buffer is made with', () => {
  expect(mimeType('avc1.64001F')).toBe('video/mp4; codecs="avc1.64001F"');
});

test('codecs are named as people know them', () => {
  expect(codecName('avc1.64001F')).toBe('H.264');
  expect(codecName('avc3.64001F')).toBe('H.264');
  expect(codecName('hvc1.1.6.L93.90')).toBe('H.265');
  expect(codecName('hev1.1.6.L93.90')).toBe('H.265');
  expect(codecName('av01.0.04M.08')).toBe('av01.0.04M.08');
});

test('a camera’s codec in words is never the raw text, and the prefix is read before the digits', () => {
  expect(codecWords('hvc1.1.6.L150.90')).toBe('H.265');
  expect(codecWords('hev1.1.6.L93.90')).toBe('H.265');
  expect(codecWords('avc1.64001F')).toBe('H.264');
  // The digits 265 are in the string; the prefix says what it is.
  expect(codecWords('avc1.64002650')).toBe('H.264');
  expect(codecWords('H.265')).toBe('H.265');
  expect(codecWords('HEVC')).toBe('H.265');
  expect(codecWords('H.264')).toBe('H.264');
  expect(codecWords('av01.0.04M.08')).toBe('Other codec');
  expect(codecWords('mjpeg-x')).toBe('Other codec');
  // What the live tiles show does not change.
  expect(codecName('av01.0.04M.08')).toBe('av01.0.04M.08');
});

test('whether a codec plays is the browser’s answer, and no media source at all means no', () => {
  const only264 = { isTypeSupported: (type: string) => type.includes('avc1') };

  expect(canPlay('avc1.64001F', only264)).toBe(true);
  expect(canPlay('hvc1.1.6.L93.90', only264)).toBe(false);
  expect(canPlay('avc1.64001F', null)).toBe(false);
});

test('a codec string that could end the quoted value is never handed to the browser', () => {
  const asked: string[] = [];
  const anything = {
    isTypeSupported: (type: string) => {
      asked.push(type);
      return true;
    },
  };

  expect(canPlay('avc1"; evil="', anything)).toBe(false);
  expect(canPlay('', anything)).toBe(false);
  expect(asked).toEqual([]);
});

test('the media source class is MediaSource, or ManagedMediaSource where only that exists', () => {
  // jsdom has neither.
  expect(mediaSourceClass()).toBeNull();

  const managed = { isTypeSupported: () => true };
  vi.stubGlobal('ManagedMediaSource', managed);
  expect(mediaSourceClass()).toBe(managed);

  const plain = { isTypeSupported: () => true };
  vi.stubGlobal('MediaSource', plain);
  expect(mediaSourceClass()).toBe(plain);
});
