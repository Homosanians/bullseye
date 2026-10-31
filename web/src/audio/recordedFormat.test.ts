import { expect, test } from 'vitest';
import type { SegmentAudio } from '../api/types';
import { audioMime } from './audioSupport';
import { recordedFormatFor } from './recordedFormat';

const chrome = (mime: string) => ['mp4a.40.2', 'opus', 'flac'].map(audioMime).includes(mime);

const aac: SegmentAudio = { codec: 'mp4a.40.2', sampleRate: 16_000, channels: 1, expired: false };
const alaw: SegmentAudio = { codec: 'alaw', sampleRate: 8000, channels: 1, expired: false };

test('a run the browser plays is asked for in its own format, never as pass', () => {
  // pass would serve a segment without audio video-only, which a both-tracks buffer refuses.
  expect(recordedFormatFor([{ audio: null }, { audio: aac }], null, chrome)).toEqual({
    audio: 'aac@16000/1',
    mime: 'audio/mp4; codecs="mp4a.40.2"',
  });
  const iphone = (mime: string) => ['mp4a.40.2', 'alaw', 'ulaw'].map(audioMime).includes(mime);
  expect(recordedFormatFor([{ audio: alaw }], null, iphone)).toEqual({
    audio: 'alaw@8000/1',
    mime: 'audio/mp4; codecs="alaw"',
  });
});

test('the format comes from the first segment with audio that has not expired', () => {
  const segments = [
    { audio: null },
    { audio: { ...aac, expired: true } },
    { audio: alaw },
    { audio: aac },
  ];
  expect(recordedFormatFor(segments, 'mp4a.40.2', chrome)).toEqual({
    audio: 'aac@8000/1',
    mime: 'audio/mp4; codecs="mp4a.40.2"',
  });
});

test('a run without audio, or with nothing that plays, has no format', () => {
  expect(
    recordedFormatFor([{ audio: null }, { audio: { ...aac, expired: true } }], 'opus', chrome),
  ).toBeNull();
  expect(recordedFormatFor([{ audio: alaw }], null, chrome)).toBeNull();
  expect(recordedFormatFor([{ audio: alaw }], 'opus', () => false)).toBeNull();
});
