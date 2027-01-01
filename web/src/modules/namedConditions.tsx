import { Contact, ListChecks } from 'lucide-react';
import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { FilterListGroup, ModuleInfo, ModuleThing } from '../api/types';
import { Button } from '../components/Button';
import { CheckboxTree } from '../components/CheckboxTree';
import { EmptyState } from '../components/EmptyState';
import { LoadFailure } from '../components/LoadFailure';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Truncate } from '../components/Truncate';
import { idsOf, withIds, type NamedKind } from '../filters/filterDraft';
import { CORE_GROUPS } from '../filters/filterGroups';
import { namedWords } from '../filters/namedWords';
import { useFilters } from '../filters/useFilters';
import type { ConditionCardProps, ConditionSpec } from './conditions';
import { useViewedModules } from './ModuleSearchFilters';
import { isModuleOn, MODULES_CHANGED, useModules, useModulesFailed } from './useModules';
import { moduleManaged } from './userAccess';

/*
 * "On a list" (`list_match`) and "By name" (`identity_match`) in the filter editor: the two kinds
 * that name things of several modules by their ids, so their cards are the core's, and one filter
 * may name a face list and a plate list, or a person and a car. They name no module:
 * a module that declares `list_match` answers `GET {its API prefix}/lists`, one that declares
 * `identity_match` `GET {its API prefix}/{contributes.byName.read}`, each with an id and a name;
 * its `filterGroup` says what its lists are called and the page they are made on, its `byName` the
 * same of whom and what it knows.
 *
 * The editor reads them once, for the cards and for "Save as copy", which must know the ones I am
 * not shown (`useModuleThings`, handed to the cards by `ModuleThingsContext`).
 */

/** The two kinds, each with where a module's things are read and what they are called. */
const NAMED = {
  list_match: {
    icon: ListChecks,
    readAt: () => 'lists' as string | undefined,
    called: (_: ModuleInfo, group: FilterListGroup | undefined) => group,
  },
  identity_match: {
    icon: Contact,
    readAt: (module: ModuleInfo) => module.contributes.byName?.read,
    called: (module: ModuleInfo) => module.contributes.byName ?? undefined,
  },
} as const;

/** A module's things: read, or the reason they are not. A module not listed is still being read. */
type Read = { things: readonly ModuleThing[] } | { error: unknown };

/** A module's things under the name its manifest gives them. */
interface ModuleThings {
  module: ModuleInfo;
  label: string;
  route: string | null;
  read: Read | null;
}

export interface ModuleThingsRead {
  modules: readonly ModuleThings[];
  /** Reads a module's things again. */
  again: (module: ModuleInfo) => void;
  /**
   * The ids among these that no module shows me: deleted, not mine to view, or of a module that is
   * off. Null while that is not known (still read, or a read that failed).
   */
  hidden: (ids: readonly string[]) => string[] | null;
  /** Something they are read from could not be read: said where they are needed, with `readAgain`. */
  failed: boolean;
  readAgain: () => void;
  /** The list a module's filter was made with; null while that is not known. */
  ownOf: (filterId: string) => string | null;
}

/** The modules that declare the kind, are on and that I view, each with its things, in their groups' order. */
export function useModuleThings(kind: NamedKind, enabled = true): ModuleThingsRead {
  const { readAt, called } = NAMED[kind];
  const api = useApi();
  const viewed = useViewedModules();
  // Empty until the modules are read: a server always has some.
  const known = useModules().length > 0;
  const modulesFailed = useModulesFailed();
  const { groups = CORE_GROUPS } = useFilters();
  const [reads, setReads] = useState<ReadonlyMap<string, Read>>(new Map());
  const givers = useMemo(
    () =>
      viewed.filter(
        (module) =>
          isModuleOn(viewed, module.id) &&
          module.contributes.filterConditions?.includes(kind) &&
          readAt(module) !== undefined,
      ),
    [viewed, kind, readAt],
  );
  // The last read asked of each module: an older one that lands after it is dropped.
  const asked = useRef(new Map<string, number>());
  const read = useCallback(
    (module: ModuleInfo) => {
      const ticket = (asked.current.get(module.id) ?? 0) + 1;
      asked.current.set(module.id, ticket);
      const put = (found: Read) => {
        if (asked.current.get(module.id) === ticket)
          setReads((was) => new Map(was).set(module.id, found));
      };
      api.listModuleThings(module, readAt(module) ?? '').then(
        (things) => {
          put({ things });
        },
        (error: unknown) => {
          put({ error });
        },
      );
    },
    [api, readAt],
  );
  useEffect(() => {
    if (enabled) givers.forEach(read);
  }, [enabled, givers, read]);
  const modules = givers
    .flatMap((module) => {
      const found = reads.get(module.id) ?? null;
      // Refused to me: its things are not mine to see, which is no failure to try again.
      if (found !== null && 'error' in found && isRefused(found.error)) return [];
      const group = groups.find((one) => one.id === module.id);
      const named = called(module, group);
      return [
        {
          module,
          label: named?.label ?? module.name,
          route: named?.route ?? null,
          order: group?.order ?? Infinity,
          read: found,
        },
      ];
    })
    .toSorted((a, b) => a.order - b.order || (a.module.id < b.module.id ? -1 : 1));
  const again = (module: ModuleInfo) => {
    setReads((was) => {
      const next = new Map(was);
      next.delete(module.id);
      return next;
    });
    read(module);
  };
  const unread = modules.filter(({ read: found }) => found !== null && 'error' in found);
  return {
    modules,
    again,
    failed: (!known && modulesFailed) || unread.length > 0,
    readAgain: () => {
      if (!known) window.dispatchEvent(new Event(MODULES_CHANGED));
      for (const { module } of unread) again(module);
    },
    ownOf: (filterId) => {
      for (const { read: found } of modules) {
        const own =
          found !== null && 'things' in found
            ? found.things.find((thing) => thing.ruleId === filterId)
            : undefined;
        if (own !== undefined) return own.id;
      }
      return null;
    },
    hidden: (ids) => {
      if (!known) return null;
      const shown = new Set<string>();
      for (const { read: found } of modules) {
        if (found === null || 'error' in found) return null;
        for (const thing of found.things) shown.add(thing.id);
      }
      return ids.filter((id) => !shown.has(id));
    },
  };
}

/** What the editor read, for the cards: by kind. */
export const ModuleThingsContext = createContext<Readonly<
  Record<NamedKind, ModuleThingsRead>
> | null>(null);

/** Reads the things for a card that stands outside the editor. */
export function ModuleThingsProvider({ children }: { children: ReactNode }) {
  const list_match = useModuleThings('list_match');
  const identity_match = useModuleThings('identity_match');
  const read = useMemo(() => ({ list_match, identity_match }), [list_match, identity_match]);
  return <ModuleThingsContext value={read}>{children}</ModuleThingsContext>;
}

const isRefused = (error: unknown) => error instanceof ApiError && error.status === 403;

function NamedCard({
  condition,
  onChange,
  onLeave,
  action,
  writable,
  error,
  own,
}: ConditionCardProps) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const context = useContext(ModuleThingsContext);
  const asked = idsOf(condition);
  if (asked === null || context === null) return null;
  const kind = condition.kind as NamedKind;
  const { icon } = NAMED[kind];
  const words = namedWords(t, kind);
  const { modules, again, ...read } = context[kind];
  // The ones the filter holds that no module shows me: said once every module has answered, and
  // kept by every change.
  const hidden = read.hidden(asked) ?? [];
  // On a filter I may not change, or a list's own, which takes no other, only what it asks for.
  const drawn =
    writable && own === undefined
      ? modules
      : modules.flatMap((one) => {
          if (one.read === null || 'error' in one.read) return [one];
          const things = one.read.things.filter((thing) => asked.includes(thing.id));
          return things.length === 0 ? [] : [{ ...one, read: { things } }];
        });
  return (
    <SettingGroup title={words.title} info={words.info} action={action}>
      {drawn.map(({ module, label, route, read }, index) => (
        <SettingRow
          key={module.id}
          kind="block"
          label={label}
          labelFor="group"
          error={index === 0 ? error?.message : undefined}
        >
          {read === null ? (
            <SkeletonGroup label={label}>
              <Skeleton width="60%" />
            </SkeletonGroup>
          ) : 'error' in read ? (
            <LoadFailure
              inline
              error={read.error}
              onRetry={() => {
                again(module);
              }}
            >
              <SettingNote>
                {words.unread}{' '}
                <Button
                  variant="link"
                  onClick={() => {
                    again(module);
                  }}
                >
                  {t('filters.tryAgain')}
                </Button>
              </SettingNote>
            </LoadFailure>
          ) : read.things.length === 0 ? (
            <EmptyState
              compact
              icon={icon}
              // Where they are made is no way on for someone who may make none.
              detail={moduleManaged(me, module.id) ? undefined : words.askAdministrator}
              action={
                route === null || !moduleManaged(me, module.id)
                  ? undefined
                  : {
                      label: t('filters.openPage', { page: label }),
                      onClick: () => {
                        onLeave(route);
                      },
                    }
              }
            >
              {moduleManaged(me, module.id) ? words.none : words.noneShown}
            </EmptyState>
          ) : (
            <CheckboxTree
              label={label}
              items={read.things.map((thing) => ({
                id: thing.id,
                label: <Truncate>{thing.name}</Truncate>,
                title: thing.name,
                disabled:
                  !writable || (own !== undefined && (own.id === null || own.id === thing.id)),
              }))}
              checked={new Set(asked)}
              onChange={(checked) => {
                // Only this module's things change; the rest stay as they are, in their places.
                const theirs = read.things.map((thing) => thing.id);
                onChange(
                  withIds(condition, [
                    ...asked.filter((id) => !theirs.includes(id) || checked.has(id)),
                    ...theirs.filter((id) => checked.has(id) && !asked.includes(id)),
                  ]),
                );
              }}
            />
          )}
        </SettingRow>
      ))}
      {hidden.length > 0 && <SettingNote>{words.hidden(hidden.length)}</SettingNote>}
    </SettingGroup>
  );
}

/**
 * The cards the core draws for every module that declares the kind. A filter takes one of each: the
 * card holds the things of every module, and a read is of one module, so a face list in one card and
 * a plate list in another would never both match, and nobody would be told of either.
 */
export const NAMED_CONDITIONS: Readonly<Record<NamedKind, ConditionSpec>> = {
  list_match: { Card: NamedCard, create: () => ({ kind: 'list_match', lists: [] }), once: true },
  identity_match: {
    Card: NamedCard,
    create: () => ({ kind: 'identity_match', identities: [] }),
    once: true,
  },
};
