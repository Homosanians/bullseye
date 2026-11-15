import { Fragment } from 'react';
import { useTranslation } from 'react-i18next';
import type { ModuleSettingsContribution } from '../api/types';
import { SettingGroup, SettingSubheading } from '../components/SettingRow';
import { areaHref } from '../screens/areas';
import {
  current,
  DurationSetting,
  NumberSetting,
  OnOffSetting,
  RankedListSetting,
} from '../screens/settings/fields';
import settingsStyles from '../screens/settings/settings.module.css';
import type { SettingsScope } from '../screens/settings/useSettingsScope';
import { contributionsAt, drawnRows } from './contributions';
import { fieldOf } from './fieldSpecs';
import { layerOf, targetOf } from './targets';
import { useModules } from './useModules';

/** A module's panel on Settings › Modules. */
export const moduleHref = (id?: string) =>
  `${areaHref('settings')}/modules${id ? `/${encodeURIComponent(id)}` : ''}`;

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
 * id. At a page it adds a card per contribution, with a link to the module's panel; at a card, a
 * camera-panel group or a module's panel it adds the rows under a subheading. It draws nothing
 * while no module that is on contributes here: no empty card, no disabled copy. It names no
 * module; adding one is its manifest and its folder.
 *
 * `module` keeps one module's contributions (the module's own panel, and a search result).
 */
export function ModuleSettings({
  target,
  scope,
  module,
}: {
  target: string;
  scope: SettingsScope;
  module?: string;
}) {
  const modules = useModules();
  const place = targetOf(target);
  if (!place) return null;
  const layer = layerOf(place);
  const placed = contributionsAt(modules, target).filter(
    (entry) =>
      (module === undefined || entry.module.id === module) &&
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
