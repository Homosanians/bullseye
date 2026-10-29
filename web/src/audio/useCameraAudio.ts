import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { CameraAudio } from '../api/types';

/**
 * A camera's audio as the box knows it (`GET devices/{id}/audio`), for its speaker; null while it
 * is asked, when it cannot be had, or when `enabled` is false: a camera whose sound is not known
 * has no speaker. `reload` asks again (an audio socket said the stream carries no sound: the box
 * may now say the camera has no input, and the speaker goes).
 */
export function useCameraAudio(
  deviceId: string,
  enabled: boolean,
): { audio: CameraAudio | null; reload: () => void } {
  const api = useApi();
  const [asked, setAsked] = useState(0);
  const [held, setHeld] = useState<{ deviceId: string; audio: CameraAudio } | null>(null);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    api.getCameraAudio(deviceId).then(
      (audio) => {
        if (live) setHeld({ deviceId, audio });
      },
      () => {
        // Not known: no speaker, as for a camera without sound.
        if (live) setHeld(null);
      },
    );
    return () => {
      live = false;
    };
  }, [api, deviceId, enabled, asked]);
  const reload = useCallback(() => {
    setAsked((count) => count + 1);
  }, []);
  // Another camera's answer, or one kept from before it was disabled, is not this one's.
  const audio = enabled && held?.deviceId === deviceId ? held.audio : null;
  return { audio, reload };
}
