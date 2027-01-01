import { useEffect, useState } from 'react';
import type { DeliverySettings, NoticeLevel } from '../api/types';
import { useMyDevices } from '../push/myDevices';
import { reachOf, type NotifyDraft } from './notifyDraft';
import { useDeliveryRead } from './useDelivery';

/** Notices that come, or would: how I am told of a filter, and the filter's urgency. */
export interface Going {
  draft: NotifyDraft;
  urgency: NoticeLevel;
}

/** What `NoDeviceHint` says: no device of mine gets push, and what reaches me all the same. */
export interface DeviceLack {
  /** The channels that do reach me; empty where a notice would reach me by nothing. */
  reaching: readonly string[];
  /** Said while I looked and no longer so: its room is kept, so that nothing under it jumps. */
  over: boolean;
}

/**
 * Whether these notices of mine go by push while no device of mine is set up, so that `NoDeviceHint`
 * is due. `known` is false only while it is being read; what could not be read is known to have
 * nothing to say. While it is due my devices are read again, as one may be set up elsewhere.
 */
export function useNoDevice(
  goings: readonly Going[],
  {
    always = false,
  }: {
    /** Reads my channels for the caller too, not only once there is no device. */
    always?: boolean;
  } = {},
): {
  known: boolean;
  lack: DeviceLack | null;
  none: boolean;
  /** My devices could not be read: whether push reaches me is not known. */
  refused: boolean;
  delivery: DeliverySettings | null;
  deliveryRead: boolean;
} {
  const { devices, failure, watchNone } = useMyDevices();
  const none = devices?.length === 0;
  const refused = devices === null && failure !== null;
  const [said, setSaid] = useState(false);
  const { settings, read } = useDeliveryRead(always || none || said);
  const byPush =
    settings === null
      ? []
      : goings
          .map(({ draft, urgency }) => reachOf(draft, urgency, settings, none))
          .filter(({ on }) => on.includes('push'));
  const due = none && byPush.length > 0;
  // What I change myself takes the line away with its room; what changed elsewhere leaves the room.
  const keeps = due || (said && byPush.length > 0);
  if (said !== keeps) setSaid(keeps);

  // A refusal (a laptop awake before its network) is asked again too: the next good answer decides.
  const watches = keeps && (none || refused);
  useEffect(() => (watches ? watchNone() : undefined), [watches, watchNone]);

  const others = byPush.map(({ reaching }) => reaching.filter((one) => one !== 'push'));
  return {
    known: failure !== null || (devices !== null && (!none || read)),
    lack: keeps
      ? {
          reaching: others.some((one) => one.length === 0) ? [] : [...new Set(others.flat())],
          over: !due,
        }
      : null,
    none,
    refused,
    delivery: settings,
    deliveryRead: read,
  };
}
