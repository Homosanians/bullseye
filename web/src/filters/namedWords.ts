import type { TFunction } from 'i18next';
import type { NamedKind } from './filterDraft';

/** What the editor says of the lists, and of the people and things, a filter names. */
export interface NamedWords {
  title: string;
  info: string;
  none: string;
  /** Of someone who may add none: there may be some they are not shown. */
  noneShown: string;
  askAdministrator: string;
  unread: string;
  hidden: (count: number) => string;
  /** Of a copy: what it goes without, and why there is none yet. */
  leftOut: (count: number) => string;
  copyUnread: string;
}

export const namedWords = (t: TFunction, kind: NamedKind): NamedWords =>
  kind === 'list_match'
    ? {
        title: t('filters.onList.title'),
        info: t('filters.onList.info'),
        none: t('filters.onList.none'),
        noneShown: t('filters.onList.none'),
        askAdministrator: t('filters.onList.askAdministrator'),
        unread: t('filters.onList.unread'),
        hidden: (count) => t('filters.onList.hidden', { count }),
        leftOut: (count) => t('filters.onList.leftOut', { count }),
        copyUnread: t('filters.onList.copyUnread'),
      }
    : {
        title: t('filters.byName.title'),
        info: t('filters.byName.info'),
        none: t('filters.byName.none'),
        noneShown: t('filters.byName.noneShown'),
        askAdministrator: t('filters.byName.askAdministrator'),
        unread: t('filters.byName.unread'),
        hidden: (count) => t('filters.byName.hidden', { count }),
        leftOut: (count) => t('filters.byName.leftOut', { count }),
        copyUnread: t('filters.byName.copyUnread'),
      };
