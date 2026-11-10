/*
 * The box's keyframe answer (`GET devices/{id}/footage/keyframes?at=…`, Bullseye.Contracts'
 * KeyframeWire): the recording's own keyframes and decoder configuration, for this browser to
 * decode (trick play: the scrub preview and 32× to 128×). `BKF1`, then records, each a type
 * byte, a four-byte length and its payload; numbers are big-endian, times Unix milliseconds.
 */

/** The decoder configuration of the keyframes after it, as WebCodecs takes it. */
export interface KeyframeConfig {
  codec: string;
  codedWidth: number;
  codedHeight: number;
  /** The avcC or hvcC record: the samples' NAL units have four-byte lengths. */
  description: Uint8Array;
}

/** Why a moment has no keyframe (`KeyframeMiss`). */
export type KeyframeMissReason = 'no-recording' | 'not-yet' | 'too-large' | 'unreadable';

export type KeyframeRecord =
  | {
      kind: 'keyframe';
      askedMs: number;
      keyframeMs: number;
      /** Where the next keyframe starts: up to there this one is the picture. */
      nextMs: number;
      config: KeyframeConfig;
      sample: Uint8Array;
    }
  /** A moment whose keyframe the same answer sent before. */
  | { kind: 'same'; askedMs: number; keyframeMs: number; nextMs: number }
  | { kind: 'none'; askedMs: number; reason: KeyframeMissReason }
  /** The answer's end; `cut` when it stopped at its byte limit before its last moment. */
  | { kind: 'end'; cut: boolean };

const MAGIC = [0x42, 0x4b, 0x46, 0x31];
const CONFIG = 1;
const KEYFRAME = 2;
const SAME = 3;
const NONE = 4;
const END = 5;

/** The least payload of each fixed record: the three times of a keyframe or a repeat, a miss's moment and reason, the end's byte. */
const FIXED: Record<number, number> = { [KEYFRAME]: 24, [SAME]: 24, [NONE]: 9, [END]: 1 };

const MISSES: Record<number, KeyframeMissReason> = {
  1: 'no-recording',
  2: 'not-yet',
  3: 'too-large',
  4: 'unreadable',
};

/** The media type of the answer. */
export const KEYFRAME_CONTENT_TYPE = 'application/vnd.bullseye.keyframes';
/** The most moments one request may ask for (the box's `KeyframeWire.MaxMoments`). */
export const KEYFRAME_MAX_MOMENTS = 16;

const int64 = (view: DataView, at: number): number => Number(view.getBigInt64(at));

/**
 * The records of a whole answer, in order; a keyframe carries the config sent before it. Throws
 * on bytes that are not an answer (no magic, a record past the end, a keyframe before a config).
 */
export function parseKeyframeAnswer(bytes: Uint8Array): KeyframeRecord[] {
  if (bytes.length < 4 || MAGIC.some((byte, i) => bytes[i] !== byte)) {
    throw new Error('Not a keyframe answer.');
  }
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const records: KeyframeRecord[] = [];
  let config: KeyframeConfig | null = null;
  let at = 4;
  let ended = false;
  while (at < bytes.length) {
    if (at + 5 > bytes.length) throw new Error('A keyframe record is cut short.');
    const type = view.getUint8(at);
    const length = view.getUint32(at + 1);
    const start = at + 5;
    const end = start + length;
    if (end > bytes.length) throw new Error('A keyframe record is cut short.');
    const payload = bytes.subarray(start, end);
    if (type in FIXED && length < (FIXED[type] ?? 0))
      throw new Error('A keyframe record is too short.');
    if (type === CONFIG && length < 1 + (payload[0] ?? 0) + 4) {
      throw new Error('A keyframe configuration is too short.');
    }
    if (ended) throw new Error('A keyframe answer goes on past its end.');
    switch (type) {
      case CONFIG: {
        const nameLength = payload[0] ?? 0;
        const codec = String.fromCharCode(...payload.subarray(1, 1 + nameLength));
        const sizes = new DataView(bytes.buffer, bytes.byteOffset + start + 1 + nameLength, 4);
        config = {
          codec,
          codedWidth: sizes.getUint16(0),
          codedHeight: sizes.getUint16(2),
          description: payload.slice(1 + nameLength + 4),
        };
        break;
      }
      case KEYFRAME:
        if (config === null) throw new Error('A keyframe came before its configuration.');
        records.push({
          kind: 'keyframe',
          askedMs: int64(view, start),
          keyframeMs: int64(view, start + 8),
          nextMs: int64(view, start + 16),
          config,
          sample: payload.slice(24),
        });
        break;
      case SAME:
        records.push({
          kind: 'same',
          askedMs: int64(view, start),
          keyframeMs: int64(view, start + 8),
          nextMs: int64(view, start + 16),
        });
        break;
      case NONE:
        records.push({
          kind: 'none',
          askedMs: int64(view, start),
          reason: MISSES[payload[8] ?? 0] ?? 'unreadable',
        });
        break;
      case END:
        ended = true;
        records.push({ kind: 'end', cut: payload[0] === 1 });
        break;
      default:
        // A record of a later box: passed over.
        break;
    }
    at = end;
  }
  // An answer cut off on its way (a connection that broke) has no end: none of it is trusted.
  if (!ended) throw new Error('A keyframe answer is cut short.');
  return records;
}
