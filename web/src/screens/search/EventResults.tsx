import { Search as SearchIcon } from 'lucide-react';
import { useEffect, useRef, type ReactNode } from 'react';
import type { EventHit } from '../../api/types';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import { isRouteMissing } from '../coverageServed';
import { ZoneClock } from '../zoneClock';
import { ErrorAlert } from '../ErrorAlert';
import { describeError } from '../errors';
import { ResultCard } from './ResultCard';
import { ResultRow } from './ResultRow';
import type { EventSearch } from './useEventSearch';
import { KEEP_MAX } from './useEventSearch';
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

/** The results, newest first, in runs of one day. */
export function daysOf(hits: readonly EventHit[], now: number, zone: string): Day[] {
  const days: Day[] = [];
  for (const hit of hits) {
    const start = Date.parse(hit.event.start);
    const key = dayKeyOf(start, zone);
    const last = days.at(-1);
    if (last?.key === key) last.hits.push(hit);
    else days.push({ key, heading: dayHeading(start, now, zone), hits: [hit] });
  }
  return days;
}

export function countWords(count: number, more: boolean): string {
  const text = count.toLocaleString('en-US');
  if (more) return `${text}+ results`;
  return count === 1 ? '1 result' : `${text} results`;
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
  /** Shown above the count: the banner of new results. */
  banner?: ReactNode;
  /** Every event type was cleared: say so instead of searching. */
  noTypes?: boolean;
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
  banner,
  noTypes = false,
}: EventResultsProps) {
  const sentinel = useRef<HTMLDivElement>(null);
  const { more, hasMore, loadingMore, moreError } = search;
  const loaded = search.items.length;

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

  if (noTypes) {
    // Every event type was cleared: nothing is searched for, which is not the same as everything.
    return (
      <div className={styles.state} role="status">
        <Icon icon={SearchIcon} className={styles.stateIcon} />
        <p className={styles.stateTitle}>No event type chosen</p>
        <p className={styles.stateText}>Choose at least one under Event type to see results.</p>
      </div>
    );
  }
  if (search.status === 'failed' && isRouteMissing(search.error)) {
    // A server older than the app: nothing failed, the feature is simply not there yet.
    return (
      <div className={styles.state} role="status">
        <Icon icon={SearchIcon} className={styles.stateIcon} />
        <p className={styles.stateTitle}>Search arrives with the next server update</p>
        <p className={styles.stateText}>
          This server cannot search events yet. Live view and recordings work as before.
        </p>
      </div>
    );
  }
  if (search.status === 'failed') {
    return (
      <div className={styles.state}>
        <ErrorAlert className={styles.stateError}>
          {`The search could not be run. ${describeError(search.error).title}.`}
        </ErrorAlert>
        <Button className={styles.touch} onClick={search.reload}>
          Try again
        </Button>
      </div>
    );
  }
  if (search.status === 'loading') {
    return (
      <>
        {banner}
        {/* In the same place as the empty and failed states, so nothing jumps when one follows. */}
        <div className={styles.state}>
          <Status className={styles.stateText}>Searching…</Status>
        </div>
      </>
    );
  }

  const days = daysOf(search.items, now, zone);
  const total = search.total;
  return (
    <>
      {banner}
      <div className={search.stale ? styles.stale : undefined} aria-busy={search.stale}>
        <p className={styles.count}>
          {total === null ? countWords(loaded, hasMore) : countWords(total.count, total.more)}
        </p>
        {loaded === 0 ? (
          <div className={styles.state}>
            <Icon icon={SearchIcon} className={styles.stateIcon} />
            <p className={styles.stateTitle}>No events match</p>
            <p className={styles.stateText}>Try a longer time range or fewer filters.</p>
          </div>
        ) : (
          <div className={styles.days}>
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
                      />
                    ) : (
                      <ResultRow
                        key={hit.event.id}
                        hit={hit}
                        cameraName={cameraName(hit.event.cameraId)}
                        onOpen={onOpen}
                        tag={tagOf(hit)}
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
          <p role="alert" className={`${styles.message} ${styles.messageError}`}>
            More could not be loaded. {describeError(moreError).title}.
          </p>
        )}
        {hasMore && (
          <Button className={styles.touch} onClick={more} disabled={loadingMore}>
            {loadingMore ? 'Loading…' : moreError !== null ? 'Try again' : 'Load more'}
          </Button>
        )}
        {search.capped && (
          <p className={styles.message}>
            {String(KEEP_MAX)} shown. Narrow the time or the filters to see the rest.
          </p>
        )}
      </div>
    </>
  );
}
