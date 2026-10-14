import type { MediaSourceClass } from './mse';

/** What of MediaSource (or ManagedMediaSource) this app uses to ask about a type. */
export interface MediaSourceLike {
  isTypeSupported(type: string): boolean;
}

/** A codec string as the server sends it: letters, digits and dots, nothing that could end the quoted value. */
const CODEC = /^[A-Za-z0-9.]+$/;

export function mimeType(codec: string): string {
  return `video/mp4; codecs="${codec}"`;
}

/** The name people know a codec by, for messages. */
export function codecName(codec: string): string {
  if (codec.startsWith('avc1') || codec.startsWith('avc3')) return 'H.264';
  if (codec.startsWith('hvc1') || codec.startsWith('hev1')) return 'H.265';
  return codec;
}

/**
 * The browser's media source class: `MediaSource`, or `ManagedMediaSource` where only that
 * exists (an iPhone). Null where there is neither, and then no tile can play.
 */
export function mediaSourceClass(): MediaSourceClass | null {
  const scope = globalThis as { MediaSource?: unknown; ManagedMediaSource?: unknown };
  return (scope.MediaSource ?? scope.ManagedMediaSource ?? null) as MediaSourceClass | null;
}

/**
 * Whether this browser, on this machine, can decode the codec. The browser decides (H.265
 * depends on the hardware); nothing here guesses from the name.
 */
export function canPlay(
  codec: string,
  source: MediaSourceLike | null = mediaSourceClass(),
): boolean {
  return source !== null && CODEC.test(codec) && source.isTypeSupported(mimeType(codec));
}
