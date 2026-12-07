import { Search as SearchIcon } from 'lucide-react';
import { useEffect, useLayoutEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import type { EventHit, FeedShow } from '../../api/types';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { TitleCount, countOf } from '../../components/TitleCount';
import { cx } from '../../components/cx';
import { isRouteMissing } from '../coverageServed';
import { ZoneClock } from '../zoneClock';
import { Callout } from '../../components/Callout';
import { searchModuleOff, searchRefusalOf, type SearchRefusal } from './searchRefusal';
import { ActionLinks } from '../../components/ActionLinks';
import { useModules } from '../../modules/useModules';
import { intelligenceTabHref } from '../settings/intelligenceTabs';
import settingsStyles from '../settings/settings.module.css';
import { LoadFailure, Unreachable } from '../../components/LoadFailure';
import { useConnectionState } from '../../api/connection';
import { ResultCard } from './ResultCard';
import { ResultRow } from './ResultRow';
import type { EventSearch } from './useEventSearch';
import styles from './search.module.css';

export type ResultsView = 'list' | 'grid';

const dayFormats = new Map<string, Intl.DateTimeFormat>();
function dayFormat(zone: string, options: Intl.DateTimeFormatOptions, tag: string) {
  const key = `${zone}|${tag}`;
  let format = dayFormats.get(key);
  if (format === undefined) {
    format = new Intl.DateTimeFormat('en-US', { timeZone: zone, ...options });
    dayFormats.set(key, format);
  }
  return format;
}

const part = (parts: Intl.DateTimeFormatPart[], type: string) =>
  parts.find((candidate) => candidate.type === type)?.value ?? '';

/** The day of a moment in `zone`, as a sortable `2026-10-22`. */
export function dayKeyOf(ms: number, zone: string): string {
  const parts = dayFormat(
    zone,
    { year: 'numeric', month: '2-digit', day: '2-digit' },
    'key',
  ).formatToParts(ms);
  return `${part(parts, 'year')}-${part(parts, 'month')}-${part(parts, 'day')}`;
}

/** "Today", "Yesterday", "Wed 22 Oct" (with the year when it is not this year's), in `zone`. */
export function dayHeading(ms: number, now: number, zone: string): string {
  const key = dayKeyOf(ms, zone);
  if (key === dayKeyOf(now, zone)) return 'Today';
  // The moment just before today began is in yesterday, whatever hour the clocks changed.
  if (key === dayKeyOf(new ZoneClock(zone).startOfDay(now) - 1, zone)) return 'Yesterday';
  const parts = dayFormat(
    zone,
    { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' },
    'heading',
  ).formatToParts(ms);
  const text = `${part(parts, 'weekday')} ${part(parts, 'day')} ${part(parts, 'month')}`;
  return key.slice(0, 4) === dayKeyOf(now, zone).slice(0, 4)
    ? text
    : `${text} ${part(parts, 'year')}`;
}

interface Day {
  key: string;
  heading: string;
  hits: EventHit[];
}

/**
 * The results in runs of one day, newest day first. Critical alerts (Search's Alerts, which the
 * feed lists critical first) head them under "Critical", as in the feed; each day is listed once.
 */
export function daysOf(hits: readonly EventHit[], now: number, zone: string): Day[] {
  const critical: Day = { key: 'critical', heading: 'Critical', hits: [] };
  const days = new Map<string, Day>();
  for (const hit of hits) {
    if (hit.urgency === 'critical') {
      critical.hits.push(hit);
      continue;
    }
    const start = Date.parse(hit.event.start);
    const key = dayKeyOf(start, zone);
    const day = days.get(key);
    if (day) day.hits.push(hit);
    else days.set(key, { key, heading: dayHeading(start, now, zone), hits: [hit] });
  }
  const byDay = [...days.values()].sort((a, b) => b.key.localeCompare(a.key));
  return critical.hits.length > 0 ? [critical, ...byDay] : byDay;
}

/** The first result in view, and its top on the screen. */
interface Anchor {
  id: string;
  top: number;
}

/** The nearest box around the list that scrolls. */
function scrollerOf(element: HTMLElement): HTMLElement | null {
  for (let box = element.parentElement; box !== null; box = box.parentElement) {
    const { overflowY } = getComputedStyle(box);
    if (overflowY === 'auto' || overflowY === 'scroll') return box;
  }
  return null;
}

const resultsOf = (element: HTMLElement) => [
  ...element.querySelectorAll<HTMLElement>('[data-event-id]'),
];

function anchorOf(element: HTMLElement, scroller: HTMLElement): Anchor | null {
  const edge = scroller.getBoundingClientRect().top;
  for (const result of resultsOf(element)) {
    const box = result.getBoundingClientRect();
    if (box.bottom > edge && result.dataset.eventId !== undefined) {
      return { id: result.dataset.eventId, top: box.top };
    }
  }
  return null;
}

export interface EventResultsProps {
  search: EventSearch;
  view: ResultsView;
  zone: string;
  now: number;
  cameraName: (id: string | null) => string;
  onOpen: (hit: EventHit) => void;
  /** The tag after a result's kind: "Camera status", "Server", or null for the camera's alarms. */
  tagOf: (hit: EventHit) => string | null;
  /** Every event type was cleared: say so instead of searching. */
  noTypes?: boolean;
  /** Every camera was cleared: say so instead of searching. */
  noCameras?: boolean;
  /** What is listed: Alerts in the accent colour, Detections muted. */
  show?: FeedShow;
  /** The result playing in the Events page's player pane; marked `aria-current`. */
  selectedId?: string | null;
  /** Takes out of the search what Bullseye refused to search by (`searchRefusalOf`), which then runs again. */
  onClearRefused?: (refused: SearchRefusal) => void;
}

/** How many rows (or cards) the skeleton of a search draws: about a screen's worth. */
const SKELETON_RESULTS = 8;

/**
 * The results while the first page is on its way: the count line, a day heading, and rows (or
 * cards) in the shape of a result, picture and lines, so nothing jumps when they come.
 */
export function ResultsSkeleton({ view }: { view: ResultsView }) {
  const { t } = useTranslation('core');
  const results = Array.from({ length: SKELETON_RESULTS }, (_, at) => at);
  return (
    <SkeletonGroup label={t('search.results')}>
      <Skeleton width={90} className={styles.skeletonCount} />
      <Skeleton width={120} className={styles.skeletonHeading} />
      <ul className={view === 'grid' ? styles.grid : styles.rows}>
        {results.map((at) =>
          view === 'grid' ? (
            <li key={at} className={styles.card}>
              <Skeleton shape="block" width="100%" className={styles.skeletonPicture} />
              <Skeleton width="70%" className={styles.skeletonCardLine} />
              <Skeleton width="45%" />
            </li>
          ) : (
            <li key={at} className={cx(styles.row, styles.skeletonRow)}>
              <Skeleton shape="block" width={96} height={54} />
              <span className={styles.rowText}>
                <Skeleton width={at % 2 === 0 ? '40%' : '30%'} />
                <Skeleton width={at % 2 === 0 ? '25%' : '35%'} />
                <Skeleton width="20%" />
              </span>
            </li>
          ),
        )}
      </ul>
    </SkeletonGroup>
  );
}

/** The results of a search: the count, the days, the pages and the words for an empty or failed search. */
export function EventResults({
  search,
  view,
  zone,
  now,
  cameraName,
  onOpen,
  tagOf,
  noTypes = false,
  noCameras = false,
  show = 'all',
  selectedId = null,
  onClearRefused,
}: EventResultsProps) {
  const { t } = useTranslation('core');
  const modules = useModules();
  const sentinel = useRef<HTMLDivElement>(null);
  const { more, hasMore, loadingMore, moreError, items } = search;
  const loaded = items.length;

  // New results go in above what the person is looking at: once scrolled down, the first result
  // in view stays where it was (the scroll takes up what came in above it). At the top, the new
  // ones show there. Done here rather than by the browser's scroll anchoring, which not every
  // browser has.
  const list = useRef<HTMLDivElement>(null);
  const anchor = useRef<Anchor | null>(null);
  // The list is on the page (not one of the states below).
  const listed = !noTypes && !noCameras && search.status === 'ready';
  useLayoutEffect(() => {
    const element = list.current;
    const scroller = element === null ? null : scrollerOf(element);
    if (element === null || scroller === null) return;
    const was = anchor.current;
    if (was !== null && scroller.scrollTop > 0) {
      const now = resultsOf(element).find((result) => result.dataset.eventId === was.id);
      const moved = now === undefined ? 0 : now.getBoundingClientRect().top - was.top;
      if (moved !== 0) scroller.scrollTop += moved;
    }
    anchor.current = anchorOf(element, scroller);
  }, [items]);
  useEffect(() => {
    const element = list.current;
    const scroller = element === null ? null : scrollerOf(element);
    if (element === null || scroller === null) return;
    const mark = () => {
      anchor.current = anchorOf(element, scroller);
    };
    scroller.addEventListener('scroll', mark, { passive: true });
    window.addEventListener('resize', mark);
    return () => {
      scroller.removeEventListener('scroll', mark);
      window.removeEventListener('resize', mark);
    };
  }, [listed]);

  // The next page loads when the end of the list comes into view; the button is the fallback.
  useEffect(() => {
    const element = sentinel.current;
    if (!element || !hasMore || loadingMore || moreError !== null) return;
    if (typeof IntersectionObserver === 'undefined') return;
    const watcher = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting)) more();
    });
    watcher.observe(element);
    return () => {
      watcher.disconnect();
    };
  }, [hasMore, loadingMore, moreError, more, loaded]);
  const { reachable } = useConnectionState();

  if (noTypes) {
    // Every event type was cleared: nothing is searched for, which is not the same as everything.
    return (
      <div className={styles.state} role="status">
        <Icon icon={SearchIcon} className={styles.stateIcon} />
        <p className={styles.stateTitle}>No event type selected</p>
        <p className={styles.stateText}>Select at least one event type to see results.</p>
      </div>
    );
  }
  if (noCameras) {
    // Every camera was cleared: as with the event types, nothing is searched for.
    return (
      <div className={styles.state} role="status">
        <Icon icon={SearchIcon} className={styles.stateIcon} />
        <p className={styles.stateTitle}>No camera chosen</p>
        <p className={styles.stateText}>Select at least one camera to see results.</p>
      </div>
    );
  }
  if (search.status === 'failed' && isRouteMissing(search.error)) {
    // A server older than the app: nothing failed, the feature is simply not there yet.
    return (
      <div className={styles.state} role="status">
        <Icon icon={SearchIcon} className={styles.stateIcon} />
        <p className={styles.stateTitle}>Search is not available</p>
        <p className={styles.stateText}>
          Update the server to search events. Live view and recordings are not affected.
        </p>
      </div>
    );
  }
  if (search.status === 'failed') {
    // One plain sentence and one way on (patterns/feedback.md, Error): a module the search needs that is
    // off is named, with the way to its tab; what Bullseye refused to search by is taken out of the search;
    // anything else is tried again. The box's own words are never shown.
    const off = searchModuleOff(search.error);
    const offName = off === null ? null : (modules.find((one) => one.id === off)?.name ?? null);
    if (off !== null && offName !== null) {
      return (
        <div className={styles.state} role="alert">
          <Callout
            tone="danger"
            action={
              <ActionLinks divided={false}>
                <a href={intelligenceTabHref(off)} className={settingsStyles.link}>
                  {t('search.switchModuleOn', { module: offName })}
                </a>
              </ActionLinks>
            }
          >
            {t('search.moduleOff', { module: offName })}
          </Callout>
        </div>
      );
    }
    const refused = onClearRefused === undefined ? null : searchRefusalOf(search.error);
    return (
      <LoadFailure error={search.error} onRetry={search.reload}>
        <div className={styles.state} role="alert">
          <Callout
            tone="danger"
            action={
              refused === null ? (
                <Button variant="link" className={styles.touch} onClick={search.reload}>
                  {t('search.tryAgain')}
                </Button>
              ) : (
                <Button
                  variant="link"
                  className={styles.touch}
                  onClick={() => {
                    onClearRefused?.(refused);
                  }}
                >
                  {t('search.clearPlate')}
                </Button>
              )
            }
          >
            {refused === null ? t('search.failed') : t('search.plateRefused')}
          </Callout>
        </div>
      </LoadFailure>
    );
  }
  if (search.status === 'loading' && !reachable) {
    // Waiting on a list the box cannot give now (the cameras): the connection state, not a skeleton forever.
    return <Unreachable onRetry={search.reload} />;
  }
  if (search.status === 'loading') {
    return <ResultsSkeleton view={view} />;
  }

  const days = daysOf(search.items, now, zone);
  const total = search.total;
  return (
    <>
      <div ref={list} className={search.stale ? styles.stale : undefined} aria-busy={search.stale}>
        <p className={styles.resultsHead}>
          <TitleCount
            title={t('search.results')}
            count={total === null ? countOf(loaded, hasMore) : countOf(total.count, total.more)}
          />
        </p>
        {loaded === 0 ? (
          <div className={styles.state}>
            <Icon icon={SearchIcon} className={styles.stateIcon} />
            <p className={styles.stateTitle}>No events match</p>
            <p className={styles.stateText}>Try a longer time range or fewer filters.</p>
          </div>
        ) : (
          <div className={styles.days} data-show={show}>
            {days.map((day) => (
              <section key={day.key} aria-label={day.heading} className={styles.day}>
                <h3 className={styles.dayHeading}>{day.heading}</h3>
                <ul className={view === 'grid' ? styles.grid : styles.rows}>
                  {day.hits.map((hit) =>
                    view === 'grid' ? (
                      <ResultCard
                        key={hit.event.id}
                        hit={hit}
                        cameraName={cameraName(hit.event.cameraId)}
                        onOpen={onOpen}
                        tag={tagOf(hit)}
                        fresh={search.fresh.has(hit.event.id)}
                        selected={hit.event.id === selectedId}
                      />
                    ) : (
                      <ResultRow
                        key={hit.event.id}
                        hit={hit}
                        cameraName={cameraName(hit.event.cameraId)}
                        onOpen={onOpen}
                        tag={tagOf(hit)}
                        fresh={search.fresh.has(hit.event.id)}
                        selected={hit.event.id === selectedId}
                      />
                    ),
                  )}
                </ul>
              </section>
            ))}
          </div>
        )}
      </div>
      <div ref={sentinel} className={styles.foot}>
        {moreError !== null && (
          <LoadFailure quiet error={moreError} onRetry={more}>
            <p role="alert" className={`${styles.message} ${styles.messageError}`}>
              Could not load more results.
            </p>
          </LoadFailure>
        )}
        {hasMore && (
          <Button className={styles.touch} onClick={more} waiting={loadingMore}>
            {moreError !== null ? 'Try again' : 'Load more'}
          </Button>
        )}
      </div>
    </>
  );
}
