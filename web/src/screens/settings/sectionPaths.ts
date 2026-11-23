import type { ModuleInfo } from '../../api/types';
import { contributedPlaces, sectionContributedPaths } from '../../modules/contributions';
import { SETTINGS_TARGETS } from '../../modules/targets';
import { areaHref } from '../areas';
import { intelligenceTabHref } from './intelligenceTabs';
import type { SettingPlace } from './SectionForm';
import { SECTION_PATHS, SETTING_PLACES } from './sections';

/*
 * A settings page's paths are its own (`SECTION_PATHS`) and what the modules that are on contribute
 * to its targets; Settings › Modules owns every module's switch. Its Save bar, dirty count and
 * "saved in …" links read these, so a contributed row saves, counts and links like the page's own
 * (the amendment): no page lists a module's paths by hand. Every module's switch is on its
 * tab of Settings › Intelligence (module settings tabs, Task 2).
 */

/** The switches of the server's modules: each on its module's tab of Intelligence. */
export const moduleSwitches = (modules: readonly ModuleInfo[]): string[] =>
  modules.map((module) => module.switch).filter((path) => path !== '');

/** The global paths one section's page edits. */
export function sectionPaths(section: string, modules: readonly ModuleInfo[]): readonly string[] {
  return [
    ...(SECTION_PATHS[section] ?? []),
    ...sectionContributedPaths(modules, section),
    ...(section === 'intelligence' ? moduleSwitches(modules) : []),
  ];
}

/** Every global path a settings page edits: the global layer's rows. */
export function globalPaths(modules: readonly ModuleInfo[]): readonly string[] {
  const sections = new Set([
    ...Object.keys(SECTION_PATHS),
    ...SETTINGS_TARGETS.map((target) => target.section),
  ]);
  return [...new Set([...sections].flatMap((section) => sectionPaths(section, modules)))];
}

/** Where every global row is, contributed rows and module switches with the platform's own. */
export function settingPlaces(
  modules: readonly ModuleInfo[],
): Readonly<Record<string, SettingPlace>> {
  const contributed = Object.entries(contributedPlaces(modules)).map(
    ([path, place]) =>
      [
        path,
        {
          label: place.label,
          where: place.where,
          href:
            place.tab === undefined
              ? `${areaHref('settings')}/${place.section}`
              : intelligenceTabHref(place.tab),
        },
      ] as const,
  );
  const switches = modules
    .filter((module) => module.switch !== '')
    .map(
      (module) =>
        [
          module.switch,
          {
            label: module.name,
            where: 'Intelligence',
            href: intelligenceTabHref(module.id),
          },
        ] as const,
    );
  return { ...SETTING_PLACES, ...Object.fromEntries(contributed), ...Object.fromEntries(switches) };
}
