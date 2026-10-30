/*
 * Which audio this browser can play, and so which codec to ask the box for.
 *
 * A codec comes in three spellings here:
 * - a camera's, as `StreamAudio.codec` carries it: 'PCMA', 'PCMU', 'AAC', 'OPUS', 'G726' or
 *   'unsupported:<x>';
 * - MSE's, as the box's `transcodeTarget`, a segment's `SegmentAudio.codec` and the socket's
 *   `audio-init` give it: 'alaw', 'ulaw', 'mp4a.40.2', 'opus';
 * - the box's query names: 'pass' or 'opus' for `liveAudioUrl` (the box transcodes only to Opus
 *   and refuses the rest), and a recorded view's format, which names a camera's own AAC 'aac'.
 *
 * The browser decides what plays: Chrome plays AAC and Opus and not G.711; an iPhone plays AAC
 * and G.711 and not Opus (the spike, Task 1). G.726 plays nowhere. A camera's AAC plays as it
 * came, with no transcode.
 */
import { mediaSourceClass } from '../video/codecs';

/** A codec string MSE accepts: letters, digits and dots, nothing that could end the quoted value. */
const CODEC = /^[A-Za-z0-9.]+$/;

/** A camera's codec name in MSE's spelling. G.726 and the unsupported ones have none. */
const CAMERA_TO_MSE: Record<string, string> = {
  PCMA: 'alaw',
  PCMU: 'ulaw',
  AAC: 'mp4a.40.2',
  OPUS: 'opus',
  FLAC: 'flac',
};

/** MSE's spelling in the box's query names: Opus, the one transcode, and AAC, a recorded view's name for a camera's own. */
const MSE_TO_QUERY: Record<string, string> = {
  'mp4a.40.2': 'aac',
  opus: 'opus',
};

/** A codec in MSE's spelling, from either a camera's or MSE's own; null for one MSE has no name for. */
export function mseCodec(codec: string): string | null {
  const named = CAMERA_TO_MSE[codec.toUpperCase()];
  if (named) return named;
  if (codec.startsWith('unsupported:') || !CODEC.test(codec)) return null;
  const lower = codec.toLowerCase();
  return Object.values(CAMERA_TO_MSE).includes(lower) || lower.startsWith('mp4a.') ? lower : null;
}

/** The MSE type of an audio-only fragmented MP4 in this codec (MSE's spelling). */
export function audioMime(mse: string): string {
  return `audio/mp4; codecs="${mse}"`;
}

/** A codec in MSE's spelling in the box's query names: 'opus', and 'aac' for 'mp4a.40.2'; null for any other. */
export function queryCodec(mse: string): string | null {
  return MSE_TO_QUERY[mse.toLowerCase()] ?? null;
}

/** Whether this browser plays a type: MediaSource's own answer, or ManagedMediaSource's on an iPhone. */
export function browserPlays(mime: string): boolean {
  const source = mediaSourceClass();
  return source !== null && source.isTypeSupported(mime);
}

/** Whether `support` says the codec (either spelling) plays. */
export function plays(codec: string, support: (mime: string) => boolean = browserPlays): boolean {
  const mse = mseCodec(codec);
  return mse !== null && support(audioMime(mse));
}

/**
 * The codec to ask the box for: 'pass' when this browser plays the camera's codec, else the box's
 * transcodeTarget (as a query name: 'opus') if it plays that, else null.
 */
export function audioCodecFor(
  cameraCodec: string,
  transcodeTarget: string | null,
  support: (mime: string) => boolean = browserPlays,
): string | null {
  if (plays(cameraCodec, support)) return 'pass';
  if (transcodeTarget === null || !plays(transcodeTarget, support)) return null;
  return queryCodec(transcodeTarget);
}
