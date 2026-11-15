import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { ApiClient } from '../api/client';
import type { ZonePoint } from '../api/types';

/*
 * The cameras' privacy masks for a picture shown where the camera's device is not at
 * hand (a clip player, a hover preview): read with the device list, kept a short while, and read
 * again after a save of zones. A screen that has the device passes its `privacyMasks` instead.
 */

/** A camera's masks, each a polygon of fractions of the picture. */
export type PrivacyMasks = readonly (readonly ZonePoint[])[];

/** How long a read of the masks is used before it is read again. */
const KEEP_MS = 30_000;

interface Read {
  at: number;
  masks: Promise<ReadonlyMap<string, PrivacyMasks>>;
}

const reads = new WeakMap<ApiClient, Read>();

function readMasks(api: ApiClient, now: number): Promise<ReadonlyMap<string, PrivacyMasks>> {
  const kept = reads.get(api);
  if (kept !== undefined && now - kept.at < KEEP_MS) return kept.masks;
  let listed: Promise<Awaited<ReturnType<ApiClient['listDevices']>>>;
  try {
    listed = api.listDevices();
  } catch (error) {
    listed = Promise.reject(error instanceof Error ? error : new Error(String(error)));
  }
  const masks = listed.then(
    (devices) => new Map(devices.map((device) => [device.id, device.privacyMasks ?? []] as const)),
    // Unread: no masks are known, so every picture that needs them stays black; read again next time.
    (error: unknown) => {
      reads.delete(api);
      throw error;
    },
  );
  reads.set(api, { at: now, masks });
  return masks;
}

/** Forgets the masks read, so the next picture reads them again: after a save of a camera's zones. */
export function forgetPrivacyMasks(api: ApiClient): void {
  reads.delete(api);
  for (const listener of [...changed]) listener();
}

const changed = new Set<() => void>();

/**
 * Calls `listener` after a save of zones, when a camera's privacy masks may have changed: a screen
 * that holds the device list reads it again, so a mask just drawn is shown at once. Returns the
 * unsubscribe.
 */
export function onPrivacyMasksChanged(listener: () => void): () => void {
  changed.add(listener);
  return () => {
    changed.delete(listener);
  };
}

/**
 * The camera's privacy masks; null while they are not known yet, when the picture is covered whole
 * (`PrivacyMaskLayer`), so that no frame is ever shown before its masks.
 */
export function usePrivacyMasks(cameraId: string | null | undefined): PrivacyMasks | null {
  const api = useApi();
  const [masks, setMasks] = useState<{ cameraId: string; masks: PrivacyMasks } | null>(null);
  useEffect(() => {
    if (cameraId == null) return undefined;
    let live = true;
    readMasks(api, Date.now()).then(
      (all) => {
        if (live) setMasks({ cameraId, masks: all.get(cameraId) ?? [] });
      },
      () => {
        // Not known: the picture stays covered.
      },
    );
    return () => {
      live = false;
    };
  }, [api, cameraId]);
  if (cameraId == null) return [];
  return masks !== null && masks.cameraId === cameraId ? masks.masks : null;
}
