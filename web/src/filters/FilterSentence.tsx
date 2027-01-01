import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import type { FilterCondition } from '../api/types';
import { kindLabel } from '../events/eventWords';
import type { ModuleConditionWords } from '../modules/conditions';
import { filterSummary, type SummaryNames } from './conditionWords';
import { sourceName } from './FilterFields';
import { untilWords, type Telling } from './notifyDraft';
import { channelName } from './urgencyWords';
import styles from './filters.module.css';

export interface FilterSentenceProps {
  /** The conditions as the editor holds them; null for ones this screen cannot read. */
  all: readonly FilterCondition[] | null;
  /** The names it says, and whether it notifies me, are read: until then its line is kept empty. */
  ready: boolean;
  /** What comes to me of its matches; null when that could not be read. */
  notifies: Telling | null;
  cameraName: (id: string) => string;
  /** A zone's name; null for one that is not known. */
  zoneName: (id: string) => string | null;
  /** The name of a list, a person or a thing; null for one I am not shown. */
  thingName: (id: string) => string | null;
  /** The names could not be read, so one without a name is not said to be hidden from me. */
  unread?: boolean;
  moduleWords: ModuleConditionWords;
  /** The editor has a wide column, where the sentence is one line; elsewhere it may take two. */
  wide?: boolean;
}

/** Whether a condition keeps the filter to some cameras: a zone and a line stand on one. */
function keepsToCameras(condition: FilterCondition): boolean {
  switch (condition.kind) {
    case 'camera':
    case 'zone':
      return (
        condition.include.length > 0 || condition.leaveOut.length > 0 || (condition.hidden ?? 0) > 0
      );
    case 'line':
      return condition.include.length > 0;
    case 'dwell':
    case 'moving':
    case 'count':
      return condition.zones.length > 0;
    case 'any_of':
      return true;
    default:
      return false;
  }
}

/** Whether these conditions ask for names or lists none of which is known to me: nothing new is found. */
function findsNoOne(
  all: readonly FilterCondition[],
  thingName: (id: string) => string | null,
): boolean {
  const unknown = (ids: readonly string[]) => ids.every((id) => thingName(id) === null);
  return all.some((condition) => {
    switch (condition.kind) {
      case 'identity_match':
        return unknown(condition.identities);
      case 'list_match':
        return unknown(condition.lists);
      case 'any_of':
        return condition.groups.every((group) => findsNoOne(group, thingName));
      default:
        return false;
    }
  });
}

/** "a, b or c". */
const orWords = (t: TFunction, words: readonly string[]): string =>
  words.length <= 1
    ? (words[0] ?? '')
    : t('filters.sentence.or', { first: words.slice(0, -1).join(', '), last: words.at(-1) ?? '' });

const picked = (t: TFunction, include: readonly string[], leaveOut: readonly string[]) =>
  [
    include.length > 0 ? orWords(t, include) : '',
    leaveOut.length > 0 ? t('filters.sentence.not', { what: orWords(t, leaveOut) }) : '',
  ]
    .filter((part) => part !== '')
    .join(', ');

/** The parts of the sentence only the editor can say whole: with names, and what is hidden counted. */
function partsOf(
  t: TFunction,
  { cameraName, zoneName, thingName, unread = false }: FilterSentenceProps,
): SummaryNames['conditions'] {
  const things = (ids: readonly string[], hidden: (count: number) => string) => {
    const named = ids.map(thingName).filter((name) => name !== null);
    const rest = ids.length - named.length;
    if (rest === 0) return named;
    return [...named, unread ? t('filters.sentence.unread', { count: rest }) : hidden(rest)];
  };
  const nameOfZone = (id: string) => zoneName(id) ?? t('filters.sentence.aZone');
  return {
    camera: {
      summary: (condition) => {
        if (condition.kind !== 'camera') return '';
        const hidden = condition.hidden ?? 0;
        const words = hidden > 0 ? [t('filters.sentence.hiddenCameras', { count: hidden })] : [];
        const include = condition.include.map(cameraName);
        if (include.length > 0)
          return t('filters.sentence.camera', { cameras: orWords(t, [...include, ...words]) });
        const leaveOut = condition.leaveOut.map(cameraName);
        return leaveOut.length > 0 ? picked(t, [], [...leaveOut, ...words]) : orWords(t, words);
      },
    },
    zone: {
      summary: (condition) => {
        if (condition.kind !== 'zone') return '';
        const hidden = condition.hidden ?? 0;
        const zones = (picks: typeof condition.include, more: readonly string[]) => {
          const words = picks.map((pick) => {
            const name = pick.id === undefined ? (pick.name ?? null) : zoneName(pick.id);
            return name === null
              ? t('filters.sentence.aZone')
              : t('filters.sentence.zone', { name });
          });
          return orWords(t, [...new Set(words), ...more]);
        };
        const more = hidden > 0 ? [t('filters.sentence.hiddenZones', { count: hidden })] : [];
        const outside = condition.include.length === 0 && condition.leaveOut.length > 0;
        const inside = outside ? '' : zones(condition.include, more);
        const left =
          condition.leaveOut.length > 0 ? zones(condition.leaveOut, outside ? more : []) : '';
        return [
          inside === '' ? '' : t('filters.sentence.inZone', { zones: inside }),
          left === '' ? '' : t('filters.sentence.notInZone', { zones: left }),
        ]
          .filter((part) => part !== '')
          .join(', ');
      },
    },
    any_of: {
      summary: (condition) => {
        if (condition.kind !== 'any_of') return '';
        const names = { camera: cameraName, zone: nameOfZone };
        // A group whose camera I can't see says nothing but that it is there.
        const unseen = (group: readonly FilterCondition[]) =>
          group.some((one) => one.kind === 'camera' && one.include.length === 0 && one.hidden);
        const hidden = condition.groups
          .flat()
          .reduce((sum, one) => sum + (one.kind === 'camera' ? (one.hidden ?? 0) : 0), 0);
        const groups = condition.groups.filter((group) => !unseen(group));
        return orWords(t, [
          ...(groups.length > 0 ? [filterSummary([{ kind: 'any_of', groups }], names)] : []),
          ...(hidden > 0 ? [t('filters.sentence.hiddenCameras', { count: hidden })] : []),
        ]);
      },
    },
    source: {
      summary: (condition) =>
        condition.kind === 'source'
          ? picked(
              t,
              condition.include.map((one) => sourceName(t, one)),
              condition.leaveOut.map((one) => sourceName(t, one)),
            )
          : '',
    },
    kind: {
      summary: (condition) =>
        condition.kind === 'kind'
          ? picked(t, condition.include.map(kindLabel), condition.leaveOut.map(kindLabel))
          : '',
    },
    list_match: {
      summary: (condition) => {
        if (condition.kind !== 'list_match') return '';
        if (condition.lists.length === 0) return t('filters.sentence.noList');
        return t('filters.sentence.onList', {
          lists: orWords(
            t,
            things(condition.lists, (count) => t('filters.sentence.hiddenLists', { count })),
          ),
        });
      },
    },
    identity_match: {
      summary: (condition) => {
        if (condition.kind !== 'identity_match') return '';
        if (condition.identities.length === 0) return t('filters.sentence.noName');
        return orWords(
          t,
          things(condition.identities, (count) => t('filters.sentence.hiddenNames', { count })),
        );
      },
    },
  };
}

const capitalised = (words: string) => words.charAt(0).toUpperCase() + words.slice(1);

/**
 * Under a filter's name in its editor: one sentence of what is set, and what comes to me of it
 * ("Grey van, on any camera. Notifies me."), as the editor stands now, saved or not. So one look
 * says what Save would make, without reading the cards.
 */
export function FilterSentence(props: FilterSentenceProps) {
  const {
    all,
    ready,
    notifies,
    cameraName,
    zoneName,
    thingName,
    unread = false,
    moduleWords,
    wide = false,
  } = props;
  const { t } = useTranslation('core');
  const what = () => {
    if (all === null) return null;
    const said = capitalised(
      filterSummary(all, {
        camera: cameraName,
        zone: (id) => zoneName(id) ?? t('filters.sentence.aZone'),
        conditions: { ...moduleWords, ...partsOf(t, props) },
      }),
    );
    return all.some(keepsToCameras)
      ? t('filters.sentence.what', { what: said })
      : t('filters.sentence.anyCamera', { what: said });
  };
  const tells = () => {
    if (notifies === null) return null;
    if (notifies === 'off') return t('filters.sentence.notNotifies');
    // Names I am not shown, or that are gone, find nothing new: it is not said that anything comes.
    if (all !== null && !unread && findsNoOne(all, thingName)) return null;
    if (notifies === 'on') return t('filters.sentence.notifies');
    if (notifies === 'noDevice') return t('filters.sentence.noDevice');
    if (typeof notifies === 'object' && 'notSetUp' in notifies)
      return t('filters.sentence.notSetUp', { channel: channelName(t, notifies.notSetUp) });
    return notifies === 'noChannel'
      ? t('filters.sentence.noChannel')
      : t('filters.sentence.paused', { until: untilWords(notifies.pausedUntil) });
  };
  return (
    <p
      className={styles.filtersSentence}
      data-wide={wide || undefined}
      data-testid="filter-sentence"
    >
      {ready && [what(), tells()].filter((part) => part !== null).join(' ')}
    </p>
  );
}
