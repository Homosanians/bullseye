import { ArrowRight } from 'lucide-react';
import { useEffect, useMemo, useRef, type KeyboardEvent, type ReactNode } from 'react';
import type { Health } from '../../../api/types';
import { Button } from '../../../components/Button';
import { Icon } from '../../../components/Icon';
import { RowHighlightContext, type RowHighlight } from '../../../components/SettingRow';
import { Status } from '../../../components/Status';
import { useTheme, type ThemeChoice } from '../../../theme';
import { SectionForm } from '../SectionForm';
import {
  GeneralPrivacyCard,
  LogsCard,
  RecordingAdvancedCard,
  RecordingEventsCard,
  RecordingMainCard,
  RetentionCard,
  SpaceCard,
  StorageAdvancedCard,
  ThemeCard,
} from '../sections';
import styles from '../settings.module.css';
import type { SettingsScope } from '../useSettingsScope';
import {
  buildIndex,
  CATALOG,
  cardPlace,
  highlightKeys,
  SEARCH_CARDS,
  type CardId,
  type SearchCard,
} from './catalog';
import { markSegments, parseQuery, type Query } from './match';
import { rankCards, type CardHit } from './rank';

/** At most this many cards: past it, more words are the better help. */
export const MAX_CARDS = 8;

/** Words to try when nothing matches, one per page. */
const SUGGESTIONS = ['disk', 'retention', 'audio', 'faces', 'theme'];

const THEME_WORDS: Record<ThemeChoice, string> = {
  system: 'Follow the system',
  light: 'Light',
  dark: 'Dark',
};

export interface SettingsSearch {
  query: Query;
  hits: CardHit<CardId>[];
}

/** The cards that match a query, best first, from the settings as they are now. */
export function useSettingsSearch(text: string, scope: SettingsScope): SettingsSearch {
  const { choice } = useTheme();
  const query = useMemo(() => parseQuery(text), [text]);
  const hits =
    scope.settings === null || query.words.length === 0
      ? []
      : rankCards(buildIndex(scope, { themeLabel: THEME_WORDS[choice] }), query, MAX_CARDS);
  return { query, hits };
}

/** The settings paths of the rows in these cards: the rows that are in the page while searching. */
export function pathsOf(hits: readonly CardHit<CardId>[]): Set<string> {
  const cards = new Set(hits.map((hit) => hit.card));
  return new Set(
    CATALOG.filter((entry) => cards.has(entry.card)).flatMap((entry) => [
      entry.key,
      ...(entry.alsoPaths ?? []),
    ]),
  );
}

/** One card, as on its page, with its live controls. */
function CardView({
  id,
  scope,
  health,
}: {
  id: CardId;
  scope: SettingsScope;
  health: Health | null;
}) {
  switch (id) {
    case 'general.theme':
      return <ThemeCard />;
    case 'general.privacy':
      return <GeneralPrivacyCard scope={scope} />;
    case 'recording.main':
      return <RecordingMainCard scope={scope} />;
    case 'recording.events':
      return <RecordingEventsCard scope={scope} />;
    case 'recording.advanced':
      return <RecordingAdvancedCard scope={scope} open />;
    case 'storage.space':
      return <SpaceCard scope={scope} health={health} />;
    case 'storage.advanced':
      return <StorageAdvancedCard scope={scope} open />;
    case 'retention.kept':
      return <RetentionCard scope={scope} />;
    case 'system.logs':
      return <LogsCard scope={scope} />;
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
  /** Goes to a card's page, to the row (`key`) it should focus. */
  onJump: (card: SearchCard, key: string | null) => void;
  /** Escape, or a suggested word chosen. */
  onQuery: (text: string) => void;
  /** Arrow up from the first result: back to the field. */
  onLeaveTop: () => void;
}

/**
 * The settings search's results: each matching card whole, as on its page and with its live
 * controls (they save like the page's, through the same save bar), the rows found lit and their
 * matched words marked. Up and down arrows move between the cards' links; Enter goes to the card
 * on its page. The count is announced.
 */
export function SearchResults({
  text,
  search,
  scope,
  health,
  onJump,
  onQuery,
  onLeaveTop,
}: SearchResultsProps) {
  const { query, hits } = search;
  const mark = useMemo(
    () =>
      (label: string): ReactNode =>
        markSegments(label, query).map((segment, index) =>
          segment.hit ? (
            <mark key={index} className={styles.hitWord}>
              {segment.text}
            </mark>
          ) : (
            segment.text
          ),
        ),
    [query],
  );
  const shown = text.trim();
  const status =
    hits.length === 0
      ? `No settings match “${shown}”.`
      : `${hits.length} ${hits.length === 1 ? 'section matches' : 'sections match'} “${shown}”.`;

  function onLinkKey(event: KeyboardEvent<HTMLAnchorElement>) {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    const links = resultLinks(event.currentTarget.closest('ul'));
    const at = links.indexOf(event.currentTarget);
    if (event.key === 'ArrowDown') links[at + 1]?.focus();
    else if (at <= 0) onLeaveTop();
    else links[at - 1]?.focus();
  }

  // Escape anywhere in the results closes the search; a tip or a list closes itself first.
  const root = useRef<HTMLDivElement>(null);
  const close = useRef(onQuery);
  useEffect(() => {
    close.current = onQuery;
  });
  useEffect(() => {
    const element = root.current;
    if (!element) return;
    function onKeyDown(event: globalThis.KeyboardEvent) {
      if (event.key !== 'Escape' || event.defaultPrevented) return;
      event.preventDefault();
      close.current('');
    }
    element.addEventListener('keydown', onKeyDown);
    return () => {
      element.removeEventListener('keydown', onKeyDown);
    };
  }, []);

  return (
    <div ref={root} className={styles.results}>
      <Status className={hits.length === 0 ? 'sr-only' : styles.resultCount}>{status}</Status>
      {hits.length === 0 ? (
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
        <ul className={styles.resultList} aria-label="Settings found">
          {hits.map((hit) => {
            const card = SEARCH_CARDS[hit.card];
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
                    <SectionForm scope={scope} name={cardPlace(card)}>
                      {view}
                    </SectionForm>
                  )}
                </RowHighlightContext>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
