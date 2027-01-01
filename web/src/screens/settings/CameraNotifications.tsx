import { BellOff } from 'lucide-react';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { CameraFilters, Device } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { EmptyState } from '../../components/EmptyState';
import { SettingGroup } from '../../components/SettingRow';
import { useFilters } from '../../filters/useFilters';
import { navigate } from '../../navigation';
import { notificationHref } from '../events/eventsAddress';
import { NoticeGroups, useMyNotices } from '../events/NoticeGroups';
import { groupsByKind, noticeRows, type NoticeRow } from '../events/notificationRows';
import { BreakTimeSetting, HealthThresholdsCard } from './NotificationsSection';
import { ScopeLoading, SectionForm } from './SectionForm';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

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
  const { t } = useTranslation('core');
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
  // An administrator's count of the others: "1 other person subscribed".
  const others = (row: NoticeRow) => {
    const count = reach?.others?.[row.filter.id] ?? 0;
    return isAdmin && count > 0 ? t('cameraNotifications.others', { count }) : null;
  };

  return (
    <>
      {failed && (
        <div role="alert" className={styles.notice}>
          <p>{t('cameraNotifications.readFailed', { camera: device.name })}</p>
          <div className={styles.noticeActions}>
            <Button
              variant="primary"
              onClick={() => {
                setFailed(false);
                setAttempt((was) => was + 1);
              }}
            >
              {t('cameraNotifications.tryAgain')}
            </Button>
          </div>
        </div>
      )}
      {reach?.heard === false && (
        <Callout tone="warning">
          {t('cameraNotifications.notHeard', { camera: device.name })}
        </Callout>
      )}
      {ready && rows.length === 0 && (
        <EmptyState icon={BellOff}>
          {t('cameraNotifications.nothing', { camera: device.name })}
        </EmptyState>
      )}
      <NoticeGroups
        rows={rows}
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
 * A camera's Notifications tab: its own break between pushes and its health thresholds (settings of the panel, saved with
 * its save bar), then everything that can notify me about it.
 */
export function CameraNotifications({ device, scope }: { device: Device; scope: SettingsScope }) {
  const { t } = useTranslation('core');
  return (
    <div className={styles.stack}>
      {scope.settings === null ? (
        <ScopeLoading scope={scope} />
      ) : (
        <SectionForm
          scope={scope}
          name={t('cameraNotifications.form', { camera: device.name })}
          savesWithBar
        >
          <SettingGroup title={t('cameraNotifications.pushes')}>
            <BreakTimeSetting scope={scope} layer="camera" />
          </SettingGroup>
          <HealthThresholdsCard scope={scope} layer="camera" />
        </SectionForm>
      )}
      <CameraNotificationRows device={device} />
    </div>
  );
}
