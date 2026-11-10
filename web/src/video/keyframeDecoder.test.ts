import { expect, test, vi } from 'vitest';
import { KeyframeDecoders, type DecoderLike, type FrameLike } from './keyframeDecoder';
import type { KeyframeConfig } from './keyframeWire';

/*
 * The decoders of trick play: each keyframe decoded on its own, its frame closed at once (a phone
 * has few), a few decoders shared by the cameras, a failing one dropped.
 */

const config = (codec: string, byte = 1): KeyframeConfig => ({
  codec,
  codedWidth: 640,
  codedHeight: 360,
  description: new Uint8Array([byte]),
});

function pool(options: { max?: number; failOn?: string; supported?: boolean } = {}) {
  const made: { codec: string; closed: boolean; configured: string[] }[] = [];
  const frames: { closed: boolean }[] = [];
  const decoders = new KeyframeDecoders({
    max: options.max ?? 2,
    isSupported: vi.fn(() => Promise.resolve(options.supported ?? true)),
    chunk: (data) => ({ data }) as unknown as EncodedVideoChunk,
    toImage: () => Promise.resolve({ close: vi.fn() } as unknown as ImageBitmap),
    make: (output, error) => {
      const record = { codec: '', closed: false, configured: [] as string[] };
      made.push(record);
      let pending = false;
      const decoder: DecoderLike = {
        get state() {
          return record.closed ? 'closed' : 'configured';
        },
        configure: (wanted) => {
          record.codec = wanted.codec;
          record.configured.push(wanted.codec);
        },
        decode: () => {
          pending = true;
        },
        flush: () => {
          if (record.codec === options.failOn) {
            error(new Error('broken'));
            return Promise.reject(new Error('broken'));
          }
          if (pending) {
            pending = false;
            const frame: FrameLike & { closed: boolean } = {
              displayWidth: 640,
              displayHeight: 360,
              closed: false,
              close() {
                this.closed = true;
              },
            };
            frames.push(frame);
            output(frame);
          }
          return Promise.resolve();
        },
        close: () => {
          record.closed = true;
        },
      };
      return decoder;
    },
  });
  return { decoders, made, frames };
}

test('a keyframe comes out as a picture of its own, and the decoder’s frame is closed at once', async () => {
  const { decoders, frames } = pool();

  const picture = await decoders.decode(config('avc1.64001F'), new Uint8Array([0, 0, 0, 1, 0x65]));

  expect(picture.width).toBe(640);
  expect(picture.height).toBe(360);
  expect(frames).toHaveLength(1);
  expect(frames[0]?.closed).toBe(true);
});

test('one decoder serves a configuration; past the most, the least used one is configured anew, none closed', async () => {
  const { decoders, made } = pool({ max: 2 });
  const sample = new Uint8Array([1]);

  await decoders.decode(config('avc1.a', 1), sample);
  await decoders.decode(config('avc1.a', 1), sample);
  await decoders.decode(config('avc1.b', 2), sample);
  await decoders.decode(config('avc1.a', 1), sample);
  await decoders.decode(config('avc1.c', 3), sample);
  await Promise.resolve();

  // b was the least recently used when c came: its decoder took c's configuration.
  expect(made.map((each) => each.configured)).toEqual([['avc1.a'], ['avc1.b', 'avc1.c']]);
  expect(made.map((each) => each.closed)).toEqual([false, false]);
});

test('a decoder that fails rejects its keyframe, and the next one gets a new decoder', async () => {
  const { decoders, made } = pool({ failOn: 'hvc1.x' });

  await expect(decoders.decode(config('hvc1.x'), new Uint8Array([1]))).rejects.toThrow();
  await expect(decoders.decode(config('hvc1.x'), new Uint8Array([1]))).rejects.toThrow();

  expect(made).toHaveLength(2);
});

test('support is asked once per configuration', async () => {
  const isSupported = vi.fn(() => Promise.resolve(false));
  const decoders = new KeyframeDecoders({ max: 1, isSupported });

  expect(await decoders.supported(config('hvc1.1.6.L93.90'))).toBe(false);
  expect(await decoders.supported(config('hvc1.1.6.L93.90'))).toBe(false);

  expect(isSupported).toHaveBeenCalledTimes(1);
  expect(isSupported).toHaveBeenCalledWith(
    expect.objectContaining({ codec: 'hvc1.1.6.L93.90', optimizeForLatency: true }),
  );
});
