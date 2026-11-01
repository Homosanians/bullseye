import { afterEach, expect, test, vi } from 'vitest';
import { browserDecodes } from './browserCodecs';

/** Gives the test's browser a `mediaCapabilities` whose `decodingInfo` answers with `info`. */
function capabilities(info: { supported: boolean; powerEfficient: boolean }) {
  const decodingInfo = vi.fn(() => Promise.resolve({ ...info, smooth: true }));
  Object.defineProperty(navigator, 'mediaCapabilities', {
    value: { decodingInfo },
    configurable: true,
  });
  return decodingInfo;
}

afterEach(() => {
  Reflect.deleteProperty(navigator, 'mediaCapabilities');
});

test('power efficient decoding reads as hardware', async () => {
  const decodingInfo = capabilities({ supported: true, powerEfficient: true });
  expect(await browserDecodes('h264')).toBe('hardware');
  expect(decodingInfo).toHaveBeenCalledWith({
    type: 'media-source',
    video: {
      contentType: 'video/mp4; codecs="avc1.640028"',
      width: 1920,
      height: 1080,
      bitrate: 4_000_000,
      framerate: 25,
    },
  });
});

test('supported but not efficient reads as software', async () => {
  const decodingInfo = capabilities({ supported: true, powerEfficient: false });
  expect(await browserDecodes('h265')).toBe('software');
  expect(await browserDecodes('av1')).toBe('software');
  const asked = (decodingInfo.mock.calls as unknown as [MediaDecodingConfiguration][]).map(
    ([config]) => config.video?.contentType,
  );
  expect(asked).toEqual([
    'video/mp4; codecs="hvc1.1.6.L120.90"',
    'video/mp4; codecs="av01.0.08M.08"',
  ]);
});

test('an unsupported codec reads no', async () => {
  capabilities({ supported: false, powerEfficient: false });
  expect(await browserDecodes('av1')).toBe('no');
});

test('a browser without mediaCapabilities has not said: null', async () => {
  expect('mediaCapabilities' in navigator).toBe(false);
  expect(await browserDecodes('h264')).toBeNull();
});

test('a check that fails has not said: null', async () => {
  Object.defineProperty(navigator, 'mediaCapabilities', {
    value: { decodingInfo: () => Promise.reject(new Error('not allowed')) },
    configurable: true,
  });
  expect(await browserDecodes('h265')).toBeNull();
});
