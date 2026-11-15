import { useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { ApiClient } from '../api/client';
import type { ZonePoint } from '../api/types';

/*
 * The cameras' privacy masks for a picture shown where the camera's device is not at
 * hand (a clip player, a hover preview): read from the camera's own masks route, which answers
 * anyone who may watch it live or recorded, kept a short while, and read again after a save of
 * zones. A screen that has the device passes its `privacyMasks` instead.
 */

/** A camera's masks, each a polygon of fractions of the picture. */
export type PrivacyMasks = readonly (readonly ZonePoint[])[];

/** How long a read of the masks is used before it is read again. */
const KEEP_MS = 30_000;

interface Read {
  at: number;
  masks: Promise<PrivacyMasks>;
}

const reads = new WeakMap<ApiClient, Map<string, Read>>();

function readMasks(
  api: ApiClient,
  cameraId: string,
  now: number,
  fresh = false,
): Promise<PrivacyMasks> {
  let byCamera = reads.get(api);
  if (byCamera === undefined) {
    byCamera = new Map();
    reads.set(api, byCamera);
  }
  const kept = byCamera.get(cameraId);
  if (!fresh && kept !== undefined && now - kept.at < KEEP_MS) return kept.masks;
  let asked: Promise<ZonePoint[][]>;
  try {
    asked = api.getPrivacyMasks(cameraId);
  } catch (error) {
    asked = Promise.reject(error instanceof Error ? error : new Error(String(error)));
  }
  const camera = byCamera;
  const masks = asked.catch((error: unknown) => {
    // Unread (gone, refused, the box away): no masks are known, so the picture stays black; read
    // again next time.
    camera.delete(cameraId);
    throw error;
  });
  camera.set(cameraId, { at: now, masks });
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
 * The camera's privacy masks; null while they are not known (not read yet, or the read failed),
 * when the picture is covered whole (`PrivacyMaskLayer`), so that no frame is ever shown before
 * its masks.
 */
export function usePrivacyMasks(cameraId: string | null | undefined): PrivacyMasks | null {
  const api = useApi();
  const [masks, setMasks] = useState<{ cameraId: string; masks: PrivacyMasks } | null>(null);
  useEffect(() => {
    if (cameraId == null) return undefined;
    let live = true;
    const read = (fresh = false) => {
      readMasks(api, cameraId, Date.now(), fresh).then(
        (found) => {
          if (!live) return;
          // The same masks keep their object, so an open player does not draw them again.
          setMasks((last) =>
            last !== null &&
            last.cameraId === cameraId &&
            JSON.stringify(last.masks) === JSON.stringify(found)
              ? last
              : { cameraId, masks: found },
          );
        },
        () => {
          // Not known: the picture stays as it is, covered if it was never read.
        },
      );
    };
    read();
    // A mask drawn elsewhere (another tab, another user) reaches an open player within the keep time.
    const timer = setInterval(() => {
      read(true);
    }, KEEP_MS);
    const stop = onPrivacyMasksChanged(read);
    return () => {
      live = false;
      clearInterval(timer);
      stop();
    };
  }, [api, cameraId]);
  if (cameraId == null) return [];
  return masks !== null && masks.cameraId === cameraId ? masks.masks : null;
}
