import { useTranslation } from 'react-i18next';
import type { ModuleInfo } from '../../api/types';
import { SettingGroup } from '../../components/SettingRow';
import { Table, type TableColumn } from '../../components/Table';
import { drawnRows } from '../../modules/contributions';
import { fieldOf } from '../../modules/fieldSpecs';
import { onForCamera } from '../../modules/ModuleSettings';
import { targetOf } from '../../modules/targets';
import { ownAtCamera, useCameraScopes } from './cameraScopes';
import { cameraHref } from './CamerasSection';
import { intelligenceTabHref } from './intelligenceTabs';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * A module's tab, Cameras that differ (module settings tabs, Task 3): the cameras that hold a value
 * of their own of any of the module's camera-level settings, its switch included, each a link to
 * its block in the camera's panel. It reads the saved layers and the page's unsaved camera drafts.
 */

export interface DifferingCamera {
  camera: string;
  name: string;
  /** The labels of the settings it holds its own value of, in the module's order, the switch first. */
  labels: string[];
}

/** The settings a camera may hold its own value of for a module: its switch, then its camera rows. */
function cameraPaths(module: ModuleInfo): string[] {
  const rows = module.contributes.settings
    .filter((contribution) => targetOf(contribution.target)?.kind === 'camera')
    .flatMap((contribution) => drawnRows(module.id, contribution));
  return [...new Set([...(module.switch === '' ? [] : [module.switch]), ...rows])];
}

/**
 * The cameras that differ from a module's tab, in the order of `cameras`. A camera with no name (no
 * longer listed: deleted, or only the AI host reports it) or whose layer is not read yet has no row.
 */
export function differingCameras(
  module: ModuleInfo,
  cameras: ReadonlyMap<string, SettingsScope>,
  names: ReadonlyMap<string, string>,
): DifferingCamera[] {
  const paths = cameraPaths(module);
  return [...cameras.entries()].flatMap(([camera, scope]) => {
    const name = names.get(camera);
    if (name === undefined || scope.settings === null) return [];
    const labels = paths
      .filter((path) => ownAtCamera(scope, path))
      .flatMap((path) => {
        const label = fieldOf(module.id, path)?.label;
        return label === undefined ? [] : [label];
      });
    return labels.length === 0 ? [] : [{ camera, name, labels }];
  });
}

/** Where a camera's link lands: its panel's Settings tab, at the module's block. */
export const cameraModuleHref = (camera: string, module: string) =>
  `${cameraHref(camera, 'settings')}/${encodeURIComponent(module)}`;

/** Scrolls to a camera's box in the tab's Cameras card (`data-camera`) and focuses it. */
function focusCameraBox(camera: string) {
  const box = document.querySelector<HTMLInputElement>(
    `[data-camera="${CSS.escape(camera)}"] input[type="checkbox"]`,
  );
  if (!box) return;
  // jsdom has no scrollIntoView.
  if (typeof box.scrollIntoView === 'function') box.scrollIntoView({ block: 'center' });
  box.focus({ preventScroll: true });
}

/**
 * The card: a `Table` of links (dense rows that lead somewhere), Camera and Differs in, the latter
 * wrapping. Not drawn while no camera differs.
 */
export function CamerasThatDiffer({
  module,
  names,
}: {
  module: ModuleInfo;
  names: ReadonlyMap<string, string>;
}) {
  const { t, i18n } = useTranslation('core');
  const rows = differingCameras(module, useCameraScopes(), names);
  if (rows.length === 0) return null;
  const list = new Intl.ListFormat(i18n.language, { type: 'unit', style: 'short' });
  const columns: readonly TableColumn<DifferingCamera>[] = [
    {
      key: 'camera',
      header: t('tier2.modules.differCamera'),
      // Narrow, so what it differs in has the room at a phone's width.
      width: 120,
      render: (row) =>
        onForCamera(module, row.camera) ? (
          <a className={styles.link} href={cameraModuleHref(row.camera, module.id)}>
            {row.name}
          </a>
        ) : (
          // Off for this camera: its panel has no block for the module, so the camera's box in
          // this tab's Cameras card is where it differs.
          <a
            className={styles.link}
            href={intelligenceTabHref(module.id)}
            onClick={(event) => {
              event.preventDefault();
              focusCameraBox(row.camera);
            }}
          >
            {row.name}
          </a>
        ),
    },
    {
      key: 'differs',
      header: t('tier2.modules.differIn'),
      wrap: true,
      render: (row) => {
        const words = list.format(row.labels);
        return <span title={words}>{words}</span>;
      },
    },
  ];
  const title = t('tier2.modules.differ');
  return (
    <SettingGroup title={title} info={t('tier2.modules.differInfo')}>
      <Table label={title} columns={columns} rows={rows} rowKey={(row) => row.camera} />
    </SettingGroup>
  );
}
