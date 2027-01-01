import type { i18n } from 'i18next';
import { useEffect, useMemo, useState, type ComponentType, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { ExplainCondition, FilterCondition, ModuleInfo } from '../api/types';
import { filterConditionsOn } from './contributions';
import { NAMED_CONDITIONS } from './namedConditions';
import { isModuleOn } from './useModules';
import { useViewedModules } from './ModuleSearchFilters';

/*
 * The filter-condition contribution point: additive, found by file like
 * the search filters (`searchFilters.tsx`), so adding a module adds no import to the core and the
 * core names no module.
 *
 * A module's `conditions.tsx` exports `CONDITIONS`, one entry per kind its manifest lists in
 * `contributes.filterConditions` that it draws in the filter editor: its card and a new one for
 * "Add condition". It also exports `conditionWords`, the words of its kinds in its own catalog
 * (the namespace is its id): a kind's name, a condition in a line, its part of the filter's
 * sentence and its row in "Why is this here?". The words stand while the module is off too, so a
 * filter that keeps the condition still says it in words, never in a code.
 *
 * A kind several modules offer alike is drawn once, by the core (`SHARED`): a module only declares
 * it. `contributionsGuard.test.ts` fails for a declared kind that has no card at all.
 */

/** What a module's card is given: the condition, its change and removal, and the box's refusal of it. */
export interface ConditionCardProps {
  condition: FilterCondition;
  onChange: (next: FilterCondition) => void;
  /** Goes to another page of the app, by its route: the editor asks first when the filter has changes. */
  onLeave: (route: string) => void;
  /** Its title line's action, the editor's Remove; absent on a filter I may not change. */
  action?: ReactNode;
  writable: boolean;
  /**
   * The box's 422 at this condition, said by the card at its field: `field` is the path inside the
   * condition (`text`, `values`; empty for the condition as a whole).
   */
  error?: { field: string; message: string };
  /**
   * On the condition that holds the list a module's filter was made with: that list's id (null while
   * it is not known which one). It is the filter's reason to be, so its box stays ticked, and the
   * filter takes no other list; one it holds beside it can still be taken off.
   */
  own?: { id: string | null };
}

/** One kind a module draws in the filter editor. */
export interface ConditionSpec {
  /** Its card in What: a `SettingGroup` titled with the kind's name, Remove on its title line. */
  Card: ComponentType<ConditionCardProps>;
  /** A new one, as "Add condition" puts it in. */
  create: () => FilterCondition;
  /**
   * A filter takes one: "Add condition" offers it only while the filter has none. For a kind whose
   * card holds every choice there is, where a second one would have to match as well.
   */
  once?: boolean;
}

/** A module kind's words, in the page's language. */
export interface ConditionWords {
  /** The kind's name: "Add condition"'s entry, the card's title, the "Kept as it is" note's. */
  name: string;
  /** The condition in a line, as a read-only list shows it ("Top colour: red or blue"). */
  line: (condition: FilterCondition) => string;
  /** Its part of the filter's one sentence ("top colour red or blue"). */
  summary: (condition: FilterCondition) => string;
  /** Its row in "Why is this here?": the condition, and what the event had of it ("red, strong 0.91"). */
  explain: (condition: FilterCondition, line: ExplainCondition) => { label: string; value: string };
}

/** What a module's `conditions.tsx` exports. */
export interface ConditionsModule {
  CONDITIONS: Readonly<Record<string, ConditionSpec>>;
  /** The words of its kinds, from its own catalog, which is loaded by then. */
  conditionWords: (i18n: i18n) => Readonly<Record<string, ConditionWords>>;
}

const FILES: ReadonlyMap<string, ConditionsModule> = new Map(
  Object.entries(import.meta.glob<ConditionsModule>('./*/conditions.tsx', { eager: true })).flatMap(
    ([file, module]) => {
      const folder = /^\.\/([^/]+)\//.exec(file)?.[1];
      return folder === undefined ? [] : [[folder, module] as const];
    },
  ),
);

/** The kinds drawn by the core for every module that declares them. */
const SHARED: Readonly<Record<string, ConditionSpec>> = NAMED_CONDITIONS;

/** A kind a module that is on draws: its module and its spec. */
export interface PlacedCondition {
  module: string;
  kind: string;
  spec: ConditionSpec;
}

/**
 * The kinds the modules that are on draw in the filter editor, each once, the modules by id: a
 * kind the module's manifest lists and its folder, or the core for several modules, draws. None
 * while every module is off.
 */
export function conditionsOn(
  modules: readonly ModuleInfo[],
  files: ReadonlyMap<string, ConditionsModule> = FILES,
): PlacedCondition[] {
  const offered = new Set(filterConditionsOn(modules));
  const placed = new Map<string, PlacedCondition>();
  for (const module of modules
    .filter((one) => isModuleOn(modules, one.id))
    .toSorted((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))) {
    const drawn = { ...files.get(module.id)?.CONDITIONS, ...SHARED };
    for (const kind of module.contributes.filterConditions ?? []) {
      if (offered.has(kind) && Object.hasOwn(drawn, kind) && !placed.has(kind))
        placed.set(kind, { module: module.id, kind, spec: drawn[kind] as ConditionSpec });
    }
  }
  return [...placed.values()];
}

/** The modules' kinds the editor may draw now (the module on, and viewed by me). */
export function useModuleConditions(): PlacedCondition[] {
  const modules = useViewedModules();
  return useMemo(() => conditionsOn(modules), [modules]);
}

/** Every module kind's words, by kind; a kind no module words is absent. */
export type ModuleConditionWords = Readonly<Record<string, ConditionWords>>;

/**
 * The words of every module's kinds, on or off (a filter keeps a module's condition while the
 * module is off, and still says it in words). A module's words join once its catalog has loaded;
 * until then the core's own names stand.
 */
export function useModuleConditionWords(): ModuleConditionWords {
  const { i18n } = useTranslation('core');
  const [loaded, setLoaded] = useState(0);
  const ids = [...FILES.keys()];
  const key = ids.join(',');
  useEffect(() => {
    if (key === '') return;
    let current = true;
    i18n.loadNamespaces(key.split(',')).then(
      () => {
        if (current) setLoaded((n) => n + 1);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [i18n, key]);
  const language = i18n.language;
  return useMemo(() => {
    const words: Record<string, ConditionWords> = {};
    for (const [id, module] of FILES) {
      // Its catalog in the page's language, or English; never its keys while neither is here.
      if (!i18n.hasResourceBundle(language, id) && !i18n.hasResourceBundle('en', id)) continue;
      for (const [kind, said] of Object.entries(module.conditionWords(i18n))) words[kind] ??= said;
    }
    return words;
    // `loaded` and `language`: read again once a catalog arrives, or the language changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [i18n, loaded, language]);
}
