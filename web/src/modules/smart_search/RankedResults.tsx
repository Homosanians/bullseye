import { Search as SearchIcon } from 'lucide-react';
import { searchRefusalOf } from '../../screens/search/searchRefusal';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { ApiClient } from '../../api/client';
import {
  SMART_SEARCH_TEXT_MAX,
  type SmartSearchAnswer,
  type SmartSearchChip,
  type SmartSearchRequest,
} from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { modelLibraryHref } from '../../screens/settings/intelligenceHrefs';
import settingsStyles from '../../screens/settings/settings.module.css';
import { activeReindex, reindexPercent, useReindexState } from '../reindexProgress';
import { Chip } from '../../components/Chip';
import { Collapsible } from '../../components/Collapsible';
import { Icon } from '../../components/Icon';
import { LoadFailure } from '../../components/LoadFailure';
import { TitleCount } from '../../components/TitleCount';
import { ResultsSkeleton } from '../../screens/search/EventResults';
import { ResultCard } from '../../screens/search/ResultCard';
import { ResultRow } from '../../screens/search/ResultRow';
import searchStyles from '../../screens/search/search.module.css';
import { formatDateTime } from '../../time/boxTime';
import type { RankedResultsProps } from '../searchFilters';
import { ReasonLine } from './ReasonLine';
import { durationWords } from '../../screens/search/searchWords';
import { SceneCard, useSceneWhat } from './SceneCard';
import { SimilarChip } from './SimilarChip';
import manifest from './manifest.json';
import { hitOfItem, isRanked } from './reasonWords';
import styles from './smart_search.module.css';

/** One page of the ranked answer: as many as the feed's page. */
const LIMIT = 50;

/** How many spans not searched are shown before the rest fold away, so the results stay the page. */
const NOT_SEARCHED_SHOWN = 5;

type Read =
  | { key: string; state: 'loading' }
  | { key: string; state: 'ready'; answer: SmartSearchAnswer }
  | { key: string; state: 'failed'; error: unknown; gone: Gone };

/** What a search by an example found missing: its object, its saved filter, or neither. */
type Gone = 'object' | 'filter' | null;

/**
 * A 404 of a search by an example is its object's or its saved filter's: with no filter asked it is
 * the object's, and otherwise the object is asked after.
 */
async function goneOf(api: ApiClient, asked: SmartSearchRequest, error: unknown): Promise<Gone> {
  if (asked.similarTo === undefined || !(error instanceof ApiError) || error.status !== 404) {
    return null;
  }
  if (asked.filter === undefined) return 'object';
  try {
    await api.getSmartSearchObject(asked.similarTo);
    return 'filter';
  } catch {
    return 'object';
  }
}

/**
 * Search's ranked results: a sentence, or a saved filter's attributes, asked of
 * `POST smart-search/search`. One result per object (its read folded in), best first, each with
 * its reason in a word and a score; scenes as `SceneCard`s. The sentence's camera, zone and day
 * words are chips above, each removable (it then stays in the sentence). A sentence that could not
 * be read is said in a `Callout`, and the other filters' answer stays, newest first and unranked.
 * The spans not searched are named under the list.
 */
export function RankedResults({
  search,
  onSearchChange,
  query,
  view,
  cameraName,
  mayPlay,
  selectedId,
  onOpen,
  onShown,
}: RankedResultsProps) {
  const { t } = useTranslation('smart_search');
  const api = useApi();
  // A switch of the set reindexes the kept footage: until it is done, older hours are not found by a sentence.
  // An administrator sees how far it has gone; anyone else, from the search's own answer, that some may be missing.
  const reindexing = activeReindex(useReindexState().runs, manifest.id);
  const similarTo = search.similar ?? '';
  const request = useMemo<SmartSearchRequest>(
    () => ({
      // An object searched by takes the sentence's place: the box takes one or the other.
      ...(similarTo !== ''
        ? { similarTo, ...(search.anyLabel === true ? { anyLabel: true } : {}) }
        : {
            ...((search.describe ?? '') === '' ? {} : { text: search.describe }),
            ...((search.keep ?? []).length === 0 ? {} : { keep: [...(search.keep ?? [])] }),
          }),
      ...(query.from === undefined ? {} : { from: query.from }),
      to: query.to,
      ...(query.cameras.length === 0 ? {} : { cameras: [...query.cameras] }),
      ...(query.types.length === 0 ? {} : { types: [...query.types] }),
      ...(query.filter === undefined ? {} : { filter: query.filter }),
      limit: LIMIT,
    }),
    [search.describe, search.keep, similarTo, search.anyLabel, query],
  );
  const key = JSON.stringify(request);
  const [attempt, setAttempt] = useState(0);
  const [read, setRead] = useState<Read>({ key, state: 'loading' });
  useEffect(() => {
    let live = true;
    const asked = JSON.parse(key) as SmartSearchRequest;
    api.smartSearch(asked).then(
      (answer) => {
        if (live) setRead({ key, state: 'ready', answer });
      },
      (error: unknown) => {
        void goneOf(api, asked, error).then((gone) => {
          if (live) setRead({ key, state: 'failed', error, gone });
        });
      },
    );
    return () => {
      live = false;
    };
  }, [api, key, attempt]);

  const answer = read.key === key && read.state === 'ready' ? read.answer : null;
  const hits = useMemo(
    () => (answer?.items ?? []).map((item) => hitOfItem(item, mayPlay)),
    [answer, mayPlay],
  );
  const sceneWhat = useSceneWhat();
  useEffect(() => {
    const items = answer?.items ?? [];
    onShown(
      hits.map((hit, index) => {
        const item = items[index];
        // A scene is no detector's event: the player and its details say it in the module's words.
        return item?.kind === 'scene'
          ? {
              hit,
              what: sceneWhat(item),
              length: durationWords(Date.parse(item.from), Date.parse(item.to)),
              play: hitOfItem(item, mayPlay, { clip: true }),
            }
          : { hit };
      }),
    );
  }, [answer, hits, mayPlay, onShown, sceneWhat]);

  const keep = (chip: SmartSearchChip) => {
    onSearchChange({ ...search, keep: [...(search.keep ?? []), chip.phrase] });
  };

  const stopSimilar = () => {
    const rest = { ...search };
    delete rest.similar;
    delete rest.anyLabel;
    onSearchChange(rest);
  };
  const setAnyLabel = (next: boolean) => {
    const rest = { ...search };
    delete rest.anyLabel;
    onSearchChange(next ? { ...rest, anyLabel: true } : rest);
  };

  // The object searched by is gone or hidden (the box says the same of both), or the saved filter is.
  if (read.state === 'failed' && read.key === key && read.gone !== null) {
    return (
      <div className={styles.ranked}>
        <SimilarChip
          source={null}
          gone={read.gone === 'object'}
          cameraName={cameraName}
          onRemove={stopSimilar}
        />
        <div role="status">
          <Callout tone="warning">
            {read.gone === 'object' ? t('similar.gone') : t('similar.filterGone')}
          </Callout>
        </div>
      </div>
    );
  }

  if (read.state === 'failed' && read.key === key) {
    const retry = () => {
      setAttempt((last) => last + 1);
    };
    // Words the box refused (more than it takes, from an address made elsewhere) would be refused again:
    // their way on is taking them out of the search, as a plate's is.
    const refused = searchRefusalOf(read.error) === 'text';
    const clearWords = () => {
      const rest = { ...search };
      delete rest.describe;
      delete rest.keep;
      onSearchChange(rest);
    };
    return (
      <LoadFailure error={read.error} onRetry={retry}>
        {/* One plain sentence and one way on (patterns/events.md, The results): never the box's own words. */}
        <div className={searchStyles.state} role="alert">
          <Callout
            tone="danger"
            action={
              <Button
                variant="link"
                className={searchStyles.touch}
                onClick={refused ? clearWords : retry}
              >
                {refused ? t('search.clearWords') : t('search.tryAgain')}
              </Button>
            }
          >
            {refused
              ? t('search.wordsRefused', { max: SMART_SEARCH_TEXT_MAX })
              : t('search.failed')}
          </Callout>
        </div>
      </LoadFailure>
    );
  }
  if (answer === null) {
    return <ResultsSkeleton view={view} />;
  }

  const notSearchedLine = (span: SmartSearchAnswer['notSearched'][number]) => (
    <li key={`${span.cameraId}:${span.why}:${span.from}`}>
      {t('search.notSearched', {
        camera: cameraName(span.cameraId),
        from: formatDateTime(span.from),
        to: formatDateTime(span.to),
        why: span.why,
      })}
    </li>
  );
  const chips = answer.chips ?? [];
  const ranked = answer.textNotRead === null && answer.items.some(isRanked);
  const similar = answer.similar ?? null;
  if (similar !== null && similar.notComparable !== null) {
    return (
      <div className={styles.ranked}>
        <SimilarChip source={similar} cameraName={cameraName} onRemove={stopSimilar} />
        <div role="status">
          <Callout tone="warning">
            {t('similar.notComparable', { why: similar.notComparable })}
          </Callout>
        </div>
      </div>
    );
  }
  // Only here can a search by an example find more: the link already opens any time, with no filter.
  const limitedToLabel = similar !== null && similar.label !== null && search.anyLabel !== true;
  return (
    <div className={styles.ranked}>
      {similar !== null && (
        <SimilarChip
          source={similar}
          cameraName={cameraName}
          onRemove={stopSimilar}
          anyLabel={search.anyLabel === true}
          onAnyLabel={setAnyLabel}
        />
      )}
      {chips.length > 0 && (
        <ul className={styles.rankedChips} aria-label={t('search.chips')}>
          {chips.map((chip) => (
            <li key={`${chip.kind}:${chip.phrase}`}>
              <Chip
                label={
                  chip.kind === 'camera' && chip.id !== null
                    ? t('search.chipCamera', { name: cameraName(chip.id) })
                    : chip.phrase
                }
                onRemove={() => {
                  keep(chip);
                }}
              />
            </li>
          ))}
        </ul>
      )}
      {answer.textNotRead === 'model_missing' ? (
        // Its fix is ours to offer: one warning, the way to the model library at the family missing.
        <div role="status">
          <Callout
            tone="warning"
            action={
              <ActionLinks divided={false}>
                <a href={modelLibraryHref(answer.missingFamily)} className={settingsStyles.link}>
                  {t('search.installTextModel')}
                </a>
              </ActionLinks>
            }
          >
            {t('search.textModelMissing')}
          </Callout>
        </div>
      ) : (
        answer.textNotRead !== null && (
          <div role="status">
            <Callout tone="warning">{t('search.notRead', { why: answer.textNotRead })}</Callout>
          </div>
        )
      )}
      {reindexing.length > 0 ? (
        <Callout tone="info">
          {t('search.reindexing', { percent: reindexPercent(reindexing) })}
        </Callout>
      ) : (
        answer.reindexing === true && <Callout tone="info">{t('search.reindexingSome')}</Callout>
      )}
      <p className={searchStyles.resultsHead}>
        <TitleCount title={t('search.results')} count={answer.items.length} />
        {answer.items.length > 0 && (
          <span className={styles.rankedOrder}>
            {ranked ? t('search.bestFirst') : t('search.newestFirst')}
          </span>
        )}
      </p>
      {answer.items.length === 0 ? (
        <div className={searchStyles.state}>
          <Icon icon={SearchIcon} className={searchStyles.stateIcon} />
          <p className={searchStyles.stateTitle}>
            {similar === null ? t('search.none') : t('similar.none')}
          </p>
          <p className={searchStyles.stateText}>
            {similar === null
              ? t('search.noneHint')
              : limitedToLabel
                ? t('similar.noneLabelHint')
                : t('similar.noneHint')}
          </p>
          {limitedToLabel && (
            <Button
              className={searchStyles.touch}
              onClick={() => {
                setAnyLabel(true);
              }}
            >
              {t('similar.searchAllKinds')}
            </Button>
          )}
        </div>
      ) : (
        <ul className={view === 'grid' ? searchStyles.grid : searchStyles.rows}>
          {answer.items.map((item, index) => {
            const hit = hits[index];
            if (hit === undefined) return null;
            const name = cameraName(item.cameraId);
            const selected = hit.event.id === selectedId;
            if (item.kind === 'scene') {
              return (
                <SceneCard
                  key={`scene:${item.id}`}
                  item={item}
                  hit={hit}
                  view={view}
                  cameraName={name}
                  selected={selected}
                  onOpen={onOpen}
                />
              );
            }
            const Result = view === 'grid' ? ResultCard : ResultRow;
            return (
              <Result
                key={`event:${item.id}`}
                hit={hit}
                cameraName={name}
                onOpen={onOpen}
                tag={null}
                selected={selected}
                reason={<ReasonLine item={item} />}
              />
            );
          })}
        </ul>
      )}
      {answer.notSearched.length > 0 && (
        <section className={styles.notSearched} aria-label={t('search.notSearchedTitle')}>
          <h3 className={styles.notSearchedTitle}>{t('search.notSearchedTitle')}</h3>
          <ul className={styles.notSearchedList}>
            {answer.notSearched.slice(0, NOT_SEARCHED_SHOWN).map(notSearchedLine)}
          </ul>
          {answer.notSearched.length > NOT_SEARCHED_SHOWN && (
            <Collapsible
              variant="link"
              title={t('search.notSearchedMore', {
                count: answer.notSearched.length - NOT_SEARCHED_SHOWN,
              })}
            >
              <ul className={styles.notSearchedList}>
                {answer.notSearched.slice(NOT_SEARCHED_SHOWN).map(notSearchedLine)}
              </ul>
            </Collapsible>
          )}
        </section>
      )}
    </div>
  );
}
