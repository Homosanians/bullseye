import type { KeyframeConfig } from './keyframeWire';

/*
 * The browser's decoder for trick play's keyframes (WebCodecs `VideoDecoder`, the hardware's where
 * there is one). Each keyframe is decoded on its own (every one is a key chunk) and comes out as an
 * ImageBitmap; the VideoFrame is closed at once, so the decoder's few frames are never held by a
 * picture on screen (a phone has few, and the live tiles use them too). The decoders are few and
 * shared: one per configuration, at most `MAX_DECODERS` (`PHONE_DECODERS` on a touch screen), the
 * least recently used one configured anew for another camera.
 */

/** The most decoders kept on a computer. */
export const MAX_DECODERS = 4;
/** The most decoders kept on a touch screen. */
export const PHONE_DECODERS = 2;
/** A decoder unused this long is closed: a phone's few hardware decoders go back to the live tiles. */
export const DECODER_IDLE_MS = 5000;
/** The longest side of a decoded picture: no bigger than a screen shows (a 4K frame is 33 MB). */
export const MAX_PICTURE_SIDE = 1920;

/** A decoded keyframe, drawn by `HeldPicture`; its owner closes it once it is not shown. */
export interface DecodedPicture {
  /** Names the picture (its camera and keyframe), as an address names a still. */
  key: string;
  image: CanvasImageSource;
  width: number;
  height: number;
  close: () => void;
}

/** What the pool needs of a `VideoDecoder`. */
export interface DecoderLike {
  readonly state: string;
  configure(config: VideoDecoderConfig): void;
  decode(chunk: EncodedVideoChunk): void;
  flush(): Promise<void>;
  close(): void;
}

/** What the pool needs of a `VideoFrame`. */
export interface FrameLike {
  readonly displayWidth: number;
  readonly displayHeight: number;
  close(): void;
}

export interface KeyframeDecodersOptions {
  /** Makes a decoder that calls `output` with each frame and `error` when it fails. */
  make?: (output: (frame: FrameLike) => void, error: (error: unknown) => void) => DecoderLike;
  /** Whether this browser decodes a configuration. */
  isSupported?: (config: VideoDecoderConfig) => Promise<boolean>;
  /** A frame as a picture of its own, so that the frame can be closed. */
  toImage?: (
    frame: FrameLike,
    size: { width: number; height: number },
  ) => Promise<CanvasImageSource & { close?: () => void }>;
  /** A chunk of a keyframe's bytes. */
  chunk?: (data: Uint8Array, timestamp: number) => EncodedVideoChunk;
  max?: number;
  /** The longest side a picture is made at; the screen's, at most `MAX_PICTURE_SIDE`, unless said. */
  maxSide?: number;
  setTimer?: (work: () => void, ms: number) => unknown;
  clearTimer?: (timer: unknown) => void;
}

interface Slot {
  key: string;
  decoder: DecoderLike;
  /** The decodes of this decoder, one after another. */
  queue: Promise<unknown>;
  /** The frame the running decode is waiting for. */
  frame: FrameLike | null;
  used: number;
  dead: boolean;
  /** Closes the decoder once it has been idle `DECODER_IDLE_MS`. */
  idle: unknown;
}

/** Whether this browser has what trick play's keyframes need. */
export function canDecodeKeyframes(): boolean {
  return (
    typeof VideoDecoder !== 'undefined' &&
    typeof EncodedVideoChunk !== 'undefined' &&
    typeof createImageBitmap !== 'undefined'
  );
}

const keyOf = (config: KeyframeConfig): string =>
  `${config.codec}/${Array.from(config.description, (byte) => byte.toString(16).padStart(2, '0')).join('')}`;

const decoderConfig = (config: KeyframeConfig): VideoDecoderConfig => ({
  codec: config.codec,
  codedWidth: config.codedWidth,
  codedHeight: config.codedHeight,
  description: config.description,
  optimizeForLatency: true,
});

/** The longest side a screen shows, in device pixels, at most `MAX_PICTURE_SIDE`. */
function screenSide(): number {
  if (typeof window === 'undefined' || typeof window.screen === 'undefined')
    return MAX_PICTURE_SIDE;
  const side = Math.max(window.screen.width, window.screen.height) * (window.devicePixelRatio || 1);
  return side > 0 ? Math.min(MAX_PICTURE_SIDE, Math.ceil(side)) : MAX_PICTURE_SIDE;
}

/** The size a frame is made a picture at: its own, or smaller to fit `maxSide`, keeping its shape. */
export function pictureSize(
  width: number,
  height: number,
  maxSide: number,
): { width: number; height: number } {
  const scale = Math.min(1, maxSide / Math.max(width, height, 1));
  return {
    width: Math.max(1, Math.round(width * scale)),
    height: Math.max(1, Math.round(height * scale)),
  };
}

const touchScreen = (): boolean =>
  typeof window !== 'undefined' &&
  typeof window.matchMedia === 'function' &&
  window.matchMedia('(pointer: coarse)').matches;

export class KeyframeDecoders {
  private readonly slots: Slot[] = [];
  private readonly support = new Map<string, Promise<boolean>>();
  private readonly max: number;
  private clock = 0;
  private stamp = 0;

  constructor(private readonly options: KeyframeDecodersOptions = {}) {
    this.max = options.max ?? (touchScreen() ? PHONE_DECODERS : MAX_DECODERS);
  }

  /** Whether this browser decodes a configuration (asked once per configuration). */
  supported(config: KeyframeConfig): Promise<boolean> {
    const key = keyOf(config);
    let known = this.support.get(key);
    if (!known) {
      const ask =
        this.options.isSupported ??
        ((wanted: VideoDecoderConfig) =>
          VideoDecoder.isConfigSupported(wanted).then((answer) => answer.supported === true));
      known = ask(decoderConfig(config)).catch(() => false);
      this.support.set(key, known);
    }
    return known;
  }

  /** The keyframe as a picture; rejects when the decoder fails or gives no frame. */
  decode(
    config: KeyframeConfig,
    sample: Uint8Array,
  ): Promise<{ image: CanvasImageSource & { close?: () => void }; width: number; height: number }> {
    let slot: Slot;
    try {
      slot = this.slotFor(config);
    } catch (error) {
      // A configuration the decoder refused at once: its decoder is closed already.
      return Promise.reject(error instanceof Error ? error : new Error('The decoder refused it.'));
    }
    const run = slot.queue.then(async () => {
      if (slot.dead) throw new Error('The decoder failed.');
      this.stamp += 1;
      const chunk =
        this.options.chunk?.(sample, this.stamp) ??
        new EncodedVideoChunk({ type: 'key', timestamp: this.stamp, data: sample });
      slot.decoder.decode(chunk);
      await slot.decoder.flush();
      const frame = slot.frame;
      slot.frame = null;
      if (frame === null) throw new Error('The decoder gave no picture.');
      const size = pictureSize(
        frame.displayWidth,
        frame.displayHeight,
        this.options.maxSide ?? screenSide(),
      );
      try {
        const toImage =
          this.options.toImage ??
          ((each: FrameLike, wanted: { width: number; height: number }) =>
            createImageBitmap(each as VideoFrame, {
              resizeWidth: wanted.width,
              resizeHeight: wanted.height,
              resizeQuality: 'medium',
            }));
        const image = await toImage(frame, size);
        return { image, width: size.width, height: size.height };
      } finally {
        // The decoder's frame goes back to it at once: the picture is a copy.
        frame.close();
      }
    });
    slot.queue = run.catch(() => undefined);
    // Idle from the end of its last decode: closed after a while, made again when next needed.
    void slot.queue.then(() => {
      this.idleLater(slot);
    });
    return run;
  }

  /** Every decoder goes. */
  close(): void {
    for (const slot of this.slots.splice(0)) this.retire(slot);
  }

  /** Closes a decoder no decode has used for `DECODER_IDLE_MS`. */
  private idleLater(slot: Slot): void {
    const set = this.options.setTimer ?? ((work, ms) => setTimeout(work, ms));
    const clear =
      this.options.clearTimer ??
      ((timer) => {
        clearTimeout(timer as ReturnType<typeof setTimeout>);
      });
    if (slot.idle !== null) clear(slot.idle);
    const used = slot.used;
    slot.idle = set(() => {
      slot.idle = null;
      if (slot.used === used && this.slots.includes(slot)) this.drop(slot);
    }, DECODER_IDLE_MS);
  }

  private slotFor(config: KeyframeConfig): Slot {
    const key = keyOf(config);
    this.clock += 1;
    const found = this.slots.find((slot) => slot.key === key && !slot.dead);
    if (found) {
      found.used = this.clock;
      return found;
    }
    for (const slot of this.slots.filter((each) => each.dead)) this.drop(slot);
    if (this.slots.length >= this.max) {
      // The least recently used decoder is configured anew, after the decodes it runs: no
      // decoder is closed and made again for every camera (a phone has few, the live tiles too).
      const oldest = this.slots.reduce((a, b) => (a.used <= b.used ? a : b));
      oldest.key = key;
      oldest.used = this.clock;
      oldest.queue = oldest.queue.then(() => {
        if (oldest.dead) return;
        try {
          oldest.decoder.configure(decoderConfig(config));
        } catch {
          // Refused: the decoder holds the old configuration under the new key, so it is let go of,
          // and the next keyframe of that camera gets a decoder of its own.
          oldest.dead = true;
          const at = this.slots.indexOf(oldest);
          if (at >= 0) this.slots.splice(at, 1);
          this.retire(oldest);
        }
      });
      return oldest;
    }
    const slot: Slot = {
      key,
      decoder: null as unknown as DecoderLike,
      queue: Promise.resolve(),
      frame: null,
      used: this.clock,
      dead: false,
      idle: null,
    };
    const output = (frame: FrameLike) => {
      // Only the newest frame is wanted; one more is let go of at once.
      slot.frame?.close();
      slot.frame = frame;
    };
    const failed = () => {
      slot.dead = true;
    };
    slot.decoder =
      this.options.make?.(output, failed) ?? new VideoDecoder({ output, error: failed });
    // Kept before it is configured: a configuration refused at once still closes the decoder.
    this.slots.push(slot);
    try {
      slot.decoder.configure(decoderConfig(config));
    } catch (error) {
      this.slots.splice(this.slots.indexOf(slot), 1);
      this.retire(slot);
      throw error;
    }
    return slot;
  }

  private drop(slot: Slot): void {
    const at = this.slots.indexOf(slot);
    if (at >= 0) this.slots.splice(at, 1);
    void slot.queue.then(() => {
      this.retire(slot);
    });
  }

  private retire(slot: Slot): void {
    slot.dead = true;
    if (slot.idle !== null) {
      (
        this.options.clearTimer ??
        ((timer) => {
          clearTimeout(timer as ReturnType<typeof setTimeout>);
        })
      )(slot.idle);
      slot.idle = null;
    }
    slot.frame?.close();
    slot.frame = null;
    if (slot.decoder.state !== 'closed') {
      try {
        slot.decoder.close();
      } catch {
        // Closed already by its own error.
      }
    }
  }
}
