import { expect, test } from 'vitest';
import { parseKeyframeAnswer } from './keyframeWire';

/*
 * The box's keyframe answer as Bullseye.Contracts' KeyframeWire lays it out (and the media core's
 * KeyframeEndpointTests read back): records of a type, a length and a payload, big-endian.
 */

function record(type: number, payload: number[]): number[] {
  const length = payload.length;
  return [
    type,
    (length >>> 24) & 255,
    (length >>> 16) & 255,
    (length >>> 8) & 255,
    length & 255,
    ...payload,
  ];
}

function int64(value: number): number[] {
  const view = new DataView(new ArrayBuffer(8));
  view.setBigInt64(0, BigInt(value));
  return [...new Uint8Array(view.buffer)];
}

const config = (codec: string, width: number, height: number, description: number[]) =>
  record(1, [
    codec.length,
    ...Array.from({ length: codec.length }, (_, i) => codec.charCodeAt(i)),
    width >> 8,
    width & 255,
    height >> 8,
    height & 255,
    ...description,
  ]);

const answer = (...records: number[][]) =>
  new Uint8Array([0x42, 0x4b, 0x46, 0x31, ...records.flat()]);

test('a keyframe carries the configuration sent before it, and a moment of the same keyframe its times', () => {
  const records = parseKeyframeAnswer(
    answer(
      config('avc1.64001F', 640, 360, [1, 0x64, 0, 0x1f]),
      record(2, [...int64(1_000_500), ...int64(1_000_000), ...int64(1_002_000), 0, 0, 0, 1, 0x65]),
      record(3, [...int64(1_001_900), ...int64(1_000_000), ...int64(1_002_000)]),
      record(4, [...int64(1_009_000), 2]),
      record(5, [0]),
    ),
  );

  expect(records).toEqual([
    {
      kind: 'keyframe',
      askedMs: 1_000_500,
      keyframeMs: 1_000_000,
      nextMs: 1_002_000,
      config: {
        codec: 'avc1.64001F',
        codedWidth: 640,
        codedHeight: 360,
        description: new Uint8Array([1, 0x64, 0, 0x1f]),
      },
      sample: new Uint8Array([0, 0, 0, 1, 0x65]),
    },
    { kind: 'same', askedMs: 1_001_900, keyframeMs: 1_000_000, nextMs: 1_002_000 },
    { kind: 'none', askedMs: 1_009_000, reason: 'not-yet' },
    { kind: 'end', cut: false },
  ]);
});

test('a new configuration applies from the keyframe after it; an unknown record is passed over', () => {
  const records = parseKeyframeAnswer(
    answer(
      config('hvc1.1.6.L93.90', 640, 360, [1]),
      record(2, [...int64(1), ...int64(1), ...int64(2), 9]),
      record(9, [1, 2, 3]),
      config('hvc1.1.6.L120.90', 1920, 1080, [1, 2]),
      record(2, [...int64(5), ...int64(5), ...int64(6), 8]),
      record(5, [1]),
    ),
  );

  const keyframes = records.flatMap((each) => (each.kind === 'keyframe' ? [each] : []));
  expect(keyframes.map((each) => each.config.codec)).toEqual([
    'hvc1.1.6.L93.90',
    'hvc1.1.6.L120.90',
  ]);
  expect(records.at(-1)).toEqual({ kind: 'end', cut: true });
});

test('bytes that are not an answer are refused', () => {
  expect(() => parseKeyframeAnswer(new Uint8Array([1, 2, 3, 4]))).toThrow();
  expect(() =>
    parseKeyframeAnswer(answer(record(2, [...int64(1), ...int64(1), ...int64(2)]))),
  ).toThrow();
  expect(() => parseKeyframeAnswer(answer([5, 0, 0, 0, 9, 0]))).toThrow();
});

test('an answer cut short, a record shorter than its fields, or one past the end is refused', () => {
  const keyframe = record(2, [...int64(1), ...int64(1), ...int64(2), 9]);
  const head = config('avc1.64001F', 640, 360, [1]);
  // No end: the connection broke on the way.
  expect(() => parseKeyframeAnswer(answer(head, keyframe))).toThrow();
  // A repeat with two of its three times.
  expect(() =>
    parseKeyframeAnswer(answer(record(3, [...int64(1), ...int64(1)]), record(5, [0]))),
  ).toThrow();
  // A miss without its reason.
  expect(() => parseKeyframeAnswer(answer(record(4, int64(1)), record(5, [0])))).toThrow();
  // A configuration whose codec string runs past it.
  expect(() => parseKeyframeAnswer(answer(record(1, [20, 0x61]), record(5, [0])))).toThrow();
  // A record after the end.
  expect(() => parseKeyframeAnswer(answer(head, record(5, [0]), keyframe))).toThrow();
  expect(parseKeyframeAnswer(answer(head, keyframe, record(5, [0])))).toHaveLength(2);
});
