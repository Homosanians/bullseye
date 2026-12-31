import { ListChecks } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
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
import { isModuleOn } from './useModules';

/*
 * "On a list" (`list_match`) in the filter editor: the one kind every module with lists shares, so
 * its card is the core's, and one filter may name a face list and a plate list. It names no module:
 * a module that declares `list_match` answers `GET {its API prefix}/lists` with each list's id and
 * name, and its `filterGroup` says what its lists are called and the page they are made on.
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

/** The modules with lists that are on and that I view, each with its lists, in their groups' order. */
function useModuleLists(): {
  modules: readonly ModuleLists[];
  again: (module: ModuleInfo) => void;
} {
  const api = useApi();
  const viewed = useViewedModules();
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
  const read = useCallback(
    (module: ModuleInfo) =>
      api.listModuleLists(module).then(
        (lists): Read => ({ lists }),
        (error: unknown): Read => ({ error }),
      ),
    [api],
  );
  const put = useCallback((module: ModuleInfo, found: Read | null) => {
    setReads((was) => {
      const next = new Map(was);
      if (found === null) next.delete(module.id);
      else next.set(module.id, found);
      return next;
    });
  }, []);
  useEffect(() => {
    let live = true;
    for (const module of givers)
      void read(module).then((found) => {
        if (live) put(module, found);
      });
    return () => {
      live = false;
    };
  }, [givers, read, put]);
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
  return {
    modules,
    again: (module) => {
      put(module, null);
      void read(module).then((found) => {
        put(module, found);
      });
    },
  };
}

const isRefused = (error: unknown) => error instanceof ApiError && error.status === 403;

function ListsCard({ condition, onChange, onLeave, action, writable, error }: ConditionCardProps) {
  const { t } = useTranslation('core');
  const { modules, again } = useModuleLists();
  if (condition.kind !== LIST_MATCH) return null;
  const asked = condition.lists;
  // Lists the filter holds that no module shows me (deleted, not mine to view, or of a module that
  // is off): said once every module has answered, and kept by every change.
  const shown = new Set(
    modules.flatMap(({ read }) =>
      read !== null && 'lists' in read ? read.lists.map((list) => list.id) : [],
    ),
  );
  const answered = modules.every(({ read }) => read !== null && 'lists' in read);
  const hidden = answered ? asked.filter((id) => !shown.has(id)) : [];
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
              action={
                route === null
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
};
