import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';

/** The camera names by id, asked for once `enabled`. */
export function useCameraNames(enabled: boolean): ReadonlyMap<string, string> {
  const api = useApi();
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    api.listDevices().then(
      (devices) => {
        if (alive) setNames(new Map(devices.map((device) => [device.id, device.name])));
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, enabled]);
  return names;
}
