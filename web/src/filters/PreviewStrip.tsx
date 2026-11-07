import { useState } from 'react';
import type { EventHit, FilterPreview, FilterPreviewRow } from '../api/types';
import { Button } from '../components/Button';
import { QuickPlayer } from '../screens/search/QuickPlayer';
import { ResultCard } from '../screens/search/ResultCard';
import { kindTag } from '../screens/search/searchWords';
import { previewWords, type PreviewState } from './useFilterPreview';
import styles from './filters.module.css';

/** The newest matches shown under the count. */
export const STRIP_MAX = 6;

/** A preview row as a result, for the Events results' own card. */
export function hitOfPreviewRow(row: FilterPreviewRow): EventHit {
  return {
    event: {
      id: row.eventId,
      source: row.source,
      kind: row.kind,
      cameraId: row.cameraId,
      severity: 'info',
      start: row.at,
      // An older box sends no end: the event is taken as still going on.
      end: row.end ?? null,
      message: '',
    },
    details: { rule: null, objectClass: row.label, confidence: null, timeSource: null },
    footage: row.cameraId === null ? 'unknown' : 'available',
    // The camera's own rolls, as a search result has them; an older box sends none (the built-in ones).
    ...(row.preRollMs === undefined ? {} : { preRollMs: row.preRollMs }),
    ...(row.postRollMs === undefined ? {} : { postRollMs: row.postRollMs }),
  };
}

/**
 * The preview: the count as a
 * headline, "Would have matched 46 times in the last 24 h", over a strip of the newest matches as
 * the Events results' cards (their picture, time chip and camera); a card opens the player. A
 * skeleton while it is counted, a calm line when the box is busy, and "No matches in the last
 * 24 h" when there are none.
 */
export function PreviewStrip({
  state,
  cameraName,
  compact = false,
  onOpen,
}: {
  state: PreviewState;
  cameraName: (id: string) => string;
  /** One quiet line under the editor's name; its cards are `onOpen`'s panel. */
  compact?: boolean;
  onOpen?: () => void;
}) {
  const [open, setOpen] = useState<EventHit | null>(null);
  const preview: FilterPreview | null =
    state.status === 'ready'
      ? state.preview
      : state.status === 'loading' || state.status === 'busy'
        ? state.last
        : null;
  const hits = (preview?.rows ?? []).slice(0, STRIP_MAX).map(hitOfPreviewRow);
  const nameOf = (hit: EventHit) =>
    hit.event.cameraId === null ? 'The server' : cameraName(hit.event.cameraId);
  const line =
    state.status === 'ready' && state.preview.count === 0
      ? 'No matches in the last 24 h'
      : previewWords(state);
  if (compact) {
    return (
      <p className={styles.filtersPreviewLine}>
        <span role="status">{line}</span>
        {onOpen !== undefined && hits.length > 0 && (
          <Button variant="link" onClick={onOpen}>
            See the matches
          </Button>
        )}
      </p>
    );
  }
  return (
    <section className={styles.filtersPreviewStrip} aria-label="Preview">
      <p role="status" className={styles.filtersPreview}>
        {state.status === 'ready' && state.preview.count === 0
          ? 'No matches in the last 24 h'
          : previewWords(state)}
      </p>
      {state.status === 'loading' && preview === null ? (
        <ul className={styles.filtersStrip} aria-hidden="true">
          {[0, 1, 2].map((at) => (
            <li key={at} className={styles.filtersStripSkeleton} />
          ))}
        </ul>
      ) : (
        hits.length > 0 && (
          <ul className={styles.filtersStrip} aria-label="Newest matches">
            {hits.map((hit) => (
              // The card is its own list item, as in the results.
              <ResultCard
                key={hit.event.id}
                hit={hit}
                cameraName={nameOf(hit)}
                tag={kindTag(hit.event.source)}
                onOpen={setOpen}
              />
            ))}
          </ul>
        )
      )}
      {open !== null && (
        <QuickPlayer
          hit={open}
          cameraName={nameOf(open)}
          tag={kindTag(open.event.source)}
          onClose={() => {
            setOpen(null);
          }}
        />
      )}
    </section>
  );
}
