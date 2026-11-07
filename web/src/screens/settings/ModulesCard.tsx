import { Fragment, type ComponentType } from 'react';
import type { ModuleInfo } from '../../api/types';
import { SettingGroup } from '../../components/SettingRow';
import { isModuleOn, useModules } from '../../modules/useModules';
import { NumberSetting, OnOffSetting } from './fields';
import type { SettingsScope } from './useSettingsScope';

/*
 * Settings › Intelligence › Modules: one row per module the box has, its switch
 * (the module's global value, through the page's Save bar: the switch is a setting and there is
 * no second way) with what the switch alone does not say under it. A module's own settings are
 * drawn under its switch only while it is on; while it is off they, its screens, its menu entries
 * and its search filters do not exist, and a settings search does not find them.
 */

/** The plates module's switch row and its settings, shared with the search index. */
export const PLATES_LABEL = 'Licence plates';
export const PLATE_CONFIDENCE_PATH = 'plates.min_confidence';
export const PLATE_CONFIDENCE_LABEL = 'Minimum confidence';
export const PLATE_HEIGHT_PATH = 'plates.min_height';
export const PLATE_HEIGHT_LABEL = 'Minimum plate height';

/** The settings the Modules card edits: each module's switch and its own settings. */
export const MODULE_PATHS: readonly string[] = [
  'analysis.plates',
  PLATE_CONFIDENCE_PATH,
  PLATE_HEIGHT_PATH,
];

const STATE_WORDS: Readonly<Record<ModuleInfo['state'], string | null>> = {
  on: null,
  off: null,
  failed: 'Failed',
  needs_models: 'Needs models',
  no_worker: 'No worker can run this',
};

/**
 * What the switch does not show: the cameras it is on for when it is off globally, a state other
 * than on or off, a licence that is not granted, and the worker it runs on. Null when nothing.
 */
export function moduleSummary(module: ModuleInfo, globallyOn: boolean): string | null {
  const parts: string[] = [];
  const cameras = module.onCameras.length;
  if (!globallyOn && cameras > 0) {
    parts.push(`On for ${String(cameras)} ${cameras === 1 ? 'camera' : 'cameras'}`);
  }
  const state = STATE_WORDS[module.state];
  if (state) parts.push(state);
  if (!module.licensed) parts.push('Not licensed');
  if (module.worker !== null) parts.push(`Runs on ${module.worker}`);
  // One phrase, with commas: "On for 2 cameras, not licensed, runs on worker-1".
  const phrase = parts.map((part, at) =>
    at === 0 ? part : part.charAt(0).toLowerCase() + part.slice(1),
  );
  return phrase.length > 0 ? phrase.join(', ') : null;
}

/** The plates module's own settings (1f D10), globally; a camera's own values come with 1f Task 19. */
function PlateRows({ scope }: { scope: SettingsScope }) {
  return (
    <>
      <NumberSetting
        scope={scope}
        layer="global"
        path={PLATE_CONFIDENCE_PATH}
        label={PLATE_CONFIDENCE_LABEL}
        unit="%"
        min={50}
        max={99}
        scale={0.01}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path={PLATE_HEIGHT_PATH}
        label={PLATE_HEIGHT_LABEL}
        unit="px"
        min={8}
        max={200}
      />
    </>
  );
}

/** Each module's own rows, drawn under its switch while it is on. */
const MODULE_ROWS: Readonly<Record<string, ComponentType<{ scope: SettingsScope }>>> = {
  plates: PlateRows,
};

/**
 * The Modules card: nothing at all while the box has no module. Face recognition keeps its row in
 * the Detection card until the faces module arrives (1h), which moves it here.
 */
export function ModulesCard({ scope }: { scope: SettingsScope }) {
  const modules = useModules();
  const shown = modules.filter((module) => scope.stored(module.switch));
  if (shown.length === 0) return null;
  return (
    <SettingGroup title="Modules">
      {shown.map((module) => {
        const Rows = MODULE_ROWS[module.id];
        return (
          <Fragment key={module.id}>
            <OnOffSetting
              scope={scope}
              layer="global"
              path={module.switch}
              label={module.name}
              note={moduleSummary(module, scope.stored(module.switch)?.value === true)}
            />
            {Rows && isModuleOn(modules, module.id) && <Rows scope={scope} />}
          </Fragment>
        );
      })}
    </SettingGroup>
  );
}
