import { useEffect, useId, useRef, type RefObject } from 'react';
import type { SegmentAudio } from '../api/types';
import type { RecordedSound } from '../screens/playback';
import { recordedFormatFor } from './recordedFormat';
import { useCameraAudio } from './useCameraAudio';
import { useTileAudio, type TileAudio } from './useTileAudio';
import { useVolume } from './volume';

/**
 * The sound of a player of recordings outside the one-camera view (the clip player of Search and
 * of a case), as Playback's bar has it (D6, D13, D19): muted until its speaker is pressed, one
 * player or tile at a time, the volume shared. A muted player fetches no audio; with the sound on
 * it asks for the footage's recorded audio (`view.audio`) in the one format of D19, and its video
 * is unmuted at the shared volume. Null `deviceId` (nothing to play) has no speaker.
 */
export function useRecordedSound({
  deviceId,
  heard,
  setSound,
  videoRef,
}: {
  deviceId: string | null;
  /** The sound of the footage at the picture: undefined until a listing says, null for none. */
  heard: SegmentAudio | null | undefined;
  setSound: ((sound: RecordedSound | null) => void) | undefined;
  videoRef: RefObject<HTMLVideoElement | null>;
}): { tileAudio: TileAudio; volume: number } {
  const camera = useCameraAudio(deviceId ?? '', deviceId !== null);
  const key = useId();
  // Before its first listing the player has no speaker yet.
  const tileAudio = useTileAudio(
    `${key}:clip`,
    heard === undefined ? null : camera.audio,
    heard ?? null,
  );
  const volume = useVolume();
  const soundOn = tileAudio.sound === 'on';
  const feedFailed = useRef(tileAudio.feedFailed);
  useEffect(() => {
    feedFailed.current = tileAudio.feedFailed;
  }, [tileAudio.feedFailed]);
  const format =
    soundOn && heard && camera.audio
      ? recordedFormatFor([{ audio: heard }], camera.audio.transcodeTarget)
      : null;
  const audio = format?.audio ?? null;
  const mime = format?.mime ?? null;
  useEffect(() => {
    setSound?.(
      audio === null || mime === null
        ? null
        : {
            audio,
            mime,
            onFailed: (failure) => {
              feedFailed.current(failure);
            },
          },
    );
  }, [setSound, audio, mime]);
  useEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    video.muted = !soundOn;
    video.volume = volume;
  });
  return { tileAudio, volume };
}
