/*
 * The one thing the live player reads out of the MP4 it is handed: whether a fragment starts
 * with a keyframe. It needs that to forget old video safely. A source buffer removes whole
 * groups of pictures: a removal that ends between two keyframes is extended to the next one,
 * which on a camera with long groups can be the picture being shown. So the player only ever
 * removes up to a keyframe it has seen.
 *
 * The media core sends one `moof` and one `mdat` per message with one sample each, and writes
 * the sample's flags in the `trun` (src/Bullseye.Media.Mp4/FragmentBox.cs). The two other
 * places the format allows are read as well. Anything else is "unknown", never an error.
 */

const MOOF = 0x6d6f6f66;
const TRAF = 0x74726166;
const TFHD = 0x74666864;
const TRUN = 0x7472756e;

/** sample_is_non_sync_sample, in a sample's flags. */
const NON_SYNC = 0x00010000;

const TFHD_BASE_DATA_OFFSET = 0x000001;
const TFHD_SAMPLE_DESCRIPTION = 0x000002;
const TFHD_DEFAULT_DURATION = 0x000008;
const TFHD_DEFAULT_SIZE = 0x000010;
const TFHD_DEFAULT_FLAGS = 0x000020;

const TRUN_DATA_OFFSET = 0x000001;
const TRUN_FIRST_SAMPLE_FLAGS = 0x000004;
const TRUN_SAMPLE_DURATION = 0x000100;
const TRUN_SAMPLE_SIZE = 0x000200;
const TRUN_SAMPLE_FLAGS = 0x000400;

interface Span {
  /** First byte of the box's content, after its header. */
  start: number;
  end: number;
}

/** The first box of a type between two offsets, or null. Boxes with a 64-bit size are not looked into. */
function find(view: DataView, from: number, to: number, type: number): Span | null {
  let at = from;
  while (at + 8 <= to) {
    const size = view.getUint32(at);
    if (size < 8 || at + size > to) return null;
    if (view.getUint32(at + 4) === type) return { start: at + 8, end: at + size };
    at += size;
  }
  return null;
}

function firstSampleFlags(view: DataView): number | null {
  const moof = find(view, 0, view.byteLength, MOOF);
  const traf = moof && find(view, moof.start, moof.end, TRAF);
  const trun = traf && find(view, traf.start, traf.end, TRUN);
  if (!traf || !trun) return null;

  const flags = view.getUint32(trun.start) & 0xffffff;
  if (view.getUint32(trun.start + 4) === 0) return null;
  let at = trun.start + 8;
  if (flags & TRUN_DATA_OFFSET) at += 4;
  if (flags & TRUN_FIRST_SAMPLE_FLAGS) return at + 4 <= trun.end ? view.getUint32(at) : null;
  if (flags & TRUN_SAMPLE_FLAGS) {
    if (flags & TRUN_SAMPLE_DURATION) at += 4;
    if (flags & TRUN_SAMPLE_SIZE) at += 4;
    return at + 4 <= trun.end ? view.getUint32(at) : null;
  }

  const tfhd = find(view, traf.start, traf.end, TFHD);
  if (!tfhd) return null;
  const defaults = view.getUint32(tfhd.start) & 0xffffff;
  if (!(defaults & TFHD_DEFAULT_FLAGS)) return null;
  at = tfhd.start + 8;
  if (defaults & TFHD_BASE_DATA_OFFSET) at += 8;
  if (defaults & TFHD_SAMPLE_DESCRIPTION) at += 4;
  if (defaults & TFHD_DEFAULT_DURATION) at += 4;
  if (defaults & TFHD_DEFAULT_SIZE) at += 4;
  return at + 4 <= tfhd.end ? view.getUint32(at) : null;
}

const MOOV = 0x6d6f6f76;
const TRAK = 0x7472616b;
const MDIA = 0x6d646961;
const MDHD = 0x6d646864;
const TFDT = 0x74666474;

/** The media core's timescale (Bullseye.Media.Domain.MediaTime.ClockRate), when a file does not say. */
const DEFAULT_TIMESCALE = 90_000;

function timescaleOf(view: DataView): number | null {
  const moov = find(view, 0, view.byteLength, MOOV);
  const trak = moov && find(view, moov.start, moov.end, TRAK);
  const mdia = trak && find(view, trak.start, trak.end, MDIA);
  const mdhd = mdia && find(view, mdia.start, mdia.end, MDHD);
  if (!mdhd) return null;
  // Version 1 has 64-bit creation and modification times before the timescale.
  const at = mdhd.start + (view.getUint8(mdhd.start) === 1 ? 20 : 12);
  return at + 4 <= mdhd.end ? view.getUint32(at) : null;
}

/**
 * Where each fragment of a recorded file starts, in seconds of the file's own time (its `tfdt`).
 * A file's fragments each start with a keyframe: the writer refuses any other start for a file
 * (src/Bullseye.Media.Mp4/FragmentedMp4Writer.cs), so these are places the player of
 * recordings may cut its buffer at. The timescale is read from the file's own init segment
 * when it has one. Empty when the bytes hold no fragment this reads.
 */
export function fragmentStarts(bytes: ArrayBuffer, timescale?: number): number[] {
  const starts: number[] = [];
  try {
    const view = new DataView(bytes);
    const scale = timescaleOf(view) ?? timescale ?? DEFAULT_TIMESCALE;
    let at = 0;
    while (at + 8 <= view.byteLength) {
      const size = view.getUint32(at);
      if (size < 8 || at + size > view.byteLength) break;
      if (view.getUint32(at + 4) === MOOF) {
        const traf = find(view, at + 8, at + size, TRAF);
        const tfdt = traf && find(view, traf.start, traf.end, TFDT);
        if (tfdt) {
          const time =
            view.getUint8(tfdt.start) === 1
              ? Number(view.getBigUint64(tfdt.start + 4))
              : view.getUint32(tfdt.start + 4);
          starts.push(time / scale);
        }
      }
      at += size;
    }
  } catch {
    // Read past the end: what was read so far stands.
  }
  return starts;
}

/** The timescale a file's init segment gives, or null. */
const TKHD = 0x746b6864;

/**
 * The tracks of an init segment, in order: each one's id (its `tkhd`, or its place counted from
 * one where it has none) and its timescale. A both-tracks recording (D19) has the video first and
 * its audio, whose timescale is the sample rate, after it. Empty when the bytes say nothing.
 */
export function fileTracks(bytes: ArrayBuffer): { id: number; timescale: number | null }[] {
  const tracks: { id: number; timescale: number | null }[] = [];
  try {
    const view = new DataView(bytes);
    const moov = find(view, 0, view.byteLength, MOOV);
    if (!moov) return tracks;
    let at = moov.start;
    while (at + 8 <= moov.end) {
      const size = view.getUint32(at);
      if (size < 8 || at + size > moov.end) break;
      if (view.getUint32(at + 4) === TRAK) {
        const tkhd = find(view, at + 8, at + size, TKHD);
        const idAt = tkhd && tkhd.start + (view.getUint8(tkhd.start) === 1 ? 20 : 12);
        const mdia = find(view, at + 8, at + size, MDIA);
        const mdhd = mdia && find(view, mdia.start, mdia.end, MDHD);
        const scaleAt = mdhd && mdhd.start + (view.getUint8(mdhd.start) === 1 ? 20 : 12);
        tracks.push({
          id:
            idAt !== null && idAt + 4 <= (tkhd?.end ?? 0)
              ? view.getUint32(idAt)
              : tracks.length + 1,
          timescale:
            scaleAt !== null && scaleAt + 4 <= (mdhd?.end ?? 0) ? view.getUint32(scaleAt) : null,
        });
      }
      at += size;
    }
  } catch {
    // Read past the end: the tracks read so far stand.
  }
  return tracks;
}

/** The track of a fragment's first `traf` (its `tfhd`), or null when it does not say. */
export function fragmentTrack(bytes: ArrayBuffer): number | null {
  try {
    const view = new DataView(bytes);
    const moof = find(view, 0, view.byteLength, MOOF);
    const traf = moof && find(view, moof.start, moof.end, TRAF);
    const tfhd = traf && find(view, traf.start, traf.end, TFHD);
    return tfhd && tfhd.start + 8 <= tfhd.end ? view.getUint32(tfhd.start + 4) : null;
  } catch {
    return null;
  }
}

export function fileTimescale(bytes: ArrayBuffer): number | null {
  try {
    return timescaleOf(new DataView(bytes));
  } catch {
    return null;
  }
}

/**
 * True when the message is a fragment whose first sample is a keyframe, false when it is one
 * whose first sample is not, null when it is no fragment (the init segment) or does not say.
 */
export function startsWithKeyframe(bytes: ArrayBuffer): boolean | null {
  try {
    const flags = firstSampleFlags(new DataView(bytes));
    return flags === null ? null : (flags & NON_SYNC) === 0;
  } catch {
    // A box that says it is longer than the message: read past the end.
    return null;
  }
}

const MDAT = 0x6d646174;

/**
 * Cuts a recorded file, as its bytes arrive, into the pieces a source buffer can take one at a
 * time: the init segment (everything before the first `moof`), then each `moof` with the boxes
 * up to and including its `mdat`. A recorded file's fragments each start with a keyframe, so
 * the player can append a long file a piece at a time and keep the source buffer short whatever
 * the bitrate. Bytes that do not complete a piece wait for the next push. The tail of a growing
 * file, fetched by range, starts at a `moof` and has no init segment.
 */
export class FragmentSplitter {
  private bytes = new Uint8Array(0);
  private length = 0;
  /** Where the piece being gathered starts, and where the next box to read starts. */
  private pieceStart = 0;
  private boxAt = 0;
  private sawMoof = false;

  push(chunk: Uint8Array): ArrayBuffer[] {
    if (this.length + chunk.length > this.bytes.length) {
      const grown = new Uint8Array(
        Math.max(this.length + chunk.length, this.bytes.length * 2, 64 * 1024),
      );
      grown.set(this.bytes.subarray(0, this.length));
      this.bytes = grown;
    }
    this.bytes.set(chunk, this.length);
    this.length += chunk.length;

    const pieces: ArrayBuffer[] = [];
    const view = new DataView(this.bytes.buffer, 0, this.length);
    while (this.boxAt + 8 <= this.length) {
      let size = view.getUint32(this.boxAt);
      const type = view.getUint32(this.boxAt + 4);
      if (size === 1) {
        if (this.boxAt + 16 > this.length) break;
        size = Number(view.getBigUint64(this.boxAt + 8));
      }
      // A size of zero (to the end of the file) or below a header is not something a recorder writes.
      if (size < 8) break;
      if (type === MOOF && !this.sawMoof && this.boxAt > this.pieceStart) {
        // The first moof ends the init segment.
        pieces.push(this.cut(this.boxAt));
      }
      if (this.boxAt + size > this.length) break;
      this.boxAt += size;
      if (type === MOOF) this.sawMoof = true;
      if (type === MDAT && this.sawMoof) pieces.push(this.cut(this.boxAt));
    }
    this.compact();
    return pieces;
  }

  private cut(end: number): ArrayBuffer {
    const piece = this.bytes.slice(this.pieceStart, end).buffer;
    this.pieceStart = end;
    return piece;
  }

  /** Drops what was handed out, so a long file is not held twice. */
  private compact(): void {
    if (this.pieceStart === 0) return;
    this.bytes.copyWithin(0, this.pieceStart, this.length);
    this.length -= this.pieceStart;
    this.boxAt -= this.pieceStart;
    this.pieceStart = 0;
  }
}
