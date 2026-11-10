import type { StreamRole } from '../api/types';
import type { KeyframeAnswer, KeyframePictures, KeyframeResult } from './keyframeSource';
import { KeyframeSource } from './keyframeSource';
import type { KeyframeConfig } from './keyframeWire';

/*
 * Stand-ins for trick play's keyframes in tests: answers laid out as the box sends them, a decoder
 * pool that decodes nothing, and a source that answers what a test says.
 */

export type FakeRecord =
  | { keyframe: [askedMs: number, keyframeMs: number, nextMs: number]; codec?: string }
  | { same: [askedMs: number, keyframeMs: number, nextMs: number] }
  | { none: number; reason: 1 | 2 | 3 | 4 }
  | { end: boolean };

const u32 = (value: number) => [
  (value >>> 24) & 255,
  (value >>> 16) & 255,
  (value >>> 8) & 255,
  value & 255,
];

function i64(value: number): number[] {
  const view = new DataView(new ArrayBuffer(8));
  view.setBigInt64(0, BigInt(value));
  return [...new Uint8Array(view.buffer)];
}

const record = (type: number, payload: number[]) => [type, ...u32(payload.length), ...payload];

/** An answer of the box: a config before each keyframe whose codec differs from the last. */
export function keyframeAnswer(records: FakeRecord[]): Uint8Array {
  const bytes = [0x42, 0x4b, 0x46, 0x31];
  let codec: string | null = null;
  for (const each of records) {
    if ('keyframe' in each) {
      const wanted = each.codec ?? 'avc1.64001F';
      if (wanted !== codec) {
        codec = wanted;
        bytes.push(
          ...record(1, [
            wanted.length,
            ...Array.from({ length: wanted.length }, (_, i) => wanted.charCodeAt(i)),
            2,
            128,
            1,
            104,
            1,
          ]),
        );
      }
      const [asked, keyframe, next] = each.keyframe;
      bytes.push(...record(2, [...i64(asked), ...i64(keyframe), ...i64(next), 0, 0, 0, 1, 0x65]));
    } else if ('same' in each) {
      const [asked, keyframe, next] = each.same;
      bytes.push(...record(3, [...i64(asked), ...i64(keyframe), ...i64(next)]));
    } else if ('none' in each) {
      bytes.push(...record(4, [...i64(each.none), each.reason]));
    } else {
      bytes.push(...record(5, [each.end ? 1 : 0]));
    }
  }
  return new Uint8Array(bytes);
}

export const answerOf = (bytes: Uint8Array, status = 200): KeyframeAnswer => ({
  status,
  arrayBuffer: () => Promise.resolve(bytes.slice().buffer),
});

/** A pool that decodes nothing: each picture is a closable stand-in; `unsupported` codecs say no. */
export class FakePictures implements KeyframePictures {
  decoded: KeyframeConfig[] = [];
  closed = 0;
  failing = false;

  constructor(private readonly unsupported: readonly string[] = []) {}

  supported(config: KeyframeConfig): Promise<boolean> {
    return Promise.resolve(!this.unsupported.includes(config.codec));
  }

  decode(config: KeyframeConfig): ReturnType<KeyframePictures['decode']> {
    if (this.failing) return Promise.reject(new Error('broken'));
    this.decoded.push(config);
    const image = {
      close: () => {
        this.closed += 1;
      },
    } as unknown as ImageBitmap;
    return Promise.resolve({ image, width: 640, height: 360 });
  }

  close(): void {
    // Nothing is held.
  }
}

/** A source whose answers a test gives: `answer(deviceId, atMs)` for each load. */
export class FakeKeyframeSource extends KeyframeSource {
  readonly asked: {
    deviceId: string;
    stream: StreamRole;
    atMs: number;
    ahead: readonly number[];
    signal: AbortSignal;
  }[] = [];
  private readonly answers: ((result: KeyframeResult) => void)[] = [];
  readonly refused = new Set<string>();

  constructor() {
    super({
      fetch: () => Promise.reject(new Error('no box')),
      address: () => '',
      pictures: new FakePictures(),
    });
  }

  override unsupported(deviceId: string): boolean {
    return this.refused.has(deviceId);
  }

  override load(
    deviceId: string,
    stream: StreamRole,
    atMs: number,
    signal: AbortSignal,
    ahead: readonly number[] = [],
  ): Promise<KeyframeResult> {
    this.asked.push({ deviceId, stream, atMs, ahead, signal });
    return new Promise((resolve) => {
      this.answers.push(resolve);
    });
  }

  /** Answers the `n`th load. */
  answer(n: number, result: KeyframeResult): void {
    this.answers[n]?.(result);
  }

  /** A decoded picture of a keyframe, closable, counted when closed. */
  static picture(key: string, closed: string[] = []): KeyframeResult {
    return {
      kind: 'picture',
      picture: {
        key,
        image: {} as CanvasImageSource,
        width: 640,
        height: 360,
        close: () => closed.push(key),
      },
      keyframeAt: 0,
      nextAt: 1,
    };
  }
}
