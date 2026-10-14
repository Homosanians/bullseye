import type { Drop, StreamRole } from '../api/types';

/** Why footage was not stored, as the end of "Footage was lost: …". */
export function dropCauseWords(cause: string): string {
  switch (cause) {
    case 'writerBehind':
      return 'the disk was too slow';
    case 'storageFailure':
      return 'writing to the disk failed';
    case 'groupRefused':
      return 'the recorder could not read what the camera sent';
    case 'groupOversize':
      return 'the camera sent more between two keyframes than the recorder keeps';
    case 'loneKeyframe':
      return 'a picture came that the recorder could not place in time';
    default:
      return 'the recorder could not store it';
  }
}

export const QUALITY_WORDS: Record<StreamRole, string> = { sub: 'standard', main: 'high' };

/** The causes of the drops that overlap a stretch, each once, in words. */
export function causesIn(drops: readonly Drop[], fromMs: number, toMs: number): string[] {
  const words = drops
    .filter((drop) => Date.parse(drop.start) < toMs && Date.parse(drop.end) > fromMs)
    .map((drop) => dropCauseWords(drop.cause));
  return [...new Set(words)];
}

/** "The disk was too slow" for a sentence that starts with it. */
export function capitalised(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}
