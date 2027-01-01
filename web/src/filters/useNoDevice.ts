import type { FilterSubscription } from '../api/types';
import { useMyDevices } from '../push/myDevices';
import { channelsOf, NEW_NOTIFY, notifyDraftOf } from './notifyDraft';
import { useDeliveryRead } from './useDelivery';

/**
 * Whether these subscriptions of mine go by push while no device of mine is set up, so that
 * `NoDeviceHint` is due. `known` is false only while it is being read; what could not be read is
 * known to have nothing to say. My channels are asked only once there is no device.
 */
export function useNoDevice(
  subscriptions: readonly FilterSubscription[],
  {
    orNew = false,
  }: {
    /** With none of them on, whether one turned on here would go by push. */
    orNew?: boolean;
  } = {},
): { known: boolean; noDevice: boolean } {
  const { devices, failure } = useMyDevices();
  const none = devices?.length === 0;
  const delivery = useDeliveryRead(none);
  const settings = delivery.settings;
  const byPush =
    settings !== null &&
    (subscriptions.length === 0
      ? orNew && channelsOf(NEW_NOTIFY, 'normal', settings).includes('push')
      : subscriptions.some((one) =>
          channelsOf(notifyDraftOf(one), one.urgency, settings).includes('push'),
        ));
  return {
    known: failure !== null || (devices !== null && (!none || delivery.read)),
    noDevice: none && byPush,
  };
}
