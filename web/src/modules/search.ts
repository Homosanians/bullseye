import type { ModuleInfo } from '../api/types';
import { areaHref } from '../screens/areas';
import { contributionsAt, drawnRows } from './contributions';
import { fieldOf } from './fieldSpecs';
import { SETTINGS_TARGETS } from './targets';

/*
 * What the settings search finds of the modules, built from `GET modules`: each module's switch
 * (on Settings › Modules, found while the box has the module) and the rows each module that is on
 * contributes, under the card they are drawn in. A move in a manifest moves the search hit too;
 * nothing here is written by hand for a module.
 */

/** A card a module adds to a page: `module:<id>:<target>`. */
export type ModuleCardId = `module:${string}`;

export interface ModuleSearchCard {
  id: ModuleCardId;
  page: readonly string[];
  title: string;
  href: string;
  module: string;
  target: string;
}

export interface ModuleSearchEntry {
  key: string;
  /** A card of the catalogue (`intelligence.detection`, `modules.list`) or a module's own card. */
  card: string;
  label: string;
  keywords: readonly string[];
}

export const moduleCardId = (module: string, target: string): ModuleCardId =>
  `module:${module}:${target}`;

/** The search's cards and rows of the modules. */
export function moduleSearch(modules: readonly ModuleInfo[]): {
  cards: ModuleSearchCard[];
  entries: ModuleSearchEntry[];
} {
  const cards: ModuleSearchCard[] = [];
  const entries: ModuleSearchEntry[] = [];
  for (const module of modules) {
    if (module.switch === '') continue;
    entries.push({
      key: module.switch,
      card: 'modules.list',
      label: module.name,
      keywords: [...(fieldOf(module.switch)?.keywords ?? []), 'module'],
    });
  }
  for (const target of SETTINGS_TARGETS) {
    if (target.kind === 'camera') continue;
    for (const { module, contribution } of contributionsAt(modules, target.id)) {
      let card: string;
      if (target.kind === 'page') {
        const id = moduleCardId(module.id, target.id);
        cards.push({
          id,
          page: [target.place],
          title: contribution.title,
          href: `${areaHref('settings')}/${target.section}`,
          module: module.id,
          target: target.id,
        });
        card = id;
      } else if (target.kind === 'modules') {
        card = 'modules.list';
      } else {
        card = target.id;
      }
      for (const path of drawnRows(contribution)) {
        const field = fieldOf(path);
        if (field) entries.push({ key: path, card, label: field.label, keywords: field.keywords });
      }
    }
  }
  return { cards, entries };
}
