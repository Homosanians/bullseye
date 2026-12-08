import type { BoxEventModel } from '../../api/types';
import { ToggleChip } from '../../components/ToggleChip';
import { EventGlyph } from '../../events/EventGlyph';
import { DRAWN_SOURCES, isDrawnSource, kindLook, knownKinds } from '../../events/eventKinds';
import { compareKinds } from '../../events/eventWords';
import styles from './kindChips.module.css';

/** The most kinds a phone's head row offers as chips: the rest are in the filter after them. */
export const MOST_KIND_CHIPS = 3;

/** Each kind steps aside where the row is too narrow for it (`kindChips.module.css`). */
const RANK_CLASS = [styles.first, styles.second, styles.third];

const pairKey = (source: string, kind: string) => `${source}|${kind}`;

/** Every source and kind the filter offers (as `EventMarksMenu` lists them), as the filter's keys. */
function offered(events: readonly BoxEventModel[]): { source: string; kind: string }[] {
  return DRAWN_SOURCES.flatMap((source) => {
    const seen = events.filter((event) => event.source === source).map((event) => event.kind);
    return [...new Set([...knownKinds(source), ...seen])].map((kind) => ({ source, kind }));
  });
}

/**
 * What the filter should hide for the kinds picked (null: nothing picked, every kind shows), in
 * the filter's own keys: one per source and kind, never a whole source.
 */
function hiddenFor(
  picked: ReadonlySet<string> | null,
  events: readonly BoxEventModel[],
): Set<string> {
  if (picked === null || picked.size === 0) return new Set();
  return new Set(
    offered(events)
      .filter((pair) => !picked.has(pair.kind))
      .map((pair) => pairKey(pair.source, pair.kind)),
  );
}

/**
 * The kinds of a phone's head row (2026-12-08): "All", then the kinds that have events, most
 * frequent first and at most `MOST_KIND_CHIPS` of them, each a `ToggleChip` with the kind's
 * pictogram. They set the scroller's one event filter (`useMarkFilter`), the same one the menu after
 * them (`EventMarksMenu`) sets in full: a kind picked shows that kind alone, another picked joins
 * it, and All (or the last kind let go) shows every kind again.
 */
export function KindChips({
  hidden,
  onToggle,
  events,
}: {
  hidden: ReadonlySet<string>;
  onToggle: (key: string) => void;
  events: readonly BoxEventModel[];
}) {
  const drawn = events.filter((event) => isDrawnSource(event.source));
  const counts = new Map<string, number>();
  for (const event of drawn) counts.set(event.kind, (counts.get(event.kind) ?? 0) + 1);
  // The source a kind came from most: its glyph's fill.
  const lookOf = (kind: string) => {
    const from = new Map<string, number>();
    for (const event of drawn)
      if (event.kind === kind) from.set(event.source, (from.get(event.source) ?? 0) + 1);
    const [source] = [...from].sort((a, b) => b[1] - a[1])[0] ?? [DRAWN_SOURCES[0]];
    return kindLook(source, kind);
  };
  const kinds = [...counts]
    .sort((a, b) => b[1] - a[1] || compareKinds({ kind: a[0] }, { kind: b[0] }))
    .slice(0, MOST_KIND_CHIPS)
    .map(([kind]) => kind);
  const shows = (source: string, kind: string) =>
    !hidden.has(source) && !hidden.has(pairKey(source, kind));
  // A kind is shown while one of its events would be drawn.
  const shown = (kind: string) =>
    drawn.some((event) => event.kind === kind && shows(event.source, event.kind));
  const filtering = hidden.size > 0;
  // The kinds picked now: those shown while the filter hides something.
  const picked = filtering
    ? new Set(
        offered(events)
          .filter((pair) => shows(pair.source, pair.kind))
          .map((p) => p.kind),
      )
    : null;
  /** Sets the filter to hide `next`: each key that differs is toggled, once. */
  const become = (next: ReadonlySet<string>) => {
    for (const key of hidden) if (!next.has(key)) onToggle(key);
    for (const key of next) if (!hidden.has(key)) onToggle(key);
  };
  const press = (kind: string) => {
    const next = new Set(picked ?? []);
    if (picked === null) next.add(kind);
    else if (shown(kind)) next.delete(kind);
    else next.add(kind);
    become(hiddenFor(next, events));
  };
  return (
    <>
      <ToggleChip
        pressed={!filtering}
        onPress={() => {
          become(new Set());
        }}
      >
        All
      </ToggleChip>
      {kinds.map((kind, rank) => {
        const look = lookOf(kind);
        return (
          <ToggleChip
            key={kind}
            className={RANK_CLASS[rank]}
            pressed={filtering && shown(kind)}
            aria-label={look.label}
            onPress={() => {
              press(kind);
            }}
          >
            <EventGlyph look={look} />
          </ToggleChip>
        );
      })}
    </>
  );
}
