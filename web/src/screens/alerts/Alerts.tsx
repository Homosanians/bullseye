import { useEffect, useId, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Device } from '../../api/types';
import { TabPanel, Tabs } from '../../components/Tabs';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { useEventLeadIn } from '../../events/playFrom';
import { FeedPanel } from '../../feed/FeedPanel';
import { useFeedState } from '../../feed/useFeedState';
import { navigate } from '../../navigation';
import type { ScreenProps } from '../areas';
import { liveHref } from '../liveAddress';
import { useNow } from '../useNow';
import { useZoneClock } from '../useZoneClock';
import { RuleEditor } from './RuleEditor';
import { RulesList } from './RulesList';
import { ALERTS_HREF, RULES_HREF, alertsPlace, type AlertsTab } from './alertsAddress';
import styles from './alerts.module.css';

/** The cameras the user sees, as the feed's sheet and the rule editor list them. */
export function useCameras(): Device[] {
  const api = useApi();
  const [devices, setDevices] = useState<Device[]>([]);
  useEffect(() => {
    let live = true;
    api.listDevices().then(
      (list) => {
        if (live) setDevices(list.filter((device) => device.kind === 'camera'));
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api]);
  return devices;
}

/**
 * `#/alerts`, second in the navigation: the full feed of every camera the user sees
 * (Alerts, Detections, All events and their views, with the filter sheet), and for an
 * administrator the Rules tab, where the alert rules are listed, ordered and edited. Task 17's
 * catch-up review joins the feed here.
 */
export function Alerts({ path }: ScreenProps) {
  const { isAdmin } = usePermissions();
  const place = alertsPlace(path);
  const tab: AlertsTab = isAdmin ? place.tab : 'feed';
  const idBase = useId();
  const cameras = useCameras();
  const tabs = [
    { value: 'feed' as const, label: 'Feed' },
    ...(isAdmin ? [{ value: 'rules' as const, label: 'Rules' }] : []),
  ];
  return (
    <div className={styles.alertsPage}>
      {tabs.length > 1 && (
        <Tabs
          label="Alerts"
          idBase={idBase}
          tabs={tabs}
          value={tab}
          onChange={(next) => {
            navigate(next === 'rules' ? RULES_HREF : ALERTS_HREF);
          }}
        />
      )}
      {tab === 'feed' ? (
        <TabPanel idBase={idBase} value="feed" className={styles.alertsFeed}>
          <AlertsFeed cameras={cameras} />
        </TabPanel>
      ) : (
        <TabPanel idBase={idBase} value="rules" className={styles.alertsRules}>
          {place.editing === null ? (
            <RulesList />
          ) : (
            <RuleEditor key={place.editing} ruleId={place.editing} cameras={cameras} />
          )}
        </TabPanel>
      )}
    </div>
  );
}

/** The Feed tab: every camera the user sees; a row plays its camera from its start. */
function AlertsFeed({ cameras }: { cameras: readonly Device[] }) {
  const { has } = usePermissions();
  const state = useFeedState(true);
  const clock = useZoneClock();
  const leadInMs = useEventLeadIn();
  const now = useNow(60_000);
  const names = useMemo(() => new Map(cameras.map((one) => [one.id, one.name])), [cameras]);
  const sheetCameras = useMemo(
    () => cameras.map((one) => ({ id: one.id, name: one.name })),
    [cameras],
  );
  const cameraIds = useMemo(() => cameras.map((one) => one.id), [cameras]);
  const mayPlay = has('playback');
  // On a phone the picker is chips, as the phone's strip has it.
  const phone = useMediaQuery(PHONE_QUERY);
  return (
    <FeedPanel
      state={state}
      cameraIds={cameraIds}
      sheetCameras={sheetCameras}
      cameraName={(id) => (id === null ? 'The server' : (names.get(id) ?? id))}
      clock={clock}
      leadInMs={leadInMs}
      onPlay={(timeMs, event) => {
        if (event.cameraId === null) return;
        navigate(mayPlay ? liveHref(event.cameraId, timeMs) : liveHref(event.cameraId));
      }}
      now={now}
      day={null}
      enabled={cameras.length > 0}
      chips={phone}
    />
  );
}
