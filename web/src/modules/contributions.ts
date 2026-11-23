import type { ModuleInfo, ModuleSettingsContribution } from '../api/types';
import { fieldOf } from './fieldSpecs';
import { isModuleOn } from './useModules';
import { targetOf, targetsIn, type SettingsTarget } from './targets';

/*
 * The settings contribution point (the amendment): additive. Several modules contribute
 * side by side at one target, ordered by their `order`, then by module id, and none overwrites
 * another. Only modules that are on contribute; one that is off draws nothing, and its values are
 * kept. Pure functions over `GET modules`, so the slot, the pages' Save bars and the search all
 * read the same answer. (An exclusive point, one provider per camera, is another kind and will sit
 * beside this one.)
 */

export interface PlacedContribution {
  module: ModuleInfo;
  contribution: ModuleSettingsContribution;
}

/** The contributions at a target of the modules that are on, in the point's order. */
export function contributionsAt(
  modules: readonly ModuleInfo[],
  target: string,
): readonly PlacedContribution[] {
  return modules
    .filter((module) => isModuleOn(modules, module.id))
    .flatMap((module) =>
      module.contributes.settings
        .filter((contribution) => contribution.target === target)
        .map((contribution) => ({ module, contribution })),
    )
    .sort(
      (a, b) =>
        a.contribution.order - b.contribution.order ||
        (a.module.id < b.module.id ? -1 : a.module.id > b.module.id ? 1 : 0),
    );
}

/**
 * The filter condition kinds the modules that are on add (1f Task 14), each once: what the filter
 * editor may offer beside the core's own. A kind whose every module is off is not offered.
 */
export function filterConditionsOn(modules: readonly ModuleInfo[]): string[] {
  return [
    ...new Set(
      modules
        .filter((module) => isModuleOn(modules, module.id))
        .flatMap((module) => module.contributes.filterConditions ?? []),
    ),
  ];
}

/** The rows a contribution draws: those a field spec describes. */
export const drawnRows = (
  module: string,
  contribution: ModuleSettingsContribution,
): readonly string[] => contribution.rows.filter((path) => fieldOf(module, path) !== undefined);

/** Every setting the modules that are on contribute to these targets: a page's own paths join them. */
export function contributedPaths(
  modules: readonly ModuleInfo[],
  targets: readonly string[],
): string[] {
  return [
    ...new Set(
      targets.flatMap((target) =>
        contributionsAt(modules, target).flatMap(({ module, contribution }) =>
          drawnRows(module.id, contribution),
        ),
      ),
    ),
  ];
}

/** The contributed paths of a settings section's global targets (its pages, cards and module tabs). */
export const sectionContributedPaths = (modules: readonly ModuleInfo[], section: string) =>
  contributedPaths(
    modules,
    targetsIn(section)
      .filter((target) => target.kind !== 'camera')
      .map((target) => target.id),
  );

/** The contributed paths of the camera panel's groups. */
export const cameraContributedPaths = (modules: readonly ModuleInfo[]) =>
  contributedPaths(
    modules,
    targetsIn('cameras')
      .filter((target) => target.kind === 'camera')
      .map((target) => target.id),
  );

/** How a link to a contribution reads: "Intelligence › Licence plates", "Camera panels › Detection". */
export function placeOf(target: SettingsTarget, contribution: ModuleSettingsContribution): string {
  return target.kind === 'page' || target.kind === 'module'
    ? `${target.place} › ${contribution.title}`
    : target.place;
}

/** Where a contributed row is, for a refusal listed in a Save bar as a link to it. */
export interface ContributedPlace {
  label: string;
  where: string;
  section: string;
  /** The module whose tab it is on, for a row of a module's own tab (target kind `module`). */
  tab?: string;
}

/** Every contributed global row of the modules that are on, by path: the pages' `SETTING_PLACES` join them. */
export function contributedPlaces(
  modules: readonly ModuleInfo[],
): Readonly<Record<string, ContributedPlace>> {
  const places: Record<string, ContributedPlace> = {};
  for (const module of modules) {
    if (!isModuleOn(modules, module.id)) continue;
    for (const contribution of module.contributes.settings) {
      const target = targetOf(contribution.target);
      if (!target || target.kind === 'camera') continue;
      for (const path of drawnRows(module.id, contribution)) {
        const field = fieldOf(module.id, path);
        if (field && !(path in places)) {
          places[path] = {
            label: field.label,
            where: placeOf(target, contribution),
            section: target.section,
            ...(target.kind === 'module' ? { tab: module.id } : {}),
          };
        }
      }
    }
  }
  return places;
}
