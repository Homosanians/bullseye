import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { CameraEventPath } from '../../api/types';
import { Skeleton } from '../../components/Skeleton';
import { Status } from '../../components/Status';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { formatDateTime } from '../../time/boxTime';
import timeStyles from '../settings/time.module.css';

/**
 * How events reach the box, in words (the box says which path it uses and how it is going).
 * A camera the box has not looked at yet is still being checked, never "sends no events" (owner,
 * 2026-10-31): `null`, a wait, which the card shows as a skeleton, never in words (README rule 24).
 */
export function eventPathText(path: CameraEventPath): string | null {
  if (path.state === 'blocked') return "Can't check for events";
  if (path.path === null || path.state === 'checking') return null;
  if (path.path === 'none') return 'This camera sends no events';
  if (path.state === 'subscribing' || path.state === 'failing') return 'Reconnecting…';
  return path.path === 'pullpoint' ? 'Receiving by PullPoint' : 'Receiving by notification';
}

/**
 * A path still being found is read again this often, as often as the Devices screen reads its
 * list (`DEVICES_REFRESH_MS`, the "Live updates" rule of patterns/devices.md).
 */
export const EVENTS_RECHECK_MS = 10_000;

/** Receiving, confirmed without events, or not checkable by the box: nothing more to wait for. */
const isSettled = (path: CameraEventPath) =>
  path.state === 'receiving' || path.state === 'none' || path.state === 'blocked';

/**
 * "Events" in the camera's panel Overview: how the camera's events reach the box, when the last
 * one came, and the reason when there is one (such as a camera that needs the box reachable).
 * While the box is still checking or subscribing it reads the path again, and stops once settled.
 */
export function CameraEventsCard({
  cameraId,
  refreshMs = EVENTS_RECHECK_MS,
}: {
  cameraId: string;
  refreshMs?: number;
}) {
  const api = useApi();
  const [path, setPath] = useState<CameraEventPath | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);

  useEffect(() => {
    let live = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const again = () => {
      timer = setTimeout(() => {
        // While the tab is hidden nothing is read; the next turn looks again.
        if (document.visibilityState === 'hidden') again();
        else read();
      }, refreshMs);
    };
    const read = () => {
      api.getCameraEventPath(cameraId).then(
        (answer) => {
          if (!live) return;
          setPath(answer);
          setLoadFailed(false);
          if (!isSettled(answer)) again();
        },
        () => {
          if (live) setLoadFailed(true);
        },
      );
    };
    read();
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [api, cameraId, refreshMs]);

  if (path === null && loadFailed) {
    return (
      <section aria-label="Events" className={timeStyles.clockCard}>
        <Status>How this camera sends events could not be read.</Status>
      </section>
    );
  }

  // Not read yet, or the box still checking the camera: a wait, its skeleton (README rule 24).
  const words = path === null ? null : eventPathText(path);
  const bone = <Skeleton width="9em" />;
  const items: KeyValueItem[] = [
    { key: 'path', label: 'Events', value: words ?? bone },
    {
      key: 'last',
      label: 'Last event',
      value:
        path === null
          ? bone
          : path.lastEventAt
            ? formatDateTime(path.lastEventAt, { seconds: true })
            : 'None yet',
    },
  ];
  return (
    <section
      aria-label="Events"
      aria-busy={words === null || undefined}
      className={timeStyles.clockCard}
    >
      <KeyValueList items={items} />
      {path !== null && path.reason !== null && path.reason !== words && <p>{path.reason}</p>}
    </section>
  );
}
