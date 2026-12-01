import type { ModuleInfo } from '../../api/types';
import { contributedPaths } from '../../modules/contributions';
import { DETECTION } from '../../modules/detection/detection';
import { modulesOn } from '../../modules/useModules';
import { areaHref } from '../areas';
import { MODEL_PATH } from './DetectionSettings';
import { SECTION_PATHS } from './sections';

/*
 * The section tabs of Settings › Intelligence (module settings tabs, Task 1): the core tabs, then one
 * tab per module the server has, as Storage & Retention has its tabs. A module's tab is listed
 * whether the module is on or off: it is where it is switched on (module settings tabs, Task 2), and
 * Detection's tab is detection's: listed while detection is off too, where it is switched back on.
 */

/** A core tab, or a module's tab by the module's id. */
export type IntelligenceTabId = 'detection' | 'budget' | 'models' | (string & {});

export interface IntelligenceTab {
  value: IntelligenceTabId;
  label: string;
  /** The module the tab is the home of; none for a core tab. */
  module?: string;
}

/**
 * The tabs in order: Detection (detection's home, on or off), Background analysis (an administrator's,
 * while any module but detection is on, as the page drew its card), Models, then every module but
 * detection in the modules list's order, labelled by its manifest name.
 */
export function intelligenceTabs(
  modules: readonly ModuleInfo[],
  { admin }: { admin: boolean },
): IntelligenceTab[] {
  const tier2 = [...modulesOn(modules)].some((id) => id !== DETECTION);
  return [
    { value: 'detection', label: 'Detection' },
    ...(tier2 && admin ? [{ value: 'budget', label: 'Background analysis' }] : []),
    { value: 'models', label: 'Models' },
    ...modules
      .filter((module) => module.id !== DETECTION)
      .map((module) => ({ value: module.id, label: module.name, module: module.id })),
  ];
}

/**
 * The global paths one tab draws: its Save bar's "here". A refusal of another tab's row is listed as
 * a link to that tab and row. Rows a module adds to the Detection card are Detection's; a module's
 * tab draws its switch and its own rows (target `module`).
 */
export function intelligenceTabPaths(
  tab: IntelligenceTabId,
  modules: readonly ModuleInfo[],
): readonly string[] {
  const own = SECTION_PATHS.intelligence ?? [];
  if (tab === 'detection') {
    return [
      ...own.filter((path) => path !== MODEL_PATH),
      ...contributedPaths(modules, ['intelligence.detection']),
    ];
  }
  // Background analysis draws no setting since the hourly cap and the night's budget were removed.
  if (tab === 'budget') return [];
  if (tab === 'models') return [MODEL_PATH];
  const module = modules.find((one) => one.id === tab);
  if (!module) return [];
  return [
    ...(module.switch === '' ? [] : [module.switch]),
    ...contributedPaths(modules, ['module']).filter((path) => module.settings.includes(path)),
  ];
}

/** The address of a tab: `#/settings/intelligence/<tab>`. */
export const intelligenceTabHref = (tab: string): string =>
  `${areaHref('settings')}/intelligence/${encodeURIComponent(tab)}`;

/**
 * The model library, at the group that lists a model family when one is given
 * (`#/settings/intelligence/models/<family>`): where a missing model is installed. The family is
 * the server's (`missingModels`, a search's `missingFamily`), never a literal of the core.
 */
export const modelLibraryHref = (family?: string | null): string =>
  family
    ? `${intelligenceTabHref('models')}/${encodeURIComponent(family)}`
    : intelligenceTabHref('models');
