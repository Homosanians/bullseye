import { useMemo, type ComponentType, createContext, useContext } from 'react';
import type { EventHit, SavedFilter } from '../api/types';
import {
  eventActionsOn,
  objectOf,
  rankedOn,
  readsOn,
  searchFiltersOn,
  type ModuleSearch,
  type RankedResultsProps,
  type ReadPlace,
} from './searchFilters';
import { usePermissions } from '../api/permissions';
import { moduleViewed } from './userAccess';
import { useModules } from './useModules';

/**
 * The modules whose additions to core screens the user may see: those listed, less those whose
 * feature they do not view (permissions layer 1: no Plate or List filter, and no reads asked, for a
 * user without plates).
 */
export function useViewedModules() {
  const all = useModules();
  const { me } = usePermissions();
  return useMemo(() => all.filter((module) => moduleViewed(me, module.id)), [all, me]);
}

/**
 * The search filters of the modules that are on, after the core's groups in the Events page's
 * filter column (patterns/events.md › A module's filters). None while every module is off: no
 * placeholder and no disabled copy.
 */
export function ModuleSearchFilters({
  value,
  onChange,
}: {
  value: ModuleSearch;
  onChange: (next: ModuleSearch) => void;
}) {
  const modules = useViewedModules();
  const placed = useMemo(() => searchFiltersOn(modules), [modules]);
  return (
    <>
      {placed.map(({ module, id, spec: { Filter } }) => (
        <Filter key={`${module}:${id}`} value={value} onChange={onChange} />
      ))}
    </>
  );
}

/**
 * The ranked results of the first module that is on and ranks this search (a sentence, a saved
 * filter's attributes), drawn in place of the newest-first results; null when none does.
 */
export function useModuleRanking(
  search: ModuleSearch,
  filter: SavedFilter | null,
): ComponentType<RankedResultsProps> | null {
  const modules = useViewedModules();
  const placed = useMemo(() => rankedOn(modules), [modules]);
  return placed.find(({ ranked }) => ranked.asks(search, filter))?.ranked.Results ?? null;
}

/**
 * The fields of the modules' part of a search that a module that is on asks: each field is asked
 * only while the module that owns it is on (a plate's text by plates, a sentence by Smart search).
 */
export function useModuleSearchFields(): ReadonlySet<keyof ModuleSearch> {
  const modules = useViewedModules();
  return useMemo(
    () => new Set(searchFiltersOn(modules).flatMap(({ spec }) => spec.fields)),
    [modules],
  );
}

/**
 * What the modules that are on read of an event's object (a plate's text and format), drawn where
 * `place` says; nothing for an event about no object, or one no module read.
 */
export function ModuleRead({
  objectId,
  label,
  source,
  kind,
  cameraName,
  place,
  searched,
}: {
  objectId: string | null;
  label: string | null;
  source: string;
  kind: string;
  cameraName: string;
  place: ReadPlace;
  searched?: ModuleSearch;
}) {
  const modules = useViewedModules();
  const reads = useMemo(() => readsOn(modules), [modules]);
  if (objectId === null) return null;
  return (
    <>
      {reads.map(({ module, read: { Read } }) => (
        <Read
          key={module}
          objectId={objectId}
          label={label}
          source={source}
          kind={kind}
          cameraName={cameraName}
          place={place}
          {...(searched === undefined ? {} : { searched })}
        />
      ))}
    </>
  );
}

/**
 * What the search shown asked of the modules (a plate's text): a result's read says how it matched
 * it. Nothing outside a search.
 */
export const SearchedModules = createContext<ModuleSearch>({});

/** A result's read: its object from the feed row or the search's details. */
export function HitRead({
  hit,
  cameraName,
  place,
}: {
  hit: EventHit;
  cameraName: string;
  place: ReadPlace;
}) {
  const object = objectOf(hit);
  const searched = useContext(SearchedModules);
  return (
    <ModuleRead
      searched={searched}
      objectId={object?.objectId ?? null}
      label={object?.label ?? null}
      source={hit.event.source}
      kind={hit.event.kind}
      cameraName={cameraName}
      place={place}
    />
  );
}

/**
 * What the modules that are on let the user do with an event's object (`EVENT_ACTION`), in a row of
 * the event's details; the row is empty, and takes no room, when none applies.
 */
export function HitActions({ hit, className }: { hit: EventHit; className?: string }) {
  const modules = useViewedModules();
  const actions = useMemo(() => eventActionsOn(modules), [modules]);
  const object = objectOf(hit);
  if (object === null || actions.length === 0) return null;
  return (
    <div className={className}>
      {actions.map(({ module, action: { Action } }) => (
        <Action key={module} objectId={object.objectId} label={object.label} />
      ))}
    </div>
  );
}

/** Whether a module that is on owns an event kind as its read event, as one stable test: the feed folds those. */
export function useReadOwner(): (source: string, kind: string) => boolean {
  const modules = useViewedModules();
  return useMemo(() => {
    const reads = readsOn(modules);
    return (source: string, kind: string) => reads.some(({ read }) => read.owns(source, kind));
  }, [modules]);
}

/**
 * Whether a module that is on owns the event as its read event: its confidence is the module's, said
 * in words by its read, so the result shows no percentage (owner: no percentages for a model's
 * confidence).
 */
export function useModuleOwns(source: string, kind: string): boolean {
  const modules = useViewedModules();
  return useMemo(
    () => readsOn(modules).some(({ read }) => read.owns(source, kind)),
    [modules, source, kind],
  );
}
