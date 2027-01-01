import { useEffect, useState } from 'react';
import type { ApiClient } from '../api/client';
import { useApi } from '../api/context';
import type { Device } from '../api/types';
import type { ScreenProps } from './areas';
import { describeError } from './errors';
import { LoadFailure } from '../components/LoadFailure';
import { navigate } from '../navigation';
import { lastCamera } from './lastCamera';
import { atIn, liveHref, openedIn } from './liveAddress';
import styles from './screens.module.css';

const HOUR = 3_600_000;
const MINUTE = 60_000;

/**
 * Where playback opens for a camera that was not given a moment: an hour ago, or at the newest
 * recording if the camera has nothing in that hour.
 */
export async function defaultMoment(
  api: ApiClient,
  deviceId: string,
  now: number,
): Promise<number> {
  const anHourAgo = now - HOUR;
  try {
    const coverage = await api.getCoverage(deviceId, {
      from: new Date(anHourAgo).toISOString(),
      to: new Date(now).toISOString(),
    });
    if (coverage.streams.some((stream) => stream.ranges.length > 0)) return anHourAgo;
    const extent = await api.getFootageExtent(deviceId);
    const ends = extent.streams.map((stream) => ({
      start: Date.parse(stream.start),
      end: Date.parse(stream.end),
    }));
    const newest = ends.reduce<{ start: number; end: number } | null>(
      (best, candidate) => (best === null || candidate.end > best.end ? candidate : best),
      null,
    );
    if (newest === null || !Number.isFinite(newest.end)) return anHourAgo;
    return Math.max(newest.start, newest.end - MINUTE);
  } catch {
    // The index cannot be read: the view says what it finds at that hour.
    return anHourAgo;
  }
}

/**
 * Where the grid in Playback opens when it was not given a moment: an hour ago if any camera has
 * footage in that hour, else the newest recording of any camera.
 */
export async function defaultGridMoment(
  api: ApiClient,
  devices: readonly Device[],
  now: number,
): Promise<number> {
  const anHourAgo = now - HOUR;
  const moments = await Promise.all(devices.map((device) => defaultMoment(api, device.id, now)));
  if (moments.length === 0 || moments.includes(anHourAgo)) return anHourAgo;
  return Math.max(...moments);
}

/**
 * The camera the Recordings item opens: the one asked for, or the one last watched if it is
 * still on the box. Null when there is none: the item then opens the grid in Playback.
 */
export function cameraToOpen(
  devices: readonly Device[],
  asked: string | null,
  last: string | null,
): string | null {
  if (asked !== null) return asked;
  return devices.find((device) => device.id === last)?.id ?? null;
}

/**
 * The old Recordings address, `#/timeline[/<camera>[?at=<ms>]]`: the one-camera view in
 * Playback replaced the page. This only sends the address on, keeping the camera and the time;
 * without a camera, the one last watched, and when no camera was watched (or it is gone), the
 * grid in Playback (`#/live?at=<ms>`); with no camera at all, the grid. The address is replaced,
 * not added to, so that Back does not come to this screen again.
 */
export function Recordings({ path }: ScreenProps) {
  const api = useApi();
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    const go = (hash: string) => {
      if (current) navigate(hash, { replace: true });
    };
    (async () => {
      const asked = openedIn(path);
      const given = atIn(path);
      if (asked !== null && given !== null) {
        go(liveHref(asked, given));
        return;
      }
      const devices = asked === null ? await api.listDevices() : [];
      const deviceId = cameraToOpen(devices, asked, lastCamera());
      if (deviceId === null) {
        go(
          devices.length === 0
            ? liveHref()
            : liveHref(undefined, given ?? (await defaultGridMoment(api, devices, Date.now()))),
        );
        return;
      }
      go(liveHref(deviceId, given ?? (await defaultMoment(api, deviceId, Date.now()))));
    })().catch((error: unknown) => {
      if (current) setFailure({ error });
    });
    return () => {
      current = false;
    };
  }, [api, path, attempt]);

  return failure === null ? (
    // Nothing while the camera is looked up (README rule 24): the page opens when it is known.
    <div className={styles.page} aria-busy="true" />
  ) : (
    <div className={styles.page}>
      <LoadFailure
        error={failure.error}
        onRetry={() => {
          setFailure(null);
          setAttempt((count) => count + 1);
        }}
      >
        <p role="alert" className={`${styles.message} ${styles.messageError}`}>
          The recordings could not be opened. {describeError(failure.error).title}.
        </p>
      </LoadFailure>
    </div>
  );
}
