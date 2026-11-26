import type { ComponentType } from 'react';
import type { EventHit, ModuleInfo, SavedFilter } from '../api/types';
import { isModuleOn } from './useModules';

/*
 * The search-filter and read contribution points (1f Task 18): additive, found by file
 * like the screens (`screens.ts`) and the field specs (`fieldSpecs.ts`), so adding a module adds no
 * import to the core and the core names no module.
 *
 * - A module's `searchFilters.tsx` exports `SEARCH_FILTERS`, one entry per id its manifest lists in
 *   `searchFilters`: the group it draws in the Events page's filter column, under the core's own,
 *   and the words of what it asks for the column's count. Drawn only while the module is on; what
 *   it asks is kept in the address while it is off and sent only while it is on.
 * - A module's `reads.tsx` exports `READ`: what it read of an event's object (a plate's text and
 *   format), drawn in a result's card, row and details and in the feed's rows, only while it is on.
 *
 * - A module's `eventActions.tsx` exports `EVENT_ACTION`: something the user can do from an event
 *   (`Find similar`), drawn with the event's details, under what was read, only while it is on. What
 *   a module read of the object is `READ`; what can be done with it is this.
 *
 * What a module asks is the filter in words the Search route takes (`text`, `list`): the
 * box reads them as the conditions a saved filter holds (`text_match`, `list_match`).
 */

/** What the modules' search filters ask: a read's text, the lists a read is on, and a sentence. */
export interface ModuleSearch {
  /** `?` one character, `*` any run; the box also finds similar characters, and one character off without a wildcard. */
  text?: string;
  /**
   * With a `text` of four characters or more: also the reads one character off a part of it
   * (`near=1`: near matches are asked for, never shown unasked).
   */
  near?: boolean;
  /** List ids: a read on any of them. */
  lists?: readonly string[];
  /**
   * People (identity ids, 1h Task 13): a face that named any of them (`person=`), read by the box as
   * the filter's `identity_match`, only on cameras whose faces the user may see.
   */
  people?: readonly string[];
  /** A face that named no one (`unknownFaces=1`), the filter's `unknown_face`; with `people`, either. */
  unknownFaces?: boolean;
  /** A sentence of what to find ("a man in a red jacket"), ranked by a module's results (`RANKED`). */
  describe?: string;
  /** Phrases of the sentence the user kept in it: words its module would otherwise lift into chips. */
  keep?: readonly string[];
  /** An object to find others like, ranked by a module's results in place of a sentence. */
  similar?: string;
  /** With `similar`: also objects of other labels than its own. */
  anyLabel?: boolean;
}

export interface SearchFilterProps {
  value: ModuleSearch;
  onChange: (next: ModuleSearch) => void;
}

/**
 * One of a module's search filters, by the id its manifest lists: its group in the filter column (a
 * `Collapsible` with its own words and controls). What it asks is counted in the column's count and
 * cleared by Clear filters by the core, which knows the fields (`text`, `lists`), not the module.
 */
export interface SearchFilterSpec {
  Filter: ComponentType<SearchFilterProps>;
  /** The fields of `ModuleSearch` it asks: each is sent, and kept in the search, only while a module that asks it is on. */
  fields: readonly (keyof ModuleSearch)[];
}

/** What a module's `searchFilters.tsx` exports. */
export interface SearchFiltersModule {
  SEARCH_FILTERS: Readonly<Record<string, SearchFilterSpec>>;
}

/** Where a module's read is drawn: a result card, a phone's row, the event's details, a feed row. */
export type ReadPlace = 'card' | 'row' | 'details' | 'feed';

export interface ReadProps {
  /** The object the event is about (`details.objectId`, a feed row's `objectId`). */
  objectId: string;
  /** Its label (a detection's `vehicle`) or the event's kind, so a module asks only for its own. */
  label: string | null;
  source: string;
  kind: string;
  cameraName: string;
  place: ReadPlace;
  /** What the search asked of the modules, when the read is a search result's: a read says how it matched. */
  searched?: ModuleSearch;
}

/** What a module's `reads.tsx` exports. */
export interface ReadsModule {
  READ: {
    /** Draws what the module read of the object, or nothing. */
    Read: ComponentType<ReadProps>;
    /** Whether the event is the module's own read event: its confidence is the module's, said in words, never a percentage. */
    owns: (source: string, kind: string) => boolean;
  };
}

export interface EventActionProps {
  /** The object the event is about. */
  objectId: string;
  /** Its label, so a module offers its action only for what it handles. */
  label: string | null;
}

/** What a module's `eventActions.tsx` exports. */
export interface EventActionsModule {
  EVENT_ACTION: {
    /** One link or button the user can act with on the event's object, or nothing when it could not work. */
    Action: ComponentType<EventActionProps>;
  };
}

/** The search's other words, as the ranked results ask them: the time, the cameras, the kinds and the filter. */
export interface RankedQuery {
  from?: string;
  to: string;
  cameras: readonly string[];
  types: readonly string[];
  /** The saved filter shown: its conditions run before the ranking. */
  filter?: string;
}

export interface RankedResultsProps {
  search: ModuleSearch;
  onSearchChange: (next: ModuleSearch) => void;
  query: RankedQuery;
  /** A phone's rows, or the wider screen's grid. */
  view: 'list' | 'grid';
  cameraName: (id: string) => string;
  /** The user may play recordings. */
  mayPlay: boolean;
  /** The result playing in the player pane. */
  selectedId: string | null;
  onOpen: (hit: EventHit) => void;
  /** The results as shown, best first: the player's previous and next, and the selection, follow them. */
  onShown: (results: readonly RankedHit[]) => void;
}

/**
 * A ranked result as the player and its details show it: its hit, and for a result of the module's
 * own that is no detector's event (a scene), What and Length in the module's words.
 */
export interface RankedHit {
  hit: EventHit;
  what?: string;
  length?: string;
  /** What the player plays, when not the whole of `hit` (a scene longer than a clip, from its start). */
  play?: EventHit;
}

/**
 * A module's ranked results (1g Task 13): what a module whose search ranks (a sentence, a filter's
 * attributes) shows in place of the newest-first results while `asks` holds. Its `Results` reads
 * the module's own route and draws one result per object, best first, with why each is there.
 */
export interface RankedModule {
  RANKED: {
    asks: (search: ModuleSearch, filter: SavedFilter | null) => boolean;
    Results: ComponentType<RankedResultsProps>;
  };
}

const folderOf = (file: string) => /^\.\/([^/]+)\//.exec(file)?.[1];

const byFolder = <T,>(files: Readonly<Record<string, T>>) =>
  new Map(
    Object.entries(files).flatMap(([file, module]) => {
      const folder = folderOf(file);
      return folder === undefined ? [] : [[folder, module] as const];
    }),
  );

const FILTER_FILES = byFolder(
  import.meta.glob<SearchFiltersModule>('./*/searchFilters.tsx', { eager: true }),
);
const READ_FILES = byFolder(import.meta.glob<ReadsModule>('./*/reads.tsx', { eager: true }));
const RANKED_FILES = byFolder(import.meta.glob<RankedModule>('./*/ranked.tsx', { eager: true }));
const ACTION_FILES = byFolder(
  import.meta.glob<EventActionsModule>('./*/eventActions.tsx', { eager: true }),
);

export interface PlacedSearchFilter {
  module: string;
  id: string;
  spec: SearchFilterSpec;
}

/**
 * The search filters of the modules that are on, each module's in its manifest's order, the
 * modules by id. Only a module's own folder draws its filters; an id it does not draw is none.
 */
export function searchFiltersOn(
  modules: readonly ModuleInfo[],
  files: ReadonlyMap<string, SearchFiltersModule> = FILTER_FILES,
): PlacedSearchFilter[] {
  return modules
    .filter((module) => isModuleOn(modules, module.id))
    .toSorted((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))
    .flatMap((module) => {
      const drawn = files.get(module.id)?.SEARCH_FILTERS ?? {};
      return module.searchFilters.flatMap((id) =>
        Object.hasOwn(drawn, id)
          ? [{ module: module.id, id, spec: drawn[id] as SearchFilterSpec }]
          : [],
      );
    });
}

/** The read slots of the modules that are on. */
export function readsOn(
  modules: readonly ModuleInfo[],
  files: ReadonlyMap<string, ReadsModule> = READ_FILES,
): { module: string; read: ReadsModule['READ'] }[] {
  return modules
    .filter((module) => isModuleOn(modules, module.id))
    .flatMap((module) => {
      const read = files.get(module.id)?.READ;
      return read === undefined ? [] : [{ module: module.id, read }];
    });
}

/** The ranked results of the modules that are on, by module id. */
export function rankedOn(
  modules: readonly ModuleInfo[],
  files: ReadonlyMap<string, RankedModule> = RANKED_FILES,
): { module: string; ranked: RankedModule['RANKED'] }[] {
  return modules
    .filter((module) => isModuleOn(modules, module.id))
    .toSorted((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))
    .flatMap((module) => {
      const ranked = files.get(module.id)?.RANKED;
      return ranked === undefined ? [] : [{ module: module.id, ranked }];
    });
}

/** The event actions of the modules that are on, by module id. */
export function eventActionsOn(
  modules: readonly ModuleInfo[],
  files: ReadonlyMap<string, EventActionsModule> = ACTION_FILES,
): { module: string; action: EventActionsModule['EVENT_ACTION'] }[] {
  return modules
    .filter((module) => isModuleOn(modules, module.id))
    .toSorted((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0))
    .flatMap((module) => {
      const action = files.get(module.id)?.EVENT_ACTION;
      return action === undefined ? [] : [{ module: module.id, action }];
    });
}

/** The object a result is about, and its label: the feed row's, else the search's details. */
export function objectOf(hit: EventHit): { objectId: string; label: string | null } | null {
  const row = hit.feedRow;
  const objectId = row?.objectId ?? hit.details.objectId ?? null;
  if (objectId === null) return null;
  return { objectId, label: row?.label ?? hit.details.objectClass };
}
