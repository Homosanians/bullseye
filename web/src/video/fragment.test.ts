import { expect, test } from 'vitest';
import { recordedFile } from './fakes';
import { FragmentSplitter, fileTimescale, fragmentStarts, startsWithKeyframe } from './fragment';

/*
 * Boxes as the media core writes them (src/Bullseye.Media.Mp4/FragmentBox.cs): one moof and one
 * mdat per message; the trun carries data-offset, duration, size and flags for each sample
 * (flags 0x701); a sync sample has flags 0x02000000, any other 0x01010000.
 */
function box(type: string, ...parts: number[][]): number[] {
  const body = parts.flat();
  const size = body.length + 8;
  return [
    (size >>> 24) & 255,
    (size >>> 16) & 255,
    (size >>> 8) & 255,
    size & 255,
    ...Array.from(type, (letter) => letter.charCodeAt(0)),
    ...body,
  ];
}

const u32 = (value: number) => [
  (value >>> 24) & 255,
  (value >>> 16) & 255,
  (value >>> 8) & 255,
  value & 255,
];
const SYNC = 0x02000000;
const NOT_SYNC = 0x01010000;

function fragment(trun: number[], tfhd: number[] = [...u32(0x020000), ...u32(1)]): ArrayBuffer {
  const bytes = [
    ...box(
      'moof',
      box('mfhd', u32(0), u32(7)),
      box(
        'traf',
        box('tfhd', tfhd),
        box('tfdt', u32(0x01000000), u32(0), u32(3600)),
        box('trun', trun),
      ),
    ),
    ...box('mdat', [0, 0, 0, 1, 0x65]),
  ];
  return new Uint8Array(bytes).buffer;
}

const serverTrun = (flags: number) => [
  ...u32(0x701),
  ...u32(1),
  ...u32(100),
  ...u32(3600),
  ...u32(5),
  ...u32(flags),
];

test('a fragment as the media core writes it says whether it starts with a keyframe', () => {
  expect(startsWithKeyframe(fragment(serverTrun(SYNC)))).toBe(true);
  expect(startsWithKeyframe(fragment(serverTrun(NOT_SYNC)))).toBe(false);
});

test('the other places a writer may put the flags are read too', () => {
  // first-sample-flags in the trun
  const first = (flags: number) => [...u32(0x005), ...u32(1), ...u32(100), ...u32(flags)];
  expect(startsWithKeyframe(fragment(first(SYNC)))).toBe(true);
  expect(startsWithKeyframe(fragment(first(NOT_SYNC)))).toBe(false);

  // default-sample-flags in the tfhd, after a default duration and size
  const defaults = (flags: number) => [
    ...u32(0x020038),
    ...u32(1),
    ...u32(3600),
    ...u32(5),
    ...u32(flags),
  ];
  const bare = [...u32(0x001), ...u32(1), ...u32(100)];
  expect(startsWithKeyframe(fragment(bare, defaults(SYNC)))).toBe(true);
  expect(startsWithKeyframe(fragment(bare, defaults(NOT_SYNC)))).toBe(false);
});

test('what is not a fragment, or does not say, is unknown and never throws', () => {
  const init = new Uint8Array([...box('ftyp', [1, 2, 3, 4]), ...box('moov', [0, 0])]).buffer;
  const noFlags = fragment([...u32(0x001), ...u32(1), ...u32(100)]);
  const truncated = fragment(serverTrun(SYNC)).slice(0, 60);
  const lyingSize = new Uint8Array([...u32(0xffffffff), 109, 111, 111, 102, 0, 0]).buffer;
  const zeroSize = new Uint8Array([...u32(0), 109, 111, 111, 102, 0, 0, 0, 0]).buffer;

  expect(startsWithKeyframe(init)).toBeNull();
  expect(startsWithKeyframe(noFlags)).toBeNull();
  expect(startsWithKeyframe(truncated)).toBeNull();
  expect(startsWithKeyframe(lyingSize)).toBeNull();
  expect(startsWithKeyframe(zeroSize)).toBeNull();
  expect(startsWithKeyframe(new ArrayBuffer(0))).toBeNull();
});

test('a recorded file is cut into its init segment and one piece per fragment, however its bytes arrive', () => {
  const whole = new Uint8Array(recordedFile([0, 2, 4], { endSeconds: 6, pictureBytes: 10 }));

  for (const size of [1, 7, 64, whole.length]) {
    const splitter = new FragmentSplitter();
    const pieces: ArrayBuffer[] = [];
    for (let at = 0; at < whole.length; at += size) {
      pieces.push(...splitter.push(whole.subarray(at, at + size)));
    }
    expect(pieces).toHaveLength(4);
    expect(fileTimescale(pieces[0] ?? new ArrayBuffer(0))).toBe(90_000);
    expect(pieces.slice(1).map((piece) => fragmentStarts(piece))).toEqual([[0], [2], [4]]);
    // Nothing lost or doubled.
    expect(pieces.reduce((sum, piece) => sum + piece.byteLength, 0)).toBe(whole.length);
  }

  // The tail of a growing file starts at a fragment and has no init segment.
  const tail = new FragmentSplitter().push(
    new Uint8Array(recordedFile([6, 8], { withInit: false, endSeconds: 10 })),
  );
  expect(tail.map((piece) => fragmentStarts(piece))).toEqual([[6], [8]]);
});

test('the fragments of a recorded file start where their tfdt says, in seconds of the file', () => {
  expect(fragmentStarts(recordedFile([0, 2, 4.5]))).toEqual([0, 2, 4.5]);
  // Another timescale, read from the file's own mdhd.
  expect(fragmentStarts(recordedFile([0, 1.5], { timescale: 1000 }))).toEqual([0, 1.5]);
  expect(fileTimescale(recordedFile([0], { timescale: 1000 }))).toBe(1000);
  // The tail of a growing file has no init segment: the timescale is the one given.
  const tail = recordedFile([10, 12], { withInit: false, timescale: 1000 });
  expect(fileTimescale(tail)).toBeNull();
  expect(fragmentStarts(tail, 1000)).toEqual([10, 12]);
  expect(fragmentStarts(new Uint8Array([0, 0, 0, 99, 1]).buffer)).toEqual([]);
});
