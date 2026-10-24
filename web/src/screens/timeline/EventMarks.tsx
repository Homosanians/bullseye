import { ListFilter } from 'lucide-react';
import { useRef, useState, type CSSProperties, type KeyboardEvent, type RefObject } from 'react';
import type { BoxEventModel } from '../../api/types';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { Icon } from '../../components/Icon';
import { EventGlyph } from '../../events/EventGlyph';
import { MARK_SOURCES, kindLook, knownKinds } from '../../events/eventKinds';
import { sourceLabel } from '../logLabels';
import { type ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import styles from './eventMarks.module.css';
import { foldMarks, type FoldedMark } from './foldMarks';
import { ScrollerPopover } from './ScrollerPopover';

/** The hit area of a mark: the least size of a target. */
const HIT_PX = 44;

/** Counts per source in words: "2 Camera analytics, 1 Camera alarms". */
function sourceCounts(events: readonly BoxEventModel[]): { source: string; count: number }[] {
  const counts = new Map<string, number>();
  for (const event of events) counts.set(event.source, (counts.get(event.source) ?? 0) + 1);
  return [...counts.entries()].map(([source, count]) => ({ source, count }));
}

function markName(mark: FoldedMark, clock: ZoneClock): string {
  const [first] = mark.events;
  if (mark.events.length === 1 && first) {
    const look = kindLook(first.source, first.kind);
    return `${look.label}, ${look.sourceLabel}, ${clock.clock(Date.parse(first.start))}${
      first.end === null ? ', happening now' : ''
    }`;
  }
  const words = sourceCounts(mark.events)
    .map(({ source, count }) => `${String(count)} ${sourceLabel(source)}`)
    .join(', ');
  return `${String(mark.events.length)} events: ${words}`;
}

interface EventMarksProps {
  /** The events to draw: the filter has been applied. */
  events: readonly BoxEventModel[];
  view: ScaleView;
  /** The length of the scale, and the room either end of it. */
  height: number;
  inset: number;
  horizontal: boolean;
  now: number;
  clock: ZoneClock;
  cameraName: string;
  /** The popover closes when this changes: the scale moved or zoomed. */
  closeKey: string;
  /** "Play from here". */
  onPlay: (timeMs: number) => void;
}

/**
 * The marks of a camera's events on the scroller: one per event at its start, with a length when
 * the event has an end, and folded into one with a count where they crowd. A mark has the shape
 * of its kind and is outlined or filled by its source (`EventGlyph`). Tapping one opens what it
 * is, when, and "Play from here".
 */
export function EventMarks({
  events,
  view,
  height,
  inset,
  horizontal,
  now,
  clock,
  cameraName,
  closeKey,
  onPlay,
}: EventMarksProps) {
  const marks = foldMarks(events, view, height, now);
  const [open, setOpen] = useState<{ ids: string[]; anchor: RefObject<HTMLElement | null> } | null>(
    null,
  );
  const [seenKey, setSeenKey] = useState(closeKey);
  if (seenKey !== closeKey) {
    setSeenKey(closeKey);
    if (open !== null) setOpen(null);
  }
  const shown = open === null ? [] : events.filter((event) => open.ids.includes(event.id));

  return (
    <>
      <div
        className={styles.layer}
        data-testid="event-marks"
        data-horizontal={horizontal ? '' : undefined}
      >
        {marks.map((mark) => {
          const first = mark.events[0];
          if (!first) return null;
          const single = mark.events.length === 1;
          const look = kindLook(first.source, first.kind);
          const at = mark.startY + inset - HIT_PX / 2;
          const style: CSSProperties = horizontal ? { right: at } : { top: at };
          const length = Math.max(0, mark.startY - mark.endY);
          return (
            <span key={mark.key}>
              {single && length > 2 && (
                <span
                  className={styles.length}
                  data-tone={look.tone}
                  data-testid="event-length"
                  aria-hidden="true"
                  style={
                    horizontal
                      ? { right: mark.endY + inset, width: length }
                      : { top: mark.endY + inset, height: length }
                  }
                />
              )}
              <button
                type="button"
                className={styles.mark}
                data-testid="event-mark"
                data-source={single ? first.source : undefined}
                data-kind={single ? first.kind : undefined}
                data-count={single ? undefined : mark.events.length}
                data-fill={single ? (look.filled ? 'filled' : 'outlined') : undefined}
                data-quiet={single && look.quiet ? '' : undefined}
                data-horizontal={horizontal ? '' : undefined}
                aria-label={markName(mark, clock)}
                aria-haspopup="dialog"
                aria-expanded={open?.ids.includes(first.id) ?? false}
                style={style}
                // The scale under it picks a time on a press; a mark opens its own words.
                onPointerDown={(event) => {
                  event.stopPropagation();
                }}
                onKeyDown={(event: KeyboardEvent<HTMLButtonElement>) => {
                  if (event.key !== 'Tab') event.stopPropagation();
                }}
                onClick={(event) => {
                  event.stopPropagation();
                  const same = open?.ids[0] === first.id;
                  setOpen(
                    same
                      ? null
                      : {
                          ids: mark.events.map((one) => one.id),
                          anchor: { current: event.currentTarget },
                        },
                  );
                }}
              >
                {single ? (
                  <EventGlyph look={look} small={look.quiet} />
                ) : (
                  <span className={styles.fold}>
                    <span className={styles.foldCount}>{mark.events.length}</span>
                    {sourceCounts(mark.events).map(({ source }) => (
                      <EventGlyph
                        key={source}
                        look={{ ...kindLook(source, ''), shape: 'circle', tone: 'neutral' }}
                        small
                      />
                    ))}
                  </span>
                )}
              </button>
            </span>
          );
        })}
      </div>
      {open !== null && shown.length > 0 && (
        <ScrollerPopover
          title={shown.length === 1 ? 'Camera event' : `${String(shown.length)} camera events`}
          anchor={open.anchor}
          onClose={() => {
            setOpen(null);
          }}
        >
          <ul className={styles.details}>
            {shown.map((event) => {
              const look = kindLook(event.source, event.kind);
              const startMs = Date.parse(event.start);
              return (
                <li key={event.id} className={styles.event}>
                  <dl className={styles.facts}>
                    <dt>Source</dt>
                    <dd>
                      <EventGlyph look={{ ...look, shape: 'circle', tone: 'neutral' }} small />{' '}
                      {look.sourceLabel}
                    </dd>
                    <dt>Kind</dt>
                    <dd>
                      <EventGlyph look={look} /> {look.label}
                    </dd>
                    <dt>Camera</dt>
                    <dd>{cameraName}</dd>
                    <dt>Time</dt>
                    <dd>
                      <time dateTime={event.start}>{clock.full(startMs)}</time>
                      {event.end === null ? (
                        <span className={styles.now}> Happening now</span>
                      ) : (
                        <> to {clock.clock(Date.parse(event.end))}</>
                      )}
                    </dd>
                  </dl>
                  <Button
                    onClick={() => {
                      setOpen(null);
                      onPlay(startMs);
                    }}
                  >
                    Play from here
                  </Button>
                </li>
              );
            })}
          </ul>
        </ScrollerPopover>
      )}
    </>
  );
}

interface EventMarksMenuProps {
  /** The sources and the kinds the filter holds hidden (`useMarkFilter`). */
  hidden: ReadonlySet<string>;
  onToggle: (key: string) => void;
  /** The events loaded, so that a kind this app does not know is in the menu as well. */
  events: readonly BoxEventModel[];
}

/**
 * The legend and the filter of the marks, in the scroller's header: each source (with how it is
 * drawn, outlined or filled) and under it its kinds, each with its own glyph. Unchecking one
 * takes its marks off the scale at once.
 */
export function EventMarksMenu({ hidden, onToggle, events }: EventMarksMenuProps) {
  const button = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        ref={button}
        type="button"
        className={styles.menuButton}
        aria-label="Event marks"
        title="Event marks"
        aria-haspopup="dialog"
        aria-expanded={open}
        data-filtered={hidden.size > 0 ? '' : undefined}
        onClick={() => {
          setOpen((last) => !last);
        }}
      >
        <Icon icon={ListFilter} size="sm" />
      </button>
      {open && (
        <ScrollerPopover
          title="Event marks"
          anchor={button}
          onClose={() => {
            setOpen(false);
          }}
        >
          <div className={styles.menu}>
            {MARK_SOURCES.map((source) => {
              const seen = events.filter((event) => event.source === source).map((e) => e.kind);
              const kinds = [...new Set([...knownKinds(source), ...seen])];
              const sourceHidden = hidden.has(source);
              const someKindHidden = kinds.some((kind) => hidden.has(`${source}|${kind}`));
              const look = kindLook(source, '');
              return (
                <fieldset key={source} className={styles.group}>
                  <legend className={styles.legend}>{look.sourceLabel}</legend>
                  <p className={styles.how}>
                    {look.filled ? 'Drawn filled' : 'Drawn as outlines'}
                    {source === 'onvif_profile_t'
                      ? ", from the camera's basic alarms"
                      : ", from the camera's own analytics"}
                  </p>
                  <Checkbox
                    label={`Show ${look.sourceLabel}`}
                    checked={!sourceHidden}
                    indeterminate={!sourceHidden && someKindHidden}
                    onChange={() => {
                      onToggle(source);
                    }}
                  />
                  {kinds.map((kind) => {
                    const kindLookup = kindLook(source, kind);
                    return (
                      <Checkbox
                        key={kind}
                        className={styles.kind}
                        label={
                          <span className={styles.kindLabel}>
                            <EventGlyph look={kindLookup} />
                            {kindLookup.label}
                          </span>
                        }
                        checked={!sourceHidden && !hidden.has(`${source}|${kind}`)}
                        disabled={sourceHidden}
                        onChange={() => {
                          onToggle(`${source}|${kind}`);
                        }}
                      />
                    );
                  })}
                </fieldset>
              );
            })}
          </div>
        </ScrollerPopover>
      )}
    </>
  );
}
