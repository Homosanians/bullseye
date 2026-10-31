/*
 * An audio codec, rate and bitrate in words, for every screen that names them: the camera's audio
 * card, the encoder card and the stats overlay. One wording, the fuller one. (The picture's codecs
 * are `video/codecs.ts`.)
 */
import { mseCodec } from './audioSupport';

const dash = '–';

/**
 * An audio codec in words, from any of its spellings: the camera's ('PCMA' is 'G.711 A-law'), the
 * encoder's ('G711' is 'G.711', which says no law), MSE's ('alaw'), a view's query name ('aac'), or
 * a segment's ('G726-32' is 'G.726 32 kbit/s'). 'unsupported:<x>' is <x> in words: the screens say
 * elsewhere that it is not recorded.
 */
export function audioCodecWords(codec: string): string {
  if (codec.startsWith('unsupported:')) return audioCodecWords(codec.slice('unsupported:'.length));
  const g726 = /^G726(?:-(\d+))?$/i.exec(codec);
  if (g726) return g726[1] === undefined ? 'G.726' : `G.726 ${g726[1]} kbit/s`;
  if (codec.toUpperCase() === 'G711') return 'G.711';
  switch (mseCodec(codec)) {
    case 'alaw':
      return 'G.711 A-law';
    case 'ulaw':
      return 'G.711 µ-law';
    case 'opus':
      return 'Opus';
    case 'flac':
      return 'FLAC';
    case null:
      return codec;
    default:
      return 'AAC';
  }
}

/** A rate in hertz in words: '16 kHz' from 16000, '44.1 kHz' from 44100. */
export function kilohertz(rate: number): string {
  return `${String(Math.round(rate / 100) / 10)} kHz`;
}

/** A bitrate in kbit/s in words: '64 kbit/s', or a dash when it is not known. */
export function kilobitsPerSecond(value: number | null): string {
  return `${value === null ? dash : String(Math.round(value))} kbit/s`;
}
