/*
 * A tile's sound (D13): every tile starts muted, one tile at a time is unmuted (unmuting one mutes
 * the one that was playing), and nothing remembers it across reloads: the state lives in this
 * module only.
 */
import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import type { CameraAudio, SegmentAudio } from '../api/types';
import { audioCodecFor } from './audioSupport';
import type { AudioFailure } from './liveAudio';
import { recordedFormatFor } from './recordedFormat';

export type TileSound = 'none' | 'muted' | 'on' | 'unavailable';

export const NO_AUDIO_RECORDED = 'No audio recorded';
export const UNAVAILABLE_IN_BROWSER = 'Sound unavailable in this browser';
export const FELL_BEHIND = "Sound stopped: the camera's audio fell behind";

export interface TileAudio {
  sound: TileSound;
  reason: string | null;
  toggle: () => void;
  /**
   * What to ask the box for while the sound is on: the live socket's `codec` ('pass', 'aac',
   * 'opus' or 'flac') or the recording view's `audio` ('pass' or 'aac@16000/1'); null otherwise.
   */
  codec: string | null;
  /** The tile's feed gave up: 'behind' and 'unsupported' make the sound unavailable, 'socket' mutes it. */
  feedFailed: (failure: AudioFailure) => void;
}

/**
 * The one unmuted tile, if any, and the camera it was unmuted on: a tile that shows another camera
 * under the same id is muted (its sound was that camera's).
 */
interface Unmuted {
  tileId: string;
  deviceId: string;
}
let unmuted: Unmuted | null = null;
const listeners = new Set<() => void>();

function setUnmuted(next: Unmuted | null) {
  if (unmuted === next) return;
  unmuted = next;
  for (const listener of listeners) listener();
}

/** Mutes the tile if it is the unmuted one, whatever camera it was on. */
function release(tileId: string) {
  if (unmuted?.tileId === tileId) setUnmuted(null);
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

const unmutedTile = () => unmuted;

/** What can be heard on this tile before anyone presses anything. */
function availability(
  audio: CameraAudio | null,
  recorded: SegmentAudio | null | undefined,
  support: ((mime: string) => boolean) | undefined,
):
  { sound: 'none' } | { sound: 'unavailable'; reason: string } | { sound: 'muted'; codec: string } {
  if (audio === null || !audio.hasInput) return { sound: 'none' };
  if (recorded !== undefined) {
    if (recorded === null || recorded.expired) {
      return { sound: 'unavailable', reason: NO_AUDIO_RECORDED };
    }
    const format = recordedFormatFor([{ audio: recorded }], audio.transcodeTarget, support);
    return format === null
      ? { sound: 'unavailable', reason: UNAVAILABLE_IN_BROWSER }
      : { sound: 'muted', codec: format.audio };
  }
  const stream = audio.streams.find((candidate) => candidate.state === 'on');
  if (!stream) return { sound: 'none' };
  const codec =
    stream.codec === null ? null : audioCodecFor(stream.codec, audio.transcodeTarget, support);
  return codec === null
    ? { sound: 'unavailable', reason: UNAVAILABLE_IN_BROWSER }
    : { sound: 'muted', codec };
}

/**
 * The sound of one tile. `audio` is the camera's (`GET devices/{id}/audio`); `recorded`, given for
 * playback, is the audio of the segment under the playhead (null: none was recorded). Live uses
 * the first stream whose audio is on. A camera without an audio input has no sound at all.
 *
 * `tileId` must be unique across every view mounted at once (the Live grid, the one-camera view,
 * Playback): two hooks with one id share one turn, and the first to unmount mutes the other.
 */
export function useTileAudio(
  tileId: string,
  audio: CameraAudio | null,
  recorded?: SegmentAudio | null,
  support?: (mime: string) => boolean,
): TileAudio {
  const current = useSyncExternalStore(subscribe, unmutedTile, unmutedTile);
  // A failure belongs to the tile and the camera it showed; another camera starts clean.
  const key = `${tileId} ${audio?.deviceId ?? ''}`;
  const [failed, setFailed] = useState<{ key: string; reason: AudioFailure } | null>(null);
  const failure = failed?.key === key ? failed.reason : null;
  const base = availability(audio, recorded, support);
  const playable = base.sound === 'muted';
  const deviceId = audio?.deviceId ?? '';
  const on = current?.tileId === tileId && current.deviceId === deviceId;
  const staleTurn = current?.tileId === tileId && current.deviceId !== deviceId;

  // A tile that goes away, can no longer play, or now shows another camera gives up its turn.
  useEffect(() => {
    if (!playable || staleTurn) release(tileId);
  }, [playable, staleTurn, tileId]);
  useEffect(
    () => () => {
      release(tileId);
    },
    [tileId],
  );

  const toggle = useCallback(() => {
    if (!playable) return;
    const mine = unmuted?.tileId === tileId && unmuted.deviceId === deviceId;
    setUnmuted(mine ? null : { tileId, deviceId });
  }, [playable, tileId, deviceId]);

  const feedFailed = useCallback(
    (reason: AudioFailure) => {
      release(tileId);
      if (reason !== 'socket') setFailed({ key, reason });
    },
    [tileId, key],
  );

  if (base.sound === 'none')
    return { sound: 'none', reason: null, toggle, codec: null, feedFailed };
  if (base.sound === 'unavailable') {
    return { sound: 'unavailable', reason: base.reason, toggle, codec: null, feedFailed };
  }
  if (failure !== null) {
    return {
      sound: 'unavailable',
      reason: failure === 'behind' ? FELL_BEHIND : UNAVAILABLE_IN_BROWSER,
      toggle,
      codec: null,
      feedFailed,
    };
  }
  return { sound: on ? 'on' : 'muted', reason: null, toggle, codec: base.codec, feedFailed };
}
