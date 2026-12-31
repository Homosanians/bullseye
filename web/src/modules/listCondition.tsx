import { ListChecks } from 'lucide-react';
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
import type { ModuleInfo, ModuleList } from '../api/types';
import { Button } from '../components/Button';
import { CheckboxTree } from '../components/CheckboxTree';
import { EmptyState } from '../components/EmptyState';
import { LoadFailure } from '../components/LoadFailure';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { Truncate } from '../components/Truncate';
import { CORE_GROUPS } from '../filters/filterGroups';
import { useFilters } from '../filters/useFilters';
import type { ConditionCardProps, ConditionSpec } from './conditions';
import { useViewedModules } from './ModuleSearchFilters';
import { isModuleOn, MODULES_CHANGED, useModules, useModulesFailed } from './useModules';
import { moduleManaged } from './userAccess';

/*
 * "On a list" (`list_match`) in the filter editor: the one kind every module with lists shares, so
 * its card is the core's, and one filter may name a face list and a plate list. It names no module:
 * a module that declares `list_match` answers `GET {its API prefix}/lists` with each list's id and
 * name, and its `filterGroup` says what its lists are called and the page they are made on.
 *
 * The editor reads the lists once, for the card and for "Save as copy", which must know the lists I
 * am not shown (`useModuleLists`, handed to the card by `ModuleListsContext`).
 */

const LIST_MATCH = 'list_match';

/** A module's lists: read, or the reason they are not. A module not listed is still being read. */
type Read = { lists: readonly ModuleList[] } | { error: unknown };

/** A module's lists under the name its manifest gives them. */
interface ModuleLists {
  module: ModuleInfo;
  label: string;
  route: string | null;
  read: Read | null;
}

export interface ModuleListsRead {
  modules: readonly ModuleLists[];
  /** Reads a module's lists again. */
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

/** The modules with lists that are on and that I view, each with its lists, in their groups' order. */
export function useModuleLists(enabled = true): ModuleListsRead {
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
          module.contributes.filterConditions?.includes(LIST_MATCH),
      ),
    [viewed],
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
      api.listModuleLists(module).then(
        (lists) => {
          put({ lists });
        },
        (error: unknown) => {
          put({ error });
        },
      );
    },
    [api],
  );
  useEffect(() => {
    if (enabled) givers.forEach(read);
  }, [enabled, givers, read]);
  const modules = givers
    .flatMap((module) => {
      const found = reads.get(module.id) ?? null;
      // Refused to me: its lists are not mine to see, which is no failure to try again.
      if (found !== null && 'error' in found && isRefused(found.error)) return [];
      const group = groups.find((one) => one.id === module.id);
      return [
        {
          module,
          label: group?.label ?? module.name,
          route: group?.route ?? null,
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
          found !== null && 'lists' in found
            ? found.lists.find((list) => list.ruleId === filterId)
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
        for (const list of found.lists) shown.add(list.id);
      }
      return ids.filter((id) => !shown.has(id));
    },
  };
}

/** The lists the editor read, for its card. */
export const ModuleListsContext = createContext<ModuleListsRead | null>(null);

/** Reads the lists for a card that stands outside the editor. */
export function ModuleListsProvider({ children }: { children: ReactNode }) {
  return <ModuleListsContext value={useModuleLists()}>{children}</ModuleListsContext>;
}

const isRefused = (error: unknown) => error instanceof ApiError && error.status === 403;

function ListsCard({ condition, onChange, onLeave, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const read = useContext(ModuleListsContext);
  if (condition.kind !== LIST_MATCH || read === null) return null;
  const { modules, again } = read;
  const asked = condition.lists;
  // Lists the filter holds that no module shows me: said once every module has answered, and kept
  // by every change.
  const hidden = read.hidden(asked) ?? [];
  // On a filter I may not change (or a list's own), only what it asks for: there is nothing to pick.
  const drawn = writable
    ? modules
    : modules.flatMap((one) => {
        if (one.read === null || 'error' in one.read) return [one];
        const lists = one.read.lists.filter((list) => asked.includes(list.id));
        return lists.length === 0 ? [] : [{ ...one, read: { lists } }];
      });
  return (
    <SettingGroup title={t('filters.onList.title')} info={t('filters.onList.info')} action={action}>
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
                {t('filters.onList.unread')}{' '}
                <Button
                  variant="link"
                  onClick={() => {
                    again(module);
                  }}
                >
                  {t('filters.onList.tryAgain')}
                </Button>
              </SettingNote>
            </LoadFailure>
          ) : read.lists.length === 0 ? (
            <EmptyState
              compact
              icon={ListChecks}
              // Where lists are made is no way on for someone who may make none.
              detail={
                moduleManaged(me, module.id) ? undefined : t('filters.onList.askAdministrator')
              }
              action={
                route === null || !moduleManaged(me, module.id)
                  ? undefined
                  : {
                      label: t('filters.onList.open', { lists: label }),
                      onClick: () => {
                        onLeave(route);
                      },
                    }
              }
            >
              {t('filters.onList.none')}
            </EmptyState>
          ) : (
            <CheckboxTree
              label={label}
              items={read.lists.map((list) => ({
                id: list.id,
                label: <Truncate>{list.name}</Truncate>,
                title: list.name,
                disabled: !writable,
              }))}
              checked={new Set(asked)}
              onChange={(checked) => {
                // Only this module's lists change; the rest stay as they are, in their places.
                const own = read.lists.map((list) => list.id);
                onChange({
                  ...condition,
                  lists: [
                    ...asked.filter((id) => !own.includes(id) || checked.has(id)),
                    ...own.filter((id) => checked.has(id) && !asked.includes(id)),
                  ],
                });
              }}
            />
          )}
        </SettingRow>
      ))}
      {hidden.length > 0 && (
        <SettingNote>{t('filters.onList.hidden', { count: hidden.length })}</SettingNote>
      )}
    </SettingGroup>
  );
}

export const LIST_CONDITION: ConditionSpec = {
  Card: ListsCard,
  create: () => ({ kind: LIST_MATCH, lists: [] }),
  // Its card holds the lists of every module, and a read is of one module: a face list in one card
  // and a plate list in another would never both match, so nobody would be told of either.
  once: true,
};
