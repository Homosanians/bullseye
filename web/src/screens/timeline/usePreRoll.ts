import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { EVENT_LEAD_IN_MS } from '../../events/playFrom';

/**
 * The camera's effective `events.pre_roll` in milliseconds: what plays before an event, read once
 * per camera from its settings (the global value or the camera's own). Until it is known, or when
 * it cannot be read (a user who may not read settings), the built-in lead-in.
 */
export function usePreRoll(deviceId: string, enabled: boolean): number {
  const api = useApi();
  const [known, setKnown] = useState<{ deviceId: string; ms: number } | null>(null);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    api.getCameraSettings(deviceId).then(
      (settings) => {
        const value = settings.values.find((one) => one.path === 'events.pre_roll')?.value;
        if (live && typeof value === 'number' && Number.isFinite(value) && value >= 0) {
          setKnown({ deviceId, ms: value * 1000 });
        }
      },
      // Not readable: the built-in lead-in stays.
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, deviceId, enabled]);
  return known?.deviceId === deviceId ? known.ms : EVENT_LEAD_IN_MS;
}
