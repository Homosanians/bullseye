import type { ModuleInfo } from '../../api/types';
import { DETECTION } from '../../modules/detection/detection';
import { modulesOn } from '../../modules/useModules';
import { areaHref } from '../areas';

/*
 * The section tabs of Settings › Intelligence (module settings tabs, Task 1): the core tabs, then one
 * tab per module the server has, as Storage & Retention has its tabs. A module's tab is listed
 * whether the module is on or off: it is where it is switched on.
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
 * The tabs in order: Detection (while detection is shown), Analysis budget (an administrator's, while
 * a module of recorded footage is on, as the page drew its card), Models, then every module but
 * detection in the modules list's order, labelled by its manifest name.
 */
export function intelligenceTabs(
  modules: readonly ModuleInfo[],
  { detecting, admin }: { detecting: boolean; admin: boolean },
): IntelligenceTab[] {
  const tier2 = [...modulesOn(modules)].some((id) => id !== DETECTION);
  return [
    ...(detecting ? [{ value: 'detection', label: 'Detection' }] : []),
    ...(tier2 && admin ? [{ value: 'budget', label: 'Analysis budget' }] : []),
    { value: 'models', label: 'Models' },
    ...modules
      .filter((module) => module.id !== DETECTION)
      .map((module) => ({ value: module.id, label: module.name, module: module.id })),
  ];
}

/** The address of a tab: `#/settings/intelligence/<tab>`. */
export const intelligenceTabHref = (tab: string): string =>
  `${areaHref('settings')}/intelligence/${encodeURIComponent(tab)}`;
