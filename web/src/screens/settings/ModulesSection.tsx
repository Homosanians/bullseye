import { useTranslation } from 'react-i18next';
import type { Device, ModuleInfo } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Table, type TableColumn } from '../../components/Table';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { moduleHref } from '../../modules/ModuleSettings';
import { useModules } from '../../modules/useModules';
import { navigate } from '../../navigation';
import { LICENCE_WORDS, runsOn, stateBadge } from './ModuleTab';
import { useDownloadProgress } from './ModuleModels';
import styles from './settings.module.css';

/*
 * Settings › Modules: a list of the modules the server has, as the
 * Cameras page lists cameras. A row opens the module's home, its tab on Settings › Intelligence,
 * where it is switched on and set. Nothing is edited here, so there is no Save bar, and the Cameras
 * cell says what is saved. Nothing here names a module: all of it is read from `GET modules`.
 */

/**
 * "All", "All but 1", "2 cameras", "Off": where it runs as saved, the cameras the server says it is
 * on for, so it agrees with the module's switch. A failed or unlicensed module is off whatever it
 * says.
 */
export function reachText(module: ModuleInfo, cameraIds: readonly string[]): string {
  if (!module.licensed || module.switch === '' || !module.on) return 'Off';
  if (!module.switchScopes.includes('camera') || cameraIds.length === 0) return 'All';
  const on = cameraIds.filter((id) => module.onCameras.includes(id)).length;
  if (on === cameraIds.length) return 'All';
  // On for cameras this user cannot see: on, but for none of the cameras listed here.
  if (on === 0) return 'Off';
  if (cameraIds.length - on < on) return `All but ${String(cameraIds.length - on)}`;
  return `${String(on)} ${on === 1 ? 'camera' : 'cameras'}`;
}

function CamerasCell({ module, cameraIds }: { module: ModuleInfo; cameraIds: readonly string[] }) {
  const { t } = useTranslation('core');
  const state = stateBadge(t, module);
  if (state) return <Badge tone={state.tone}>{state.text}</Badge>;
  return <>{reachText(module, cameraIds)}</>;
}

export interface ModulesSectionProps {
  devices: readonly Device[] | null;
}

/**
 * Settings › Modules: the server's modules in a table; a row goes to the module's tab on
 * Intelligence. Only the modules the server has are listed; one that is not licensed is listed with
 * that state.
 */
export function ModulesSection({ devices }: ModulesSectionProps) {
  const { t } = useTranslation('core');
  const modules = useModules();
  useDownloadProgress(modules);
  const phone = useMediaQuery(PHONE_QUERY);
  const cameraIds = (devices ?? []).map((device) => device.id);

  const columns: TableColumn<ModuleInfo>[] = [
    { key: 'name', header: 'Module', render: (module) => module.name },
    {
      key: 'cameras',
      header: 'Cameras',
      width: 112,
      wrap: true,
      render: (module) => <CamerasCell module={module} cameraIds={cameraIds} />,
    },
    {
      key: 'licence',
      header: 'Licence',
      width: 104,
      render: (module) => (module.licensed ? LICENCE_WORDS[module.licenceKind] : 'Not licensed'),
    },
    ...(phone
      ? []
      : [
          {
            key: 'runs',
            header: 'Runs on',
            width: 120,
            wrap: true,
            render: (module: ModuleInfo) => runsOn(t, module),
          },
          {
            key: 'version',
            header: 'Version',
            width: 80,
            render: (module: ModuleInfo) => module.version,
          },
        ]),
  ];

  return (
    <div className={styles.stack}>
      <div className={styles.tableWrap}>
        <Table
          label="Modules"
          columns={columns}
          rows={modules}
          rowKey={(module) => module.id}
          empty="Bullseye has no modules installed."
          selection={{
            columnKey: 'name',
            selectedKey: null,
            onSelect: (id) => {
              navigate(moduleHref(id));
            },
          }}
        />
      </div>
    </div>
  );
}
