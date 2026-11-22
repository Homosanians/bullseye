import { useEffect, useId, useState } from 'react';
import { isUnreachable } from '../../api/client';
import { useReconnected } from '../../api/connection';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Device } from '../../api/types';
import { TabPanel, Tabs } from '../../components/Tabs';
import { navigate } from '../../navigation';
import type { ScreenProps } from '../areas';
import { EVENTS_HREF, NOTIFICATIONS_HREF, notificationFilterOf } from './eventsAddress';
import { EventsBrowser } from './EventsBrowser';
import { NoticeLogCard, NotificationsList, OthersSubscriptionsCard } from './NotificationsTab';
import styles from './events.module.css';

/**
 * The devices the user sees: the cameras' names and the conditions' cameras; null until they are
 * read (none when they cannot be).
 */
export function useDevices(): Device[] | null {
  const api = useApi();
  const [devices, setDevices] = useState<Device[] | null>(null);
  // Read again when the box answers after a restart.
  const [reconnects, setReconnects] = useState(0);
  useReconnected(() => {
    setReconnects((count) => count + 1);
  });
  useEffect(() => {
    let live = true;
    api.listDevices().then(
      (list) => {
        if (live) setDevices(list);
      },
      (error: unknown) => {
        // A box that is away is not a box without cameras: still unread, until it answers.
        if (live && !isUnreachable(error)) setDevices([]);
      },
    );
    return () => {
      live = false;
    };
  }, [api, reconnects]);
  return devices;
}

/**
 * `#/events`, second in the navigation (the events page plan, E-R1): Search and the feed as one
 * page. The filters and the selected one's editor on the left (Conditions, Notify, Rules), the
 * results in the middle and the selected result playing on the right (`EventsBrowser`). The
 * Notifications tab (`#/events/notifications`) lists every filter
 * that notifies me, system ones first, and the notices sent; an administrator switches it to
 * anyone's.
 */
export function Events({ path }: ScreenProps) {
  const devices = useDevices();
  const { isAdmin } = usePermissions();
  const idBase = useId();
  const tab =
    path === 'notifications' || path.startsWith('notifications?') ? 'notifications' : 'events';
  return (
    <section aria-label="Events" className={styles.eventsPage}>
      <div className={styles.eventsTabs}>
        <Tabs
          label="Events"
          idBase={idBase}
          tabs={[
            { value: 'events' as const, label: 'Events' },
            { value: 'notifications' as const, label: 'Notifications' },
          ]}
          value={tab}
          onChange={(next) => {
            navigate(next === 'notifications' ? NOTIFICATIONS_HREF : EVENTS_HREF);
          }}
        />
      </div>
      {tab === 'events' ? (
        <TabPanel idBase={idBase} value="events" className={styles.eventsPanel}>
          <EventsBrowser path={path} devices={devices} />
        </TabPanel>
      ) : (
        <TabPanel idBase={idBase} value="notifications" className={styles.eventsRules}>
          <div className={styles.eventsNotifications}>
            <NotificationsList devices={devices} openFilterId={notificationFilterOf(path)} />
            {isAdmin && <OthersSubscriptionsCard />}
            <NoticeLogCard />
          </div>
        </TabPanel>
      )}
    </section>
  );
}
