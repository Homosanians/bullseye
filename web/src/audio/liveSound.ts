import type { CameraAudio, StreamRole } from '../api/types';
import { mseCodec } from './audioSupport';

/**
 * What a live tile's audio socket is opened on, once the tile's sound is on with `codec` (the
 * hook's query name: 'pass', 'aac', 'opus' or 'flac'): the stream whose audio is on, which need
 * not be the stream whose picture shows (a grid tile plays sub, the camera's sound is on main),
 * and the codec the socket will send in MSE's spelling (`LiveAudio.expectedCodec`): the camera's
 * own for 'pass', else the box's transcode target. Null where there is none.
 */
export function liveSoundOf(
  audio: CameraAudio,
  codec: string,
): { role: StreamRole; expectedCodec: string } | null {
  const stream = audio.streams.find((candidate) => candidate.state === 'on');
  if (!stream || stream.codec === null) return null;
  const expected =
    codec === 'pass'
      ? mseCodec(stream.codec)
      : audio.transcodeTarget === null
        ? null
        : mseCodec(audio.transcodeTarget);
  return expected === null ? null : { role: stream.role, expectedCodec: expected };
}
