import type { ModuleInfo } from '../api/types';
import { areaHref } from '../screens/areas';
import { intelligenceTabHref } from '../screens/settings/intelligenceHrefs';
import { contributionsAt, drawnRows } from './contributions';
import { fieldOf } from './fieldSpecs';
import { SETTINGS_TARGETS } from './targets';

/*
 * What the settings search finds of the modules, built from `GET modules`: each module's switch
 * (on its tab of Settings › Intelligence, found while the server has the module) and the rows each module that is on
 * contributes, under the card they are drawn in. A move in a manifest moves the search hit too;
 * nothing here is written by hand for a module.
 */

/**
 * A module's card: `module:<id>` for its tab on Intelligence, `module:<id>:<target>` for a card it
 * adds to a page.
 */
export type ModuleCardId = `module:${string}`;

export interface ModuleSearchCard {
  id: ModuleCardId;
  page: readonly string[];
  /** Null for a module's tab: the tab is the page, named last in `page`. */
  title: string | null;
  href: string;
  module: string;
  target: string;
}

export interface ModuleSearchEntry {
  key: string;
  /** A card of the catalogue (`intelligence.detection`) or a module's own card (`module:<id>`). */
  card: string;
  label: string;
  keywords: readonly string[];
}

/** A module's card: its tab's (no target, or `module`), or the one it adds at a page target. */
export const moduleCardId = (module: string, target?: string): ModuleCardId =>
  target === undefined || target === 'module' ? `module:${module}` : `module:${module}:${target}`;

/**
 * The module and target a module's card names. The tab's card reads `module` as its target, also
 * by the id it had before (`module:<id>:module`), so an id kept from then still finds it.
 */
export function parseModuleCardId(id: string): { module: string; target: string } | null {
  const [kind, module = '', target = 'module'] = id.split(':');
  return kind === 'module' && module !== '' ? { module, target } : null;
}

/** The search's cards and rows of the modules. */
export function moduleSearch(modules: readonly ModuleInfo[]): {
  cards: ModuleSearchCard[];
  entries: ModuleSearchEntry[];
} {
  const cards: ModuleSearchCard[] = [];
  const entries: ModuleSearchEntry[] = [];
  // Each module's own card, its tab on Intelligence: its switch and its own settings.
  for (const module of modules) {
    if (module.switch === '') continue;
    const id = moduleCardId(module.id);
    cards.push({
      id,
      page: ['Intelligence', module.name],
      title: null,
      href: intelligenceTabHref(module.id),
      module: module.id,
      target: 'module',
    });
    entries.push({
      key: module.switch,
      card: id,
      label: module.name,
      keywords: [...(fieldOf(module.id, module.switch)?.keywords ?? []), 'module'],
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
      } else if (target.kind === 'module') {
        card = moduleCardId(module.id);
      } else {
        card = target.id;
      }
      for (const path of drawnRows(module.id, contribution)) {
        const field = fieldOf(module.id, path);
        if (field) entries.push({ key: path, card, label: field.label, keywords: field.keywords });
      }
    }
  }
  return { cards, entries };
}
