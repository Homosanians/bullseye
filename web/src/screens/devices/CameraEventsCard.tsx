import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { CameraEventPath } from '../../api/types';
import { Status } from '../../components/Status';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { formatDateTime } from '../../time/boxTime';
import timeStyles from '../settings/time.module.css';

/**
 * How events reach the box, in words (the box says which path it uses and how it is going).
 * A camera the box has not looked at yet is checking, never "sends no events".
 */
export function eventPathText(path: CameraEventPath): string {
  if (path.path === null || path.state === 'checking') return 'Checking for events…';
  if (path.path === 'none') return 'This camera sends no events';
  if (path.state === 'subscribing' || path.state === 'failing') return 'Reconnecting…';
  return path.path === 'pullpoint' ? 'Receiving by PullPoint' : 'Receiving by notification';
}

/**
 * "Events" in the camera's panel Overview: how the camera's events reach the box, when the last
 * one came, and the reason when there is one (such as a camera that needs the box reachable).
 */
export function CameraEventsCard({ cameraId }: { cameraId: string }) {
  const api = useApi();
  const [path, setPath] = useState<CameraEventPath | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);

  useEffect(() => {
    let live = true;
    api.getCameraEventPath(cameraId).then(
      (answer) => {
        if (live) {
          setPath(answer);
          setLoadFailed(false);
        }
      },
      () => {
        if (live) setLoadFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, cameraId]);

  if (path === null) {
    return (
      <section aria-label="Events" className={timeStyles.clockCard}>
        <Status>{loadFailed ? 'How this camera sends events could not be read.' : ''}</Status>
      </section>
    );
  }

  const words = eventPathText(path);
  const items: KeyValueItem[] = [
    { key: 'path', label: 'Events', value: words },
    {
      key: 'last',
      label: 'Last event',
      value: path.lastEventAt ? formatDateTime(path.lastEventAt, { seconds: true }) : 'None yet',
    },
  ];
  return (
    <section aria-label="Events" className={timeStyles.clockCard}>
      <KeyValueList items={items} />
      {path.reason !== null && path.reason !== words && <p>{path.reason}</p>}
    </section>
  );
}
