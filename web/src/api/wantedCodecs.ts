/**
 * The wanted camera settings: the codec names `camera.prefer.video_codecs` and
 * `camera.prefer.audio_codecs` take, in the server's spelling (`WantedCodecs` in
 * `src/Bullseye.Control.Domain/Settings/WantedCodecs.cs`), their words on screen, and the pick
 * the server makes for a stream: the first listed codec the stream offers.
 */

export const VIDEO_CODEC_PATH = 'camera.prefer.video_codecs';
export const AUDIO_CODEC_PATH = 'camera.prefer.audio_codecs';

export const VIDEO_CODECS = [
  { value: 'H265', label: 'H.265' },
  { value: 'H264', label: 'H.264' },
  { value: 'MJPEG', label: 'MJPEG' },
] as const;

/** The box knows G.711 as one codec: it does not tell µ-law from A-law. */
export const AUDIO_CODECS = [
  { value: 'AAC', label: 'AAC' },
  { value: 'G711', label: 'G.711' },
  { value: 'G726', label: 'G.726' },
] as const;

const LABELS = new Map<string, string>(
  [...VIDEO_CODECS, ...AUDIO_CODECS].map((codec) => [codec.value, codec.label]),
);

/** A codec in words: "H.265", "G.711"; a name the box does not know as it is. */
export const codecLabel = (codec: string): string => LABELS.get(codec.toUpperCase()) ?? codec;

/** The server's check of a wanted list: known names, each once; empty is allowed. */
export function codecListProblem(
  value: unknown,
  known: readonly { value: string }[],
): string | null {
  const names = known.map((codec) => codec.value);
  return Array.isArray(value) &&
    value.every((one) => typeof one === 'string' && names.includes(one)) &&
    new Set(value).size === value.length
    ? null
    : `Must be a list of ${names.join(', ')}, each once.`;
}

export type WantedPick =
  | { outcome: 'unused' }
  | { outcome: 'none' }
  | { outcome: 'holds'; codec: string }
  | { outcome: 'change'; codec: string };

/** The first of `wanted` that `offered` holds, and whether the stream holds it already. */
export function pickWanted(
  wanted: readonly string[],
  offered: readonly string[],
  current: string | null | undefined,
): WantedPick {
  if (wanted.length === 0) return { outcome: 'unused' };
  const on = new Set(offered.map((codec) => codec.toUpperCase()));
  const codec = wanted.find((one) => on.has(one.toUpperCase()));
  if (codec === undefined) return { outcome: 'none' };
  return current?.toUpperCase() === codec.toUpperCase()
    ? { outcome: 'holds', codec }
    : { outcome: 'change', codec };
}

/** The line a stream shows under its encoder: what the wanted list comes to for it. */
export function wantedLine(pick: WantedPick): string {
  switch (pick.outcome) {
    case 'unused':
      return 'Leaves the camera as it is';
    case 'none':
      return 'This camera offers none of these';
    case 'holds':
      return `Applied: ${codecLabel(pick.codec)}`;
    case 'change':
      return `${codecLabel(pick.codec)} wanted; Refresh sets it`;
  }
}
