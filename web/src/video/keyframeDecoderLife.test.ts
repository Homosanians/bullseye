import { expect, test, vi } from 'vitest';
import {
  DECODER_IDLE_MS,
  KeyframeDecoders,
  pictureSize,
  type DecoderLike,
  type FrameLike,
} from './keyframeDecoder';
import type { KeyframeConfig } from './keyframeWire';

/*
 * What trick play's decoders hold, and for how long: a decoder idle a few seconds goes back (a
 * phone's live tiles need it), a picture is no bigger than a screen shows, and a decoder that
 * refuses its configuration at once is closed.
 */

const config = (codec: string): KeyframeConfig => ({
  codec,
  codedWidth: 3840,
  codedHeight: 2160,
  description: new Uint8Array([1]),
});

function pool(options: { refuse?: string; maxSide?: number; max?: number } = {}) {
  const timers: { work: () => void; ms: number; cleared: boolean }[] = [];
  const decoders: { closed: boolean }[] = [];
  const sizes: { width: number; height: number }[] = [];
  const pool = new KeyframeDecoders({
    max: options.max ?? 2,
    ...(options.maxSide === undefined ? {} : { maxSide: options.maxSide }),
    chunk: (data) => ({ data }) as unknown as EncodedVideoChunk,
    toImage: (_frame, size) => {
      sizes.push(size);
      return Promise.resolve({} as ImageBitmap);
    },
    setTimer: (work, ms) => {
      const timer = { work, ms, cleared: false };
      timers.push(timer);
      return timer;
    },
    clearTimer: (timer) => {
      (timer as { cleared: boolean }).cleared = true;
    },
    make: (output) => {
      const record = { closed: false };
      decoders.push(record);
      const decoder: DecoderLike = {
        get state() {
          return record.closed ? 'closed' : 'configured';
        },
        configure: (wanted) => {
          if (wanted.codec === options.refuse) throw new TypeError('not this one');
        },
        decode: () => {
          const frame: FrameLike = {
            displayWidth: 3840,
            displayHeight: 2160,
            close: () => undefined,
          };
          output(frame);
        },
        flush: () => Promise.resolve(),
        close: () => {
          record.closed = true;
        },
      };
      return decoder;
    },
  });
  const settle = async () => {
    for (let i = 0; i < 5; i++) await Promise.resolve();
  };
  return { pool, timers, decoders, sizes, settle };
}

test(`a decoder unused for ${String(DECODER_IDLE_MS)} ms is closed, and made again when next needed`, async () => {
  const { pool: decoders, timers, decoders: made, settle } = pool();
  await decoders.decode(config('hvc1.a'), new Uint8Array([1]));
  await settle();

  const idle = timers.filter((timer) => !timer.cleared).at(-1);
  expect(idle?.ms).toBe(DECODER_IDLE_MS);
  idle?.work();
  await settle();
  expect(made.map((each) => each.closed)).toEqual([true]);

  await decoders.decode(config('hvc1.a'), new Uint8Array([1]));
  expect(made).toHaveLength(2);
});

test('a decoder used again before it is idle stays', async () => {
  const { pool: decoders, timers, decoders: made, settle } = pool();
  await decoders.decode(config('hvc1.a'), new Uint8Array([1]));
  await settle();
  const first = timers.at(-1);
  await decoders.decode(config('hvc1.a'), new Uint8Array([1]));
  await settle();

  first?.work();
  await settle();
  expect(made.map((each) => each.closed)).toEqual([false]);
});

test('a 4K keyframe is made a picture no bigger than the screen shows', async () => {
  const { pool: decoders, sizes } = pool({ maxSide: 1920 });

  const picture = await decoders.decode(config('hvc1.a'), new Uint8Array([1]));

  expect(sizes).toEqual([{ width: 1920, height: 1080 }]);
  expect([picture.width, picture.height]).toEqual([1920, 1080]);
  expect(pictureSize(640, 360, 1920)).toEqual({ width: 640, height: 360 });
});

test('a decoder that refuses its configuration at once is closed, and the keyframe rejected', async () => {
  const { pool: decoders, decoders: made } = pool({ refuse: 'hvc1.bad' });

  await expect(decoders.decode(config('hvc1.bad'), new Uint8Array([1]))).rejects.toThrow();

  expect(made.map((each) => each.closed)).toEqual([true]);
  vi.restoreAllMocks();
});

test('a decoder that refuses the configuration of another camera is let go of, not kept under its key', async () => {
  const { pool: decoders, decoders: made } = pool({ refuse: 'hvc1.bad', max: 1 });
  await decoders.decode(config('hvc1.a'), new Uint8Array([1]));

  // The one decoder is reconfigured for the other camera, which it refuses.
  await expect(decoders.decode(config('hvc1.bad'), new Uint8Array([1]))).rejects.toThrow();
  expect(made.map((each) => each.closed)).toEqual([true]);

  // The first camera gets a decoder that works again.
  await expect(decoders.decode(config('hvc1.a'), new Uint8Array([1]))).resolves.toHaveProperty(
    'image',
  );
  expect(made.at(-1)?.closed).toBe(false);
});
