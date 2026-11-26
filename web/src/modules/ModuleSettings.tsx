import { Fragment } from 'react';
import { useTranslation } from 'react-i18next';
import type { ModuleInfo, ModuleSettingsContribution } from '../api/types';
import { ActionLinks } from '../components/ActionLinks';
import { SettingGroup, SettingSubheading } from '../components/SettingRow';
import { areaHref } from '../screens/areas';
import { intelligenceTabHref } from '../screens/settings/intelligenceTabs';
import {
  ChoiceSetting,
  current,
  DurationSetting,
  NumberSetting,
  OnOffSetting,
  RankedListSetting,
} from '../screens/settings/fields';
import settingsStyles from '../screens/settings/settings.module.css';
import type { SettingsScope } from '../screens/settings/useSettingsScope';
import { contributionsAt, drawnRows } from './contributions';
import { fieldOf, type GlobalNote } from './fieldSpecs';
import { layerOf, targetOf } from './targets';
import { useModules } from './useModules';

/**
 * A module's home: its tab on Settings › Intelligence (detection's is the Detection tab), or with no
 * module the list of them, Settings › Modules.
 */
export const moduleHref = (id?: string) =>
  id ? intelligenceTabHref(id) : `${areaHref('settings')}/modules`;

/**
 * Whether a module runs on a camera, as saved: the server lists the camera among those it is on for,
 * or its switch is global only and on, which is on for every camera.
 */
export const onForCamera = (module: ModuleInfo, camera: string): boolean =>
  module.onCameras.includes(camera) || (module.on && !module.switchScopes.includes('camera'));

/** A number row with its module's own state under it (`useGlobalNote`), on the global layer. */
function NotedNumberSetting({
  useNote,
  ...props
}: Parameters<typeof NumberSetting>[0] & {
  useNote: (scope: SettingsScope, path: string) => GlobalNote | null;
}) {
  const note = useNote(props.scope, props.path);
  return <NumberSetting {...props} note={note?.words} noteAction={note?.action} />;
}

/** The rows of one contribution, each drawn by its module's field spec at the target's layer. */
function ContributedRows({
  module,
  contribution,
  scope,
  layer,
}: {
  module: string;
  contribution: ModuleSettingsContribution;
  scope: SettingsScope;
  layer: 'global' | 'camera';
}) {
  const { t, i18n } = useTranslation('core');
  const words = {
    t,
    language: i18n.language,
    // A setting this layer does not list (a global-only one, on a camera's panel) reads as it inherits.
    value: (setting: string) =>
      scope.stored(setting) === undefined
        ? (scope.inherited(setting) ?? null)
        : current(scope, setting),
  };
  return drawnRows(module, contribution).map((path) => {
    const field = fieldOf(module, path);
    if (!field) return null;
    switch (field.control) {
      case 'number':
        if (layer === 'global' && field.useGlobalNote) {
          return (
            <NotedNumberSetting
              key={path}
              useNote={field.useGlobalNote}
              scope={scope}
              layer={layer}
              path={path}
              label={field.label}
              unit={field.unit}
              min={field.min}
              max={field.max}
              scale={field.scale}
            />
          );
        }
        return (
          <NumberSetting
            key={path}
            scope={scope}
            layer={layer}
            path={path}
            label={field.label}
            unit={field.unit}
            min={field.min}
            max={field.max}
            scale={field.scale}
          />
        );
      case 'duration':
        return (
          <DurationSetting
            key={path}
            scope={scope}
            layer={layer}
            path={path}
            label={field.label}
            min={field.min}
            max={field.max}
          />
        );
      case 'choice':
        return (
          <ChoiceSetting
            key={path}
            scope={scope}
            layer={layer}
            path={path}
            label={field.label}
            choices={field.options(words)}
          />
        );
      case 'ranked':
        return (
          <RankedListSetting
            key={path}
            scope={scope}
            layer={layer}
            path={path}
            label={field.label}
            choices={field.choices(words)}
            empty={field.empty(words)}
          />
        );
      case 'custom':
        return <field.Row key={path} scope={scope} layer={layer} path={path} label={field.label} />;
      case 'onoff':
        return (
          <OnOffSetting key={path} scope={scope} layer={layer} path={path} label={field.label} />
        );
    }
  });
}

/**
 * The settings contribution point's one slot (the amendment): what the
 * modules that are on contribute to `target`, after the target's own rows, by order, then module
 * id. At a page it adds a card per contribution, with a link to the module's tab; at a card or a
 * camera-panel group it adds the rows under a subheading; at a module's tab (`module`), whose card
 * is already titled, the rows alone. It draws nothing while no module that is on contributes here:
 * no empty card, no disabled copy. It names no module; adding one is its manifest and its folder.
 *
 * `module` keeps one module's contributions (the module's own tab, and a search result). `camera`,
 * at a camera group, keeps the modules on for that camera: a block per module running there, as
 * the module's switch says.
 */
export function ModuleSettings({
  target,
  scope,
  module,
  camera,
}: {
  target: string;
  scope: SettingsScope;
  module?: string;
  camera?: string;
}) {
  const { t } = useTranslation('core');
  const modules = useModules();
  const place = targetOf(target);
  if (!place) return null;
  const layer = layerOf(place);
  const placed = contributionsAt(modules, target).filter(
    (entry) =>
      (module === undefined || entry.module.id === module) &&
      (camera === undefined || onForCamera(entry.module, camera)) &&
      drawnRows(entry.module.id, entry.contribution).some(
        (path) => scope.stored(path) !== undefined,
      ),
  );
  if (placed.length === 0) return null;
  return placed.map(({ module: owner, contribution }) =>
    place.kind === 'page' ? (
      <SettingGroup
        key={owner.id}
        title={contribution.title}
        action={
          <a href={moduleHref(owner.id)} className={settingsStyles.link}>
            Module settings
          </a>
        }
      >
        <ContributedRows
          module={owner.id}
          contribution={contribution}
          scope={scope}
          layer={layer}
        />
      </SettingGroup>
    ) : place.kind === 'module' ? (
      <ContributedRows
        key={owner.id}
        module={owner.id}
        contribution={contribution}
        scope={scope}
        layer={layer}
      />
    ) : place.kind === 'camera' ? (
      // A camera's block: that camera's values only, where its tab's Cameras that differ lands,
      // and a link to the tab, where every camera's are.
      <Fragment key={owner.id}>
        <SettingSubheading block={owner.id}>{contribution.title}</SettingSubheading>
        <ContributedRows
          module={owner.id}
          contribution={contribution}
          scope={scope}
          layer={layer}
        />
        <ActionLinks
          label={t('tier2.modules.allCamerasLinks', { module: owner.name })}
          className={settingsStyles.blockLinks}
        >
          <a href={moduleHref(owner.id)} className={settingsStyles.link}>
            {t('tier2.modules.allCameras')}
          </a>
        </ActionLinks>
      </Fragment>
    ) : (
      <Fragment key={owner.id}>
        <SettingSubheading>{contribution.title}</SettingSubheading>
        <ContributedRows
          module={owner.id}
          contribution={contribution}
          scope={scope}
          layer={layer}
        />
      </Fragment>
    ),
  );
}
