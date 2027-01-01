import { useContext, useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { ModuleInfo } from '../api/types';
import { Callout } from '../components/Callout';
import { SettingNote } from '../components/SettingRow';
import { intelligenceTabHref } from '../screens/settings/intelligenceHrefs';
import { ScreenPending } from '../screens/ScreenPending';
import { useModules } from './useModules';
import styles from './ModulePage.module.css';

interface Camera {
  id: string;
  name: string;
}

/**
 * What two lines of a note hold on a 375 px phone, in letters of Latin width, wide names allowed for.
 * A line that would be longer says how many cameras, never their names.
 */
const TWO_LINES = 110;

/** A Chinese, Japanese or Korean letter takes the room of two. */
const roomOf = (words: string) =>
  Array.from(words).reduce(
    (room, letter) => room + ((letter.codePointAt(0) ?? 0) >= 0x2e80 ? 2 : 1),
    0,
  );

/** The cameras as last read, so that the next module page opened is drawn whole at once. */
const lastRead = new WeakMap<ApiClient, readonly Camera[]>();

/** The cameras I see; undefined while they are read, null when they could not be. */
function useCameras(enabled: boolean): readonly Camera[] | null | undefined {
  const api = useContext(ApiContext);
  const [cameras, setCameras] = useState<readonly Camera[] | null | undefined>(() =>
    api === null ? null : lastRead.get(api),
  );
  useEffect(() => {
    if (!enabled || api === null) return;
    let live = true;
    api.listDevices().then(
      (devices) => {
        const found = devices
          .filter((device) => device.kind === 'camera')
          .map(({ id, name }) => ({ id, name }));
        lastRead.set(api, found);
        if (live) setCameras(found);
      },
      () => {
        if (live) setCameras((was) => was ?? null);
      },
    );
    return () => {
      live = false;
    };
  }, [api, enabled]);
  return cameras;
}

/** On which cameras the module is on, when that is not every one, and the way to choose them. */
function CamerasNote({ module, cameras }: { module: ModuleInfo; cameras: readonly Camera[] }) {
  const { t, i18n } = useTranslation('core');
  const { isAdmin } = usePermissions();
  const on = cameras.filter(({ id }) => module.onCameras.includes(id));
  if (on.length === cameras.length) return null;
  const named = (some: readonly Camera[]) =>
    new Intl.ListFormat(i18n.language, { type: 'conjunction' }).format(
      some.map(({ name }) => name),
    );
  /** The names where the whole line, its end included, fits; else the count. */
  const fitting = (names: string, count: string, end: string) =>
    roomOf(`${names} ${end}`) <= TWO_LINES ? names : count;

  // Anyone else is told only of the cameras whose recordings they may play back, so what is left
  // out may be on all the same: it is said of what they see, never of the module.
  if (!isAdmin) {
    const ask = t('moduleCameras.askAdministrator');
    return (
      <SettingNote>
        {on.length === 0
          ? t('moduleCameras.seeNone')
          : fitting(
              t('moduleCameras.see', { cameras: named(on) }),
              t('moduleCameras.seeCount', { count: on.length }),
              ask,
            )}{' '}
        {ask}
      </SettingNote>
    );
  }
  const choose = (
    <a href={intelligenceTabHref(module.id)} className={styles.link}>
      {t('moduleCameras.choose')}
    </a>
  );
  if (on.length === 0) {
    return (
      <Callout tone="warning" action={choose}>
        {t('moduleCameras.none')}
      </Callout>
    );
  }
  const off = cameras.filter((camera) => !on.includes(camera));
  return (
    <SettingNote>
      {fitting(
        on.length <= off.length
          ? t('moduleCameras.some', { cameras: named(on) })
          : t('moduleCameras.allBut', { cameras: named(off) }),
        t('moduleCameras.count', { on: on.length, all: cameras.length }),
        t('moduleCameras.choose'),
      )}{' '}
      {choose}
    </SettingNote>
  );
}

/**
 * A module's page as the shell draws it: over it, once, the cameras the module is on for when that
 * is not every one. A module adds nothing for it: its manifest's switch says whether it is set per
 * camera. The page is drawn once that is known, so the line never pushes it down; cameras that
 * could not be read say nothing.
 */
export function ModulePage({
  module: id,
  title,
  children,
}: {
  module: string;
  title: string;
  children: ReactNode;
}) {
  const module = useModules().find((one) => one.id === id);
  const perCamera = module?.switchScopes.includes('camera') === true;
  const cameras = useCameras(perCamera);
  if (module === undefined || !perCamera) return children;
  if (cameras === undefined) return <ScreenPending label={title} />;
  return (
    <>
      {cameras !== null && cameras.some(({ id: one }) => !module.onCameras.includes(one)) && (
        <div role="note" className={styles.note}>
          <CamerasNote module={module} cameras={cameras} />
        </div>
      )}
      {children}
    </>
  );
}
