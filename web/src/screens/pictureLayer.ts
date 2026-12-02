/*
 * A picture over a tile that is replaced only by a picture that is ready. An
 * <img> whose address is swapped in place paints its own background until the new
 * picture has arrived and been decoded, and a phone takes long enough at it to be seen. So the
 * next picture is loaded and decoded off the screen, and only then drawn over the last one on a
 * canvas, in one step: the canvas is never cleared between two pictures, and it is shown only once
 * it holds one. The grid's scrub preview and the keyframes of 32× and above use it
 * (`HeldPicture`), as the recorded picture holds its last frame across a change of source
 * (`usePictureHold`).
 *
 * A picture is an address (a still, loaded and decoded here) or a keyframe this browser decoded
 * already (`DecodedPicture`, trick play), which is drawn as it is and stays its owner's to close.
 */
import type { DecodedPicture } from '../video/keyframeDecoder';

/** What a layer shows: a still's address, or a decoded keyframe. */
export type PictureSource = string | DecodedPicture;

/** The name of a picture: its address, or its key. */
export const pictureKey = (src: PictureSource): string => (typeof src === 'string' ? src : src.key);

/** A picture ready to be drawn: decoded, with its size. */
export interface ReadyPicture {
  image: CanvasImageSource;
  width: number;
  height: number;
  /** Lets go of what the picture holds, once drawn or dropped. */
  release?: () => void;
}

export interface PictureLayerOptions {
  /** Loads and decodes a still's address; rejects when it cannot be shown. */
  decode: (src: string) => Promise<ReadyPicture>;
  /** Draws a picture over the last one; false when it could not be drawn. */
  paint: (picture: ReadyPicture) => boolean;
  /** The picture on screen now (its address and what was drawn), or null once there is none. */
  onShown: (src: string | null, picture?: ReadyPicture) => void;
}

/**
 * The pictures asked to be shown, in order: a picture is drawn once it is ready, unless a newer
 * one was drawn first (it is late); one that fails to load, decode or draw leaves the last on
 * screen. Asked to show none, the layer is empty and every picture still on its way is late.
 */
export class PictureLayer {
  private asked = 0;
  private drawn = 0;
  private shown: string | null = null;

  constructor(private readonly options: PictureLayerOptions) {}

  /** The picture on screen now, or null. */
  get current(): string | null {
    return this.shown;
  }

  show(source: PictureSource | null): void {
    const order = (this.asked += 1);
    const src = source === null ? null : pictureKey(source);
    if (source === null || src === null) {
      this.drawn = order;
      if (this.shown === null) return;
      this.shown = null;
      this.options.onShown(null);
      return;
    }
    if (src === this.shown) {
      // On screen already: nothing older that is still on its way may replace it.
      this.drawn = order;
      return;
    }
    const ready: Promise<ReadyPicture> =
      typeof source === 'string'
        ? this.options.decode(source)
        : // Decoded already, and its owner's: drawn as it is, never let go of here.
          Promise.resolve({ image: source.image, width: source.width, height: source.height });
    ready.then(
      (picture) => {
        try {
          if (order <= this.drawn || !this.options.paint(picture)) return;
          this.drawn = order;
          this.shown = src;
          this.options.onShown(src, picture);
        } finally {
          picture.release?.();
        }
      },
      () => undefined,
    );
  }

  /** Nothing more is shown: what is on its way is dropped. */
  stop(): void {
    this.drawn = this.asked = Number.MAX_SAFE_INTEGER;
  }
}

/** The browser's load and decode of an image address, off the screen. */
export async function decodePicture(src: string): Promise<ReadyPicture> {
  const image = new Image();
  image.decoding = 'async';
  image.src = src;
  // A browser decodes it here; jsdom has no decode, and there the image is taken as it is.
  if (typeof image.decode === 'function') await image.decode();
  return { image, width: image.naturalWidth, height: image.naturalHeight };
}

/**
 * Draws a picture over the canvas's last one, sized to the picture (no larger than the canvas is
 * shown, in device pixels). Setting a canvas's size clears it, so the size is set and the picture
 * drawn in the same task: no blank is ever painted between the two.
 */
export function paintPicture(canvas: HTMLCanvasElement | null, picture: ReadyPicture): boolean {
  if (!canvas) return false;
  let context: CanvasRenderingContext2D | null = null;
  try {
    context = canvas.getContext('2d');
  } catch {
    return false;
  }
  if (!context) return false;
  const width = Math.max(1, picture.width);
  const height = Math.max(1, picture.height);
  // A canvas not shown yet (the first picture) has no box of its own: it fills its parent's.
  const boxWidth = canvas.clientWidth || canvas.parentElement?.clientWidth || 0;
  const boxHeight = canvas.clientHeight || canvas.parentElement?.clientHeight || 0;
  let scale = 1;
  if (boxWidth > 0 && boxHeight > 0) {
    const ratio = window.devicePixelRatio || 1;
    scale = Math.min(1, (boxWidth * ratio) / width, (boxHeight * ratio) / height);
  }
  const w = Math.max(1, Math.round(width * scale));
  const h = Math.max(1, Math.round(height * scale));
  if (canvas.width !== w) canvas.width = w;
  if (canvas.height !== h) canvas.height = h;
  try {
    context.drawImage(picture.image, 0, 0, w, h);
  } catch {
    return false;
  }
  return true;
}
