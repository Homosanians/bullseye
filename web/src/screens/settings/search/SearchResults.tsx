import { HitMark } from '../../../components/HitMark';
import { ArrowRight } from 'lucide-react';
import { useEffect, useMemo, useState, type KeyboardEvent, type ReactNode } from 'react';
import type { Health, ModuleInfo } from '../../../api/types';
import { usePermissions } from '../../../api/permissions';
import { Button } from '../../../components/Button';
import { Icon } from '../../../components/Icon';
import { RowHighlightContext, type RowHighlight } from '../../../components/SettingRow';
import { Status } from '../../../components/Status';
import { useTheme, type ThemeChoice } from '../../../theme';
import { NetworkFactsCard, PublicAddressCard } from '../NetworkSection';
import { SectionForm, UnreadableWarning } from '../SectionForm';
import { TimeBoxCard, TimeCamerasCard } from '../TimeSection';
import { DetectionCard, IntelligenceModelCard, ReplaySettingsCard } from '../Intelligence';
import { BudgetCard } from '../ModulesBudget';
import { isAdminOnlyHref } from '../sectionList';
import { MailServerCard } from '../MailServerCard';
import { ModuleSettings } from '../../../modules/ModuleSettings';
import { parseModuleCardId } from '../../../modules/search';
import { ModuleSwitchesCard } from '../ModuleTab';
import { AutotrackCard } from '../AutotrackSettings';
import { ModeAutotrackCard } from '../ModeAutotrackCard';
import { modulesOn, useModules } from '../../../modules/useModules';
import { DeliveryCards } from '../DeliveryCards';
import {
  BreakTimeCard,
  MyEmailCard,
  HealthThresholdsCard,
  PushDevicesCard,
} from '../NotificationsSection';
import {
  CertificatesCard,
  PtzCard,
  WantedCameraSettingsCard,
  FindingCamerasCard,
  LiveViewCard,
  GeneralPrivacyCard,
  LogsCard,
  SessionLimitsCard,
  EventTypesCard,
  RecordingAdvancedCard,
  RecordingMainCard,
  RetentionCard,
  SpaceCard,
  StorageAdvancedCard,
  TalkCard,
  ThemeCard,
} from '../sections';
import { UpdatesCard } from '../UpdatesSection';
import styles from '../settings.module.css';
import type { SettingsScope } from '../useSettingsScope';
import {
  buildIndex,
  CATALOG,
  cardPlace,
  highlightKeys,
  moduleEntries,
  searchCardOf,
  type SearchCardId,
  type SearchCard,
} from './catalog';
import { ActionResults } from './ActionResults';
import { matchActions, matchCameras, type NamedCamera } from './actions';
import { fromRussianLayout, markSegments, parseQuery, type Query } from './match';
import { rankCards, type CardHit, type IndexedRow } from './rank';

/** At most this many cards: past it, more words are the better help. */
export const MAX_CARDS = 8;

/** Words to try when nothing matches, one per page. */
const SUGGESTIONS = ['disk', 'retention', 'audio', 'detection', 'theme'];

const THEME_WORDS: Record<ThemeChoice, string> = {
  system: 'System',
  light: 'Light',
  dark: 'Dark',
};

export interface SettingsSearch {
  query: Query;
  hits: CardHit<SearchCardId>[];
  /** The query as searched, when it is not as typed: typed with the Russian layout on. */
  searchedAs: string | null;
}

/**
 * The cards that match a query, best first, from the saved settings. A query in Cyrillic that
 * finds nothing is tried again as the Latin keys it was typed on ("вшыл" → "disk").
 */
export function useSettingsSearch(text: string, scope: SettingsScope): SettingsSearch {
  const { choice } = useTheme();
  const loaded = scope.settings !== null;
  const { stored } = scope;
  const paths = useMemo(
    () => (scope.settings?.values ?? []).map((value) => value.path),
    [scope.settings],
  );
  const { isAdmin } = usePermissions();
  const modules = useModules();
  const on = useMemo(() => modulesOn(modules), [modules]);
  // A section for administrators is not in the page of anyone else, so its cards are not found either.
  const index = useMemo(
    () =>
      loaded
        ? buildIndex(
            { stored },
            { themeLabel: THEME_WORDS[choice], paths, modulesOn: on, modules },
          ).filter((row) => {
            const card = searchCardOf(row.card, modules);
            return isAdmin || (!isAdminOnlyHref(card.href) && !card.adminOnly);
          })
        : [],
    [loaded, stored, choice, isAdmin, paths, on, modules],
  );
  const fresh = useMemo(() => {
    const query = parseQuery(text);
    const hits = rankCards(index, query, MAX_CARDS);
    const latin = hits.length === 0 ? fromRussianLayout(text) : null;
    if (latin !== null) {
      const retried = parseQuery(latin);
      const retriedHits = rankCards(index, retried, MAX_CARDS);
      if (retriedHits.length > 0) {
        return { query: retried, hits: retriedHits, searchedAs: latin.trim() };
      }
    }
    return { query, hits, searchedAs: null };
  }, [index, text]);

  // The cards shown stay, in their order, until the query changes: a card found by its value
  // (q=30) is not taken away when that value is saved as something else.
  const [kept, setKept] = useState<{ text: string; search: SettingsSearch } | null>(null);
  const search = useMemo(
    () => (kept?.text === text ? keepShown(kept.search, fresh, index) : fresh),
    [kept, text, fresh, index],
  );
  const cardsOf = (of: SettingsSearch) => of.hits.map((hit) => hit.card).join(',');
  if (kept?.text !== text || cardsOf(kept.search) !== cardsOf(search)) {
    setKept({ text, search });
  }
  return search;
}

/**
 * The cards shown before, in their order, each with its new hit where it still matches, then the
 * cards that match now and were not shown. A card that left the index (not the person's to see
 * any more) goes.
 */
function keepShown(
  shown: SettingsSearch,
  fresh: SettingsSearch,
  index: readonly IndexedRow<SearchCardId>[],
): SettingsSearch {
  const now = new Map(fresh.hits.map((hit) => [hit.card, hit]));
  const indexed = new Set(index.map((row) => row.card));
  const before = shown.hits
    .filter((hit) => indexed.has(hit.card))
    .map((hit) => now.get(hit.card) ?? hit);
  const added = fresh.hits.filter((hit) => !shown.hits.some((was) => was.card === hit.card));
  return { ...fresh, hits: [...before, ...added] };
}

/** The settings paths of the rows in these cards: the rows that are in the page while searching. */
export function pathsOf(
  hits: readonly CardHit<SearchCardId>[],
  modules: readonly ModuleInfo[],
): Set<string> {
  const cards = new Set<string>(hits.map((hit) => hit.card));
  return new Set(
    [...CATALOG, ...moduleEntries(modules)]
      .filter((entry) => cards.has(entry.card))
      .flatMap((entry) => [entry.key, ...(entry.alsoPaths ?? [])]),
  );
}

/** One card, as on its page, with its live controls. */
export function CardView({
  id,
  scope,
  health,
}: {
  id: SearchCardId;
  scope: SettingsScope;
  health: Health | null;
}) {
  // A module's card: its tab's (`module:<id>`), its switch and its own settings; or one it adds to
  // a page (`module:<id>:<target>`), drawn by the contribution slot.
  const moduleCard = parseModuleCardId(id);
  if (moduleCard) {
    const { module, target } = moduleCard;
    if (target === 'module') return <ModuleSwitchesCard scope={scope} module={module} />;
    return <ModuleSettings target={target} module={module} scope={scope} />;
  }
  switch (id) {
    case 'general.theme':
      return <ThemeCard />;
    case 'general.talk':
      return <TalkCard />;
    case 'general.liveview':
      return <LiveViewCard scope={scope} />;
    case 'general.privacy':
      return <GeneralPrivacyCard scope={scope} />;
    case 'recording.main':
      return <RecordingMainCard scope={scope} />;
    case 'events.types':
      return <EventTypesCard scope={scope} />;
    case 'recording.advanced':
      return <RecordingAdvancedCard scope={scope} open />;
    case 'storage.space':
      return <SpaceCard scope={scope} health={health} />;
    case 'storage.advanced':
      return <StorageAdvancedCard scope={scope} open />;
    case 'retention.kept':
      return <RetentionCard scope={scope} health={health} />;
    case 'cameras.finding':
      return <FindingCamerasCard scope={scope} />;
    case 'cameras.certificates':
      return <CertificatesCard scope={scope} />;
    case 'cameras.ptz':
      return <PtzCard scope={scope} open />;
    case 'cameras.autotrack':
      return <AutotrackCard scope={scope} open />;
    case 'cameras.wanted':
      return <WantedCameraSettingsCard scope={scope} />;
    case 'intelligence.model':
      return <IntelligenceModelCard scope={scope} />;
    case 'intelligence.detection':
      return <DetectionCard scope={scope} />;
    case 'intelligence.budget':
      // The settings alone: no backlog, so no time is said.
      return <BudgetCard scope={scope} backlog={null} readAt={0} />;
    case 'intelligence.replay':
      return <ReplaySettingsCard scope={scope} />;
    case 'notifications.device':
      return <PushDevicesCard />;
    case 'notifications.email':
      return <MyEmailCard />;
    case 'notifications.delivery':
      return <DeliveryCards />;
    case 'notifications.health':
      return <HealthThresholdsCard scope={scope} />;
    case 'notifications.mail':
      return <MailServerCard />;
    case 'notifications.pushes':
      return <BreakTimeCard scope={scope} />;
    case 'time.box':
      return <TimeBoxCard scope={scope} />;
    case 'time.cameras':
      return <TimeCamerasCard scope={scope} />;
    case 'network.facts':
      return <NetworkFactsCard />;
    case 'network.public':
      return <PublicAddressCard scope={scope} />;
    case 'system.updates':
      return <UpdatesCard scope={scope} />;
    case 'system.logs':
      return <LogsCard scope={scope} />;
    case 'system.sessions':
      return <SessionLimitsCard scope={scope} />;
    case 'modes.autotrack':
      return <ModeAutotrackCard />;
  }
}

/** The results' links to their cards' pages, in order. */
const resultLinks = (from: Element | null) =>
  Array.from(from?.querySelectorAll<HTMLElement>('[data-search-result]') ?? []);

/** Puts the focus on the first result's link; false when there is none. */
export function focusFirstResult(): boolean {
  const first = resultLinks(document.body)[0];
  first?.focus();
  return first !== undefined;
}

export interface SearchResultsProps {
  text: string;
  search: SettingsSearch;
  scope: SettingsScope;
  health: Health | null;
  /** The cameras, found by name: each leads to its panel in Settings › Cameras. */
  cameras?: readonly NamedCamera[];
  /** Goes to a card's page, to the row (`key`) it should focus. */
  onJump: (card: SearchCard, key: string | null) => void;
  /** Goes to the page of a result that is not a card (a camera's panel, Users & Access). */
  onOpen: (href: string) => void;
  /** Escape, or a suggested word chosen. */
  onQuery: (text: string) => void;
  /** Arrow up from the first result: back to the field. */
  onLeaveTop: () => void;
}

const NO_CAMERAS: readonly NamedCamera[] = [];

/** The count is announced once typing pauses this long, not at every key. */
export const ANNOUNCE_AFTER_MS = 400;

/** Fewer letters than this are not searched yet: a single letter finds nothing useful. */
const MIN_LETTERS = 2;

/**
 * The settings search's results: each matching card whole, as on its page and with its live
 * controls (they save like the page's, through the same save bar), the rows found lit and their
 * matched words marked. Up and down arrows move between the cards' links; Enter goes to the card
 * on its page. The count is announced once typing pauses.
 */
export function SearchResults({
  text,
  search,
  scope,
  health,
  cameras = NO_CAMERAS,
  onJump,
  onOpen,
  onQuery,
  onLeaveTop,
}: SearchResultsProps) {
  const { query, hits, searchedAs } = search;
  const { isAdmin } = usePermissions();
  const modules = useModules();
  const mark = useMemo(
    () =>
      (label: string): ReactNode =>
        markSegments(label, query).map((segment, index) =>
          segment.hit ? <HitMark key={index}>{segment.text}</HitMark> : segment.text,
        ),
    [query],
  );
  const shown = text.trim();
  const typing = shown.length < MIN_LETTERS;
  // The cameras found by name, then things a camera's panel has (its stream settings): found
  // beside the cards, not among them.
  const actions = useMemo(
    () =>
      typing
        ? []
        : [...matchCameras(query, cameras), ...matchActions(query)].filter(
            (a) => isAdmin || !isAdminOnlyHref(a.href),
          ),
    [typing, query, cameras, isAdmin],
  );
  const onlyCameras = actions.every((action) => action.id.startsWith('camera:'));
  const status = typing
    ? null
    : hits.length === 0 && actions.length > 0
      ? `${actions.length} ${
          onlyCameras
            ? actions.length === 1
              ? 'camera matches'
              : 'cameras match'
            : actions.length === 1
              ? 'setting matches'
              : 'settings match'
        } “${shown}”.`
      : hits.length === 0
        ? `No settings match “${shown}”.`
        : `${hits.length} ${hits.length === 1 ? 'section matches' : 'sections match'} “${
            searchedAs ?? shown
          }”.`;
  const [spoken, setSpoken] = useState<string | null>(null);
  useEffect(() => {
    const timer = setTimeout(() => {
      setSpoken(status);
    }, ANNOUNCE_AFTER_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [status]);

  function onLinkKey(event: KeyboardEvent<HTMLAnchorElement>) {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    const links = resultLinks(event.currentTarget.closest('ul'));
    const at = links.indexOf(event.currentTarget);
    if (event.key === 'ArrowDown') links[at + 1]?.focus();
    else if (at <= 0) onLeaveTop();
    else links[at - 1]?.focus();
  }

  return (
    // Escape anywhere in the results closes the search. A React handler, so that a control
    // inside that handles Escape itself and stops it (an open (i) tip) keeps the search open.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      className={styles.results}
      onKeyDown={(event) => {
        if (event.key !== 'Escape' || event.defaultPrevented) return;
        event.preventDefault();
        onQuery('');
      }}
    >
      <Status className={hits.length === 0 ? 'sr-only' : styles.resultCount}>{spoken}</Status>
      {searchedAs !== null && hits.length > 0 && (
        <p className={styles.searchedAs}>
          Showing results for: <strong>{searchedAs}</strong>
        </p>
      )}
      {typing ? (
        <p className={styles.noMatchHint}>Keep typing to search the settings.</p>
      ) : hits.length === 0 && actions.length === 0 ? (
        <div className={styles.noMatch}>
          <p className={styles.noMatchTitle}>No settings match “{shown}”</p>
          <p className={styles.noMatchHint}>
            Try other words, such as{' '}
            {SUGGESTIONS.map((word, index) => (
              <span key={word}>
                <Button
                  variant="link"
                  onClick={() => {
                    onQuery(word);
                  }}
                >
                  {word}
                </Button>
                {index < SUGGESTIONS.length - 2
                  ? ', '
                  : index === SUGGESTIONS.length - 2
                    ? ' or '
                    : '.'}
              </span>
            ))}
          </p>
        </div>
      ) : (
        <>
          {/* Once over the cards, not in each: they are forms of the one layer. */}
          {hits.length > 0 && <UnreadableWarning scope={scope} />}
          {hits.length > 0 && (
            <ul className={styles.resultList} aria-label="Settings found">
              {hits.map((hit) => {
                const card = searchCardOf(hit.card, modules);
                const highlight: RowHighlight = { rows: highlightKeys(hit.rows), mark };
                const view = <CardView id={card.id} scope={scope} health={health} />;
                return (
                  <li key={card.id} className={styles.result}>
                    <a
                      href={card.href}
                      className={styles.resultLink}
                      data-search-result=""
                      onKeyDown={onLinkKey}
                      onClick={(event) => {
                        event.preventDefault();
                        onJump(card, hit.rows[0] ?? null);
                      }}
                    >
                      <span>{cardPlace(card)}</span>
                      <Icon icon={ArrowRight} size="sm" />
                    </a>
                    <RowHighlightContext value={highlight}>
                      {card.id === 'general.theme' ? (
                        view
                      ) : (
                        <SectionForm scope={scope} name={cardPlace(card)} warnUnreadable={false}>
                          {view}
                        </SectionForm>
                      )}
                    </RowHighlightContext>
                  </li>
                );
              })}
            </ul>
          )}
          <ActionResults actions={actions} onLinkKey={onLinkKey} onOpen={onOpen} />
        </>
      )}
    </div>
  );
}
