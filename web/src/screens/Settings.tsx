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
import { useEffect, useId, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { settingDefault } from '../api/settingDefaults';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { navigate, setNavigationGuard, type NavigationGuard } from '../navigation';
import type { Device, Health } from '../api/types';
import { SettingsLayout, SettingsMenu } from '../components/SettingsLayout';
import { Tabs } from '../components/Tabs';
import { Toast, ToastRegion, ToastRow } from '../components/Toast';
import { areaHref, type ScreenProps } from './areas';
import { CamerasSection, cameraHref } from './settings/CamerasSection';
import { SaveBar, ScopeLoading } from './settings/SectionForm';
import {
  GeneralSection,
  LaterSection,
  RecordingSection,
  RetentionTab,
  SECTION_PATHS,
  SETTING_PLACES,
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

/** Every setting a row of the global pages edits. */
const GLOBAL_PATHS = Object.values(SECTION_PATHS).flat();

/** "The unsaved change … is lost." / "The 3 unsaved changes … are lost." */
const lostText = (count: number, where: string) =>
  count === 1
    ? `The unsaved change ${where} is lost.`
    : `The ${count} unsaved changes ${where} are lost.`;

/** A change of address the person is asked about first. */
interface Leaving {
  to: string;
  /** `camera`: the open camera panel's edits are lost; `global`: the settings pages' edits. */
  what: 'camera' | 'global';
}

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
  const [cameraDirty, setCameraDirty] = useState(0);
  const [leaving, setLeaving] = useState<Leaving | null>(null);
  const phone = useMediaQuery(PHONE_QUERY);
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
    ownPaths: GLOBAL_PATHS,
    inheritedValue: settingDefault,
  });
  const globalDirty = global.changed().length;

  // Leaving with unsaved changes asks first: the settings area with the global pages' edits, or
  // the open camera with its panel's edits (choosing another camera, another section).
  const openCamera =
    sectionId === 'cameras' && sub !== '' ? cameraHref(decodeURIComponent(sub)) : null;
  const guard = useRef<NavigationGuard>({ allow: () => true, dirty: () => false });
  useEffect(() => {
    guard.current = {
      allow: (to) => {
        if (cameraDirty > 0 && openCamera !== null && to !== openCamera) {
          setLeaving({ to, what: 'camera' });
          return false;
        }
        if (globalDirty > 0 && !to.startsWith(areaHref('settings'))) {
          setLeaving({ to, what: 'global' });
          return false;
        }
        return true;
      },
      dirty: () => cameraDirty > 0 || globalDirty > 0,
    };
  });
  useEffect(() => {
    setNavigationGuard({
      allow: (to) => guard.current.allow(to),
      dirty: () => guard.current.dirty(),
    });
    return () => {
      setNavigationGuard(null);
    };
  }, []);

  const names = useMemo(
    () => new Map((devices ?? []).map((device) => [device.id, device.name])),
    [devices],
  );
  const storageTab: StorageTabId = sub === 'retention' ? 'retention' : 'storage';
  const needsGlobal = !['cameras', 'notifications', 'users'].includes(section?.id ?? '');
  const shownPaths =
    SECTION_PATHS[section?.id === 'storage' ? storageTab : (section?.id ?? '')] ?? [];
  const cameraName = names.get(decodeURIComponent(sub)) ?? 'this camera';

  function content() {
    if (needsGlobal && global.settings === null) return <ScopeLoading scope={global} />;
    switch (section?.id) {
      case 'recording':
        return <RecordingSection scope={global} />;
      case 'storage':
        return storageTab === 'retention' ? (
          <RetentionTab scope={global} idBase={tabsId} />
        ) : (
          <StorageTab scope={global} health={health} idBase={tabsId} />
        );
      case 'cameras':
        return (
          <CamerasSection
            devices={devices}
            openId={sub === '' ? null : decodeURIComponent(sub)}
            names={names}
            global={global}
            onSaved={loadHealth}
            onDirty={setCameraDirty}
          />
        );
      case 'notifications':
        return <LaterSection what="Notifications by push, e-mail, webhooks, MQTT and others" />;
      case 'users':
        return <LaterSection what="More users, roles and API tokens" />;
      case 'system':
        return <SystemSection scope={global} names={names} health={health} />;
      default:
        return <GeneralSection scope={global} />;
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
            activeId={phone && sectionId === '' ? null : (section?.id ?? null)}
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
        <div
          data-scope="global"
          // With a camera's panel docked, the bar and its notice leave the panel's width free too.
          className={openCamera !== null && !phone ? styles.dockedRoom : undefined}
        >
          {content()}
          {global.settings !== null && (
            <SaveBar
              scope={global}
              names={names}
              places={SETTING_PLACES}
              isHere={(path) => shownPaths.includes(path)}
            />
          )}
        </div>
      </SettingsLayout>
      {leaving && (
        <ConfirmDialog
          title={
            leaving.what === 'camera'
              ? `Discard changes to ${cameraName}?`
              : 'Discard unsaved changes?'
          }
          confirmLabel="Discard changes"
          destructive
          onCancel={() => {
            setLeaving(null);
          }}
          onConfirm={() => {
            const { to, what } = leaving;
            setLeaving(null);
            if (what === 'global') global.discard();
            navigate(to, { force: true });
          }}
        >
          {leaving.what === 'camera'
            ? lostText(cameraDirty, 'to this camera')
            : lostText(globalDirty, 'on the settings pages')}
        </ConfirmDialog>
      )}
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
