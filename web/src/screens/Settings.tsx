import {
  Bell,
  Cctv,
  HardDrive,
  MonitorCog,
  Settings as SettingsIcon,
  UsersRound,
  Video,
  type LucideIcon,
} from 'lucide-react';
import { useEffect, useId, useRef, useState } from 'react';
import { useApi } from '../api/context';
import type { Device, Health } from '../api/types';
import { SettingsLayout, SettingsMenu } from '../components/SettingsLayout';
import { Tabs } from '../components/Tabs';
import { Toast, ToastRegion, ToastRow } from '../components/Toast';
import { areaHref, type ScreenProps } from './areas';
import { CamerasSection } from './settings/CamerasSection';
import { ScopeLoading } from './settings/SectionForm';
import {
  GeneralSection,
  LaterSection,
  RecordingSection,
  RetentionTab,
  StorageTab,
  SystemSection,
} from './settings/sections';
import styles from './settings/settings.module.css';
import { useSettingsScope } from './settings/useSettingsScope';

interface Section {
  id: string;
  label: string;
  icon: LucideIcon;
}

/** The settings menu, in its groups. */
const GROUPS: readonly (readonly Section[])[] = [
  [
    { id: 'general', label: 'General', icon: SettingsIcon },
    { id: 'recording', label: 'Recording', icon: Video },
    { id: 'storage', label: 'Storage & Retention', icon: HardDrive },
    { id: 'cameras', label: 'Cameras', icon: Cctv },
  ],
  [
    { id: 'notifications', label: 'Notifications', icon: Bell },
    { id: 'users', label: 'Users & Access', icon: UsersRound },
    { id: 'system', label: 'System', icon: MonitorCog },
  ],
];
const SECTIONS = GROUPS.flat();

const sectionHref = (id: string) => `${areaHref('settings')}/${id}`;

type StorageTabId = 'storage' | 'retention';

/**
 * The settings area: a menu of sections and the current section's rows, driven by the settings
 * API. One state per settings layer for the whole area (the global layer here, a camera's in
 * its panel), so every section saves with the layer's current revision. At phone width
 * `#/settings` is the menu as a page of its own; on a wide screen it shows General.
 */
export function Settings({ path = '' }: Partial<ScreenProps>) {
  const api = useApi();
  const [sectionId = '', sub = ''] = path.split('/');
  const section = SECTIONS.find((candidate) => candidate.id === sectionId) ?? SECTIONS[0];
  const tabsId = useId().replaceAll(':', '');

  const [health, setHealth] = useState<Health | null>(null);
  const [devices, setDevices] = useState<Device[] | null>(null);
  const [toastCount, setToastCount] = useState(0);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  /** After a save the numbers of the old limit are no longer true; when they cannot be read again they go. */
  function loadHealth() {
    api.getHealth().then(
      (answer) => {
        if (mounted.current) setHealth(answer);
      },
      () => {
        if (mounted.current) setHealth(null);
      },
    );
  }
  const onSaved = () => {
    setToastCount((count) => count + 1);
    loadHealth();
  };

  useEffect(() => {
    let current = true;
    api.getHealth().then(
      (answer) => {
        if (current) setHealth(answer);
      },
      () => undefined,
    );
    api.listDevices().then(
      (answer) => {
        if (current) setDevices(answer);
      },
      () => {
        if (current) setDevices([]);
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  const global = useSettingsScope({
    layer: 'global',
    load: () => api.getSettings(),
    update: (request) => api.updateSettings(request),
    onSaved,
  });

  const names = new Map((devices ?? []).map((device) => [device.id, device.name]));
  const storageTab: StorageTabId = sub === 'retention' ? 'retention' : 'storage';
  const needsGlobal = !['cameras', 'notifications', 'users'].includes(section?.id ?? '');

  function content() {
    if (needsGlobal && global.settings === null) return <ScopeLoading scope={global} />;
    switch (section?.id) {
      case 'recording':
        return <RecordingSection scope={global} names={names} />;
      case 'storage':
        return storageTab === 'retention' ? (
          <RetentionTab scope={global} names={names} idBase={tabsId} />
        ) : (
          <StorageTab scope={global} names={names} health={health} idBase={tabsId} />
        );
      case 'cameras':
        return (
          <CamerasSection
            devices={devices}
            openId={sub === '' ? null : decodeURIComponent(sub)}
            names={names}
            onSaved={onSaved}
          />
        );
      case 'notifications':
        return <LaterSection what="Notifications by push, e-mail, webhooks, MQTT and others" />;
      case 'users':
        return <LaterSection what="More users, roles and API tokens" />;
      case 'system':
        return <SystemSection scope={global} names={names} health={health} />;
      default:
        return <GeneralSection scope={global} names={names} />;
    }
  }

  return (
    <>
      <SettingsLayout
        phoneView={sectionId === '' ? 'menu' : 'content'}
        backHref={areaHref('settings')}
        title={section?.label}
        menu={
          <SettingsMenu
            label="Settings"
            groups={GROUPS.map((group) =>
              group.map((item) => ({ ...item, href: sectionHref(item.id) })),
            )}
            activeId={sectionId === '' ? null : (section?.id ?? null)}
            footer={
              <>
                <span>Bullseye web app</span>
                <a href={sectionHref('system')}>System health</a>
              </>
            }
          />
        }
        tabs={
          section?.id === 'storage' ? (
            <Tabs
              label="Storage & Retention"
              idBase={tabsId}
              tabs={[
                { value: 'storage', label: 'Storage' },
                { value: 'retention', label: 'Retention' },
              ]}
              value={storageTab}
              onChange={(next) => {
                window.location.hash = `${sectionHref('storage')}/${next}`;
              }}
            />
          ) : undefined
        }
      >
        {content()}
      </SettingsLayout>
      <ToastRegion className={styles.toast}>
        {toastCount > 0 && (
          <Toast
            key={toastCount}
            title="Settings saved"
            dismissAfterMs={4000}
            onDismiss={() => {
              setToastCount(0);
            }}
          >
            <ToastRow done>The recorder uses them from now on.</ToastRow>
          </Toast>
        )}
      </ToastRegion>
    </>
  );
}
