import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { Device } from '../../api/types';
import type { ScreenProps } from '../areas';
import { EventsBrowser } from './EventsBrowser';
import styles from './events.module.css';

/**
 * The devices the user sees: the cameras' names and the conditions' cameras; null until they are
 * read (none when they cannot be).
 */
export function useDevices(): Device[] | null {
  const api = useApi();
  const [devices, setDevices] = useState<Device[] | null>(null);
  useEffect(() => {
    let live = true;
    api.listDevices().then(
      (list) => {
        if (live) setDevices(list);
      },
      () => {
        if (live) setDevices([]);
      },
    );
    return () => {
      live = false;
    };
  }, [api]);
  return devices;
}

/**
 * `#/events`, second in the navigation (the events page plan, E-R1): Search and the feed as one
 * page. The filters and the selected one's editor on the left, the results in the middle and the
 * selected result playing on the right (`EventsBrowser`). The administrator's Rules are a section
 * of a public filter's editor; the old Rules tab's addresses open the rule's filter.
 */
export function Events({ path }: ScreenProps) {
  const devices = useDevices();
  return (
    <section aria-label="Events" className={styles.eventsPage}>
      <div className={styles.eventsPanel}>
        <EventsBrowser path={path} devices={devices} />
      </div>
    </section>
  );
}
