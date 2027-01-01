import { useContext, useEffect, useState } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { DeliverySettings } from '../api/types';

/** The reading in flight: a page of cards that open together asks once. */
const reading = new WeakMap<ApiClient, Promise<DeliverySettings>>();

function readBy(api: ApiClient): Promise<DeliverySettings> {
  const asked = reading.get(api);
  if (asked !== undefined) return asked;
  const read = api.getDelivery().finally(() => reading.delete(api));
  reading.set(api, read);
  return read;
}

/** My channels for each level and every channel the box has, once read; null before or without a box. */
export function useMyDelivery(enabled: boolean): DeliverySettings | null {
  return useDeliveryRead(enabled).settings;
}

/** The same, with whether it was read or refused: `settings` null once `read` is not known. */
export function useDeliveryRead(enabled: boolean): {
  settings: DeliverySettings | null;
  read: boolean;
} {
  const api = useContext(ApiContext);
  const [delivery, setDelivery] = useState<{ settings: DeliverySettings | null; read: boolean }>({
    settings: null,
    read: false,
  });
  useEffect(() => {
    if (!enabled || api === null) return;
    let current = true;
    readBy(api).then(
      (settings) => {
        if (current) setDelivery({ settings, read: true });
      },
      () => {
        if (current) setDelivery({ settings: null, read: true });
      },
    );
    return () => {
      current = false;
    };
  }, [api, enabled]);
  return delivery;
}
