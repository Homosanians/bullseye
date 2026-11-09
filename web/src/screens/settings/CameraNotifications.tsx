import { BellOff } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { CameraFilters, Device } from '../../api/types';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { CompactRows, SettingGroup } from '../../components/SettingRow';
import { useFilters } from '../../filters/useFilters';
import { navigate } from '../../navigation';
import { notificationHref } from '../events/eventsAddress';
import { NoticeGroups, useMyNotices } from '../events/NoticeGroups';
import { groupsByKind, noticeRows, type NoticeRow } from '../events/notificationRows';
import { BreakTimeSetting } from './NotificationsSection';
import { ScopeLoading, SectionForm } from './SectionForm';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/** "1 other person subscribed", "3 other people subscribed": an administrator's count of the others. */
export function othersText(count: number): string {
  return count === 1 ? '1 other person subscribed' : `${String(count)} other people subscribed`;
}

/**
 * What can notify me about one camera: the filters the box says can notify
 * about it (`GET filters/notifying`, the dispatcher's own reading: the box's notices about a
 * camera, the filters whose cameras take it in and those with no camera condition), drawn as
 * Events › Notifications draws its rows, in its groups and words. The switch subscribes there and
 * here alike; a press on a row opens its panel on that tab, where its filter is edited. An
 * administrator also reads how many other people each one notifies.
 */
export function CameraNotificationRows({ device }: { device: Device }) {
  const api = useApi();
  const { me, isAdmin } = usePermissions();
  const filters = useFilters();
  const notices = useMyNotices();
  const [reach, setReach] = useState<CameraFilters | null>(null);
  const [failed, setFailed] = useState(false);
  const [now] = useState(() => Date.now());

  // Try again reads once more: a new attempt, the failure cleared by the press itself.
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let live = true;
    api.listCameraFilters(device.id).then(
      (answer) => {
        if (live) setReach(answer);
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, device.id, attempt]);

  const { mine, activity } = notices;
  const rows = useMemo(() => {
    if (mine === null || reach === null) return [];
    const reaches = new Set(reach.filterIds);
    return noticeRows(
      filters.filters.filter((filter) => reaches.has(filter.id)),
      me?.id,
      mine,
      activity,
    );
  }, [filters.filters, me?.id, mine, activity, reach]);
  const ready = filters.loaded && mine !== null && reach !== null;
  const others = (row: NoticeRow) => {
    const count = reach?.others?.[row.filter.id] ?? 0;
    return isAdmin && count > 0 ? othersText(count) : null;
  };

  return (
    <>
      {failed && (
        <div role="alert" className={styles.notice}>
          <p>What can notify you about {device.name} could not be read.</p>
          <div className={styles.noticeActions}>
            <Button
              variant="primary"
              onClick={() => {
                setFailed(false);
                setAttempt((was) => was + 1);
              }}
            >
              Try again
            </Button>
          </div>
        </div>
      )}
      {ready && rows.length === 0 && (
        <EmptyState icon={BellOff}>Nothing can notify you about {device.name}</EmptyState>
      )}
      <NoticeGroups
        groups={groupsByKind(rows, filters.lists.groups)}
        now={now}
        notices={notices}
        more={others}
        onOpen={(row) => {
          navigate(notificationHref(row.filter.id));
        }}
      />
      {notices.failures.announcer}
    </>
  );
}

/**
 * A camera's Notifications tab: its own break between pushes (a setting of the panel, saved with
 * its save bar), then everything that can notify me about it.
 */
export function CameraNotifications({ device, scope }: { device: Device; scope: SettingsScope }) {
  return (
    <CompactRows value>
      <div className={styles.stack}>
        {scope.settings === null ? (
          <ScopeLoading scope={scope} />
        ) : (
          <SectionForm scope={scope} name={`${device.name} notifications`} savesWithBar>
            <SettingGroup title="Pushes">
              <BreakTimeSetting scope={scope} layer="camera" />
            </SettingGroup>
          </SectionForm>
        )}
        <CameraNotificationRows device={device} />
      </div>
    </CompactRows>
  );
}
