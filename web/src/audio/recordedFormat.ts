import type { SegmentAudio } from '../api/types';
import { audioMime, browserPlays, mseCodec, plays, queryCodec } from './audioSupport';

/** The first audio of a run that can still be heard: present and not expired. */
export function firstHeard(
  segments: readonly { audio: SegmentAudio | null }[],
): SegmentAudio | null {
  return segments.find((segment) => segment.audio && !segment.audio.expired)?.audio ?? null;
}

/**
 * D19: the one delivered format of an unmuted playback run, from its first segment with audio that
 * has not expired: its own codec when the browser plays it, else the transcode target, at that rate
 * and channel count ('aac@16000/1', 'alaw@8000/1'); null when the run has no audio or nothing
 * plays.
 *
 * Always a format, never 'pass': a run with sound has one SourceBuffer for both tracks, and every
 * segment must bring an audio track to it. The format view passes a segment's own audio through
 * byte for byte and gives a segment without audio, or whose audio expired, a silent track; 'pass'
 * serves such a segment video-only, which Chrome refuses ("Initialization segment misses expected
 * aac track") and the player reports as a video it could not decode.
 *
 * `audio` is the recording view's `audio=` value; `mime` is the audio's MSE type
 * (`audio/mp4; codecs="…"`), whose codec a both-tracks SourceBuffer names beside the video's.
 */
export function recordedFormatFor(
  segments: readonly { audio: SegmentAudio | null }[],
  transcodeTarget: string | null,
  support: (mime: string) => boolean = browserPlays,
): { audio: string; mime: string } | null {
  const heard = firstHeard(segments);
  if (heard === null) return null;
  const own = mseCodec(heard.codec);
  if (own !== null && plays(own, support)) {
    return {
      audio: `${queryCodec(own) ?? own}@${String(heard.sampleRate)}/${String(heard.channels)}`,
      mime: audioMime(own),
    };
  }
  if (transcodeTarget === null) return null;
  const target = mseCodec(transcodeTarget);
  const name = target === null ? null : queryCodec(target);
  if (target === null || name === null || !plays(target, support)) return null;
  return {
    audio: `${name}@${String(heard.sampleRate)}/${String(heard.channels)}`,
    mime: audioMime(target),
  };
}
