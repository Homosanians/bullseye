import { useEffect, useId, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Device } from '../../api/types';
import { TabPanel, Tabs } from '../../components/Tabs';
import { navigate } from '../../navigation';
import { RuleEditor } from '../alerts/RuleEditor';
import { RulesList } from '../alerts/RulesList';
import type { ScreenProps } from '../areas';
import { EVENTS_HREF, RULES_HREF, parseEvents, type EventsTab } from './eventsAddress';
import { EventsBrowser } from './EventsBrowser';
import styles from './events.module.css';

/**
 * The devices the user sees: the cameras' names, Search's cameras and the rule editor's; null until
 * they are read (none when they cannot be).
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
 * page. The lists and the conditions on the left, the results in the middle and the selected
 * result playing on the right (`EventsBrowser`); for an administrator the Rules tab (E-R6), where
 * the alert rules are listed, ordered and edited until F6b moves them into the filter editor.
 */
export function Events({ path }: ScreenProps) {
  const { isAdmin } = usePermissions();
  const place = parseEvents(path);
  const tab: EventsTab = isAdmin ? place.tab : 'events';
  const idBase = useId();
  const devices = useDevices();
  const tabs = [
    { value: 'events' as const, label: 'Events' },
    ...(isAdmin ? [{ value: 'rules' as const, label: 'Rules' }] : []),
  ];
  return (
    <section aria-label="Events" className={styles.eventsPage}>
      {tabs.length > 1 && (
        <div className={styles.eventsTabs}>
          <Tabs
            label="Events"
            idBase={idBase}
            tabs={tabs}
            value={tab}
            onChange={(next) => {
              navigate(next === 'rules' ? RULES_HREF : EVENTS_HREF);
            }}
          />
        </div>
      )}
      {tab === 'events' ? (
        <TabPanel idBase={idBase} value="events" className={styles.eventsPanel}>
          <EventsBrowser path={tab === place.tab ? path : ''} devices={devices} />
        </TabPanel>
      ) : (
        <TabPanel idBase={idBase} value="rules" className={styles.eventsRules}>
          {place.editing === null ? (
            <RulesList />
          ) : (
            <RuleEditor
              key={place.editing}
              ruleId={place.editing}
              cameras={(devices ?? []).filter((device) => device.kind === 'camera')}
            />
          )}
        </TabPanel>
      )}
    </section>
  );
}
