import { ListFilter } from 'lucide-react';
import {
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type RefObject,
} from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { Skeleton } from '../../components/Skeleton';
import { Truncate } from '../../components/Truncate';
import { useTranslation } from 'react-i18next';
import { Icon } from '../../components/Icon';
import { EventGlyph, SourceGlyph } from '../../events/EventGlyph';
import { DETECTOR_SOURCE, MARK_SOURCES, kindLook, knownKinds } from '../../events/eventKinds';
import {
  CAMERA_GROUP,
  compareKinds,
  detectionGroupOf,
  groupWords,
  kindLabelsInGroup,
  sourceDrawn,
} from '../../events/eventWords';
import { EVENT_LEAD_IN_MS, playFromMs, skewWords } from '../../events/playFrom';
import { StillImage } from '../../search/StillImage';
import { useHoverPreview } from '../../search/useHoverPreview';
import { useEventStill } from '../../search/useStill';
import { EventPreview } from './EventPreview';
import { PREVIEW_ID, usePreview } from './usePreview';
import { ReplayEntryContext, eventSpan } from '../replay/replayEntry';
import { type ScaleView } from '../timeScale';
import type { ZoneClock } from '../zoneClock';
import { nameOf, namesEach, type CameraNaming } from './cameraNaming';
import styles from './eventMarks.module.css';
import { foldMarks, type FoldedMark } from './foldMarks';
import { MARK_TARGET_PX } from './markSize';
import type { SkeletonBar } from '../scrollerLoading';
import { ScrollerPopover } from './ScrollerPopover';

/** The hit area of a mark: the least size of a target. */
const HIT_PX = MARK_TARGET_PX;

const NO_BARS: readonly SkeletonBar[] = [];

/** "Motion, Tamper, Person": the kinds a fold holds, each once; its swatches say the sources. */
function foldWords(events: readonly BoxEventModel[]): string {
  const labels = kindLabelsInGroup(events);
  return [...new Set(events.map((event) => labels.get(`${event.source}.${event.kind}`)))].join(
    ', ',
  );
}

function markName(mark: FoldedMark, clock: ZoneClock, naming: CameraNaming): string {
  const [first] = mark.events;
  if (mark.events.length === 1 && first) {
    const look = kindLook(first.source, first.kind);
    const camera = namesEach(naming) ? `, ${nameOf(naming, first)}` : '';
    return `${look.label}, ${look.sourceLabel}${camera}, ${clock.clock(Date.parse(first.start))}${
      first.end === null ? ', happening now' : ''
    }`;
  }
  return `${String(mark.events.length)} events: ${foldWords(mark.events)}`;
}

/**
 * What the popover says of the camera's clock while it is open: its events are dated by the
 * camera's stamp less the offset the box measured, so the marks are on the box's time; a clock
 * far off is said, so that a picture whose own overlay differs is not a surprise.
 */
function useClockSkew(cameraId: string | null): string | null {
  const api = useApi();
  const [said, setSaid] = useState<{ cameraId: string; words: string | null } | null>(null);
  useEffect(() => {
    if (cameraId === null) return;
    let live = true;
    api.getCameraClock(cameraId).then(
      (clock) => {
        if (live) setSaid({ cameraId, words: skewWords(clock.offsetMs) });
      },
      // Not known (not measured, not allowed): nothing is said.
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, cameraId]);
  return said !== null && said.cameraId === cameraId ? said.words : null;
}

interface EventMarksProps {
  /** The events to draw: the filter has been applied. */
  events: readonly BoxEventModel[];
  /** Where on the scale (pixels from its top) the events are still on their way: a skeleton lane. */
  waiting?: readonly SkeletonBar[];
  view: ScaleView;
  /** The length of the scale, and the room either end of it. */
  height: number;
  inset: number;
  now: number;
  clock: ZoneClock;
  /** The camera named, or on the grid's timeline each event's own camera. */
  cameraName: CameraNaming;
  /** The popover closes when this changes: the scale was moved by hand or zoomed. */
  closeKey: string;
  /** "Play from here": the moment to play from, the lead-in taken off already, and the event. */
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  /** The camera's effective pre-roll (ms): an event plays from its start less this. */
  leadInMs?: number;
  /** The scale: where the focus goes when what it was on is gone. */
  scale: RefObject<HTMLElement | null>;
}

/**
 * The marks of a camera's events on the scroller, over the scale as its sibling (a slider's
 * children are not reachable): one per event at its start (at the edge, when it began before what
 * the scale shows), with a length when the event has an end, and folded into one with a count
 * where they crowd. A mark has the shape of its kind and is outlined, filled or tinted by its
 * source (`EventGlyph`). Pressing one opens what it is, when, and "Play from here".
 */
export function EventMarks({
  events,
  waiting = NO_BARS,
  view,
  height,
  inset,
  now,
  clock,
  cameraName,
  closeKey,
  onPlay,
  leadInMs = EVENT_LEAD_IN_MS,
  scale,
}: EventMarksProps) {
  const preview = usePreview(closeKey);
  // "Analysis replay" beside "Play from here": an administrator's, for the camera shown large.
  const replayEntry = useContext(ReplayEntryContext);
  const { t } = useTranslation('core');
  const marks = useMemo(
    () => foldMarks(events, view, height, now),
    // `view` is made of its top and zoom.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [events, view.topMs, view.zoom, height, now],
  );
  /**
   * The events the window opened with, and those that joined their fold since. The window is
   * this set, not a mark: a new event redraws the fold under a new key, and the scale moves in
   * live, and the window stays open through both, holding what has joined. Only an event new
   * since it opened joins (`known` is every event there was then): an older one that a mark at the
   * scale's foot folds in as the scale moves is not of this fold.
   */
  const [open, setOpen] = useState<{
    ids: ReadonlySet<string>;
    known: ReadonlySet<string>;
  } | null>(null);
  /** The mark of the open fold as it is drawn now: the window sits by it, and it toggles it. */
  const anchor = useRef<HTMLElement | null>(null);
  const holdAnchor = useCallback((node: HTMLElement | null) => {
    anchor.current = node;
  }, []);
  const isOpen = (mark: FoldedMark) =>
    open !== null && mark.events.some((event) => open.ids.has(event.id));
  if (open !== null) {
    const grown = new Set(open.ids);
    for (const mark of marks) {
      if (!isOpen(mark)) continue;
      for (const event of mark.events) if (!open.known.has(event.id)) grown.add(event.id);
    }
    if (grown.size > open.ids.size) setOpen({ ids: grown, known: open.known });
  }
  /** The mark under a mouse, and the mark with the focus: their icons are lit. */
  const [pointed, setPointed] = useState<string | null>(null);
  const [focused, setFocused] = useState<string | null>(null);
  const [seenKey, setSeenKey] = useState(closeKey);
  if (seenKey !== closeKey) {
    setSeenKey(closeKey);
    if (open !== null) setOpen(null);
  }
  const shown = open === null ? [] : events.filter((event) => open.ids.has(event.id));
  const skew = useClockSkew(shown[0]?.cameraId ?? null);

  return (
    <>
      <div className={styles.layer} data-testid="event-marks">
        {waiting.map((bar, index) => (
          <Skeleton
            // A bar is a place on the scale: its order is its key.
            key={`waiting-${String(index)}`}
            shape="round"
            className={styles.waiting}
            style={{ top: bar.top + inset, height: bar.height }}
          />
        ))}
        {marks.map((mark) => {
          const first = mark.events[0];
          if (!first) return null;
          const single = mark.events.length === 1;
          const look = kindLook(first.source, first.kind);
          const at = mark.startY + inset - HIT_PX / 2;
          const style: CSSProperties = { top: at };
          const length = Math.max(0, mark.startY - mark.endY);
          const expanded = isOpen(mark);
          const handlers = preview.handlers(mark.key, mark.events);
          const lit =
            pointed === mark.key || focused === mark.key || expanded || preview.shownFor(mark.key);
          return (
            <span key={mark.key}>
              {single && length > 2 && (
                <span
                  className={styles.length}
                  data-tone={look.tone}
                  data-testid="event-length"
                  aria-hidden="true"
                  style={{ top: mark.endY + inset, height: length }}
                />
              )}
              <button
                type="button"
                className={styles.mark}
                data-testid="event-mark"
                data-event-mark=""
                data-source={single ? first.source : undefined}
                data-kind={single ? first.kind : undefined}
                data-count={single ? undefined : mark.events.length}
                data-fill={single ? look.fill : undefined}
                data-quiet={single && look.quiet ? '' : undefined}
                data-clipped={mark.clipped ? '' : undefined}
                data-lit={lit ? '' : undefined}
                aria-label={markName(mark, clock, cameraName)}
                aria-haspopup="dialog"
                aria-expanded={expanded}
                aria-describedby={preview.shownFor(mark.key) ? PREVIEW_ID : undefined}
                style={style}
                ref={expanded ? holdAnchor : undefined}
                {...handlers}
                // The icon lights at once under a mouse or the focus; the preview waits its delay.
                onPointerEnter={(event) => {
                  handlers.onPointerEnter(event);
                  if (event.pointerType !== 'touch') setPointed(mark.key);
                }}
                onPointerLeave={(event) => {
                  handlers.onPointerLeave(event);
                  setPointed((last) => (last === mark.key ? null : last));
                }}
                onFocus={(event) => {
                  handlers.onFocus(event);
                  setFocused(mark.key);
                }}
                onBlur={() => {
                  handlers.onBlur();
                  setFocused((last) => (last === mark.key ? null : last));
                }}
                onClick={(event) => {
                  if (preview.swallowClick()) {
                    event.preventDefault();
                    return;
                  }
                  preview.hide();
                  if (expanded) {
                    setOpen(null);
                    return;
                  }
                  anchor.current = event.currentTarget;
                  setOpen({
                    ids: new Set(mark.events.map((one) => one.id)),
                    known: new Set(events.map((one) => one.id)),
                  });
                }}
              >
                {/* Every mark is one pill of one size: a single event's glyph, or a fold's count
                    and sources. Only the pill reacts (it grows on hover, focus, or while open): a
                    box across the mark's 44 px target would cut the recorded line under it. */}
                <span
                  className={styles.pill}
                  data-testid="event-mark-icon"
                  data-fold={single ? undefined : ''}
                >
                  {single ? (
                    <EventGlyph look={look} small={look.quiet} />
                  ) : (
                    <>
                      <span className={styles.foldCount}>{mark.events.length}</span>
                      {[...new Set(mark.events.map((one) => one.source))].map((source) => (
                        <SourceGlyph key={source} source={source} small />
                      ))}
                    </>
                  )}
                </span>
              </button>
            </span>
          );
        })}
      </div>
      {preview.state !== null && open === null && (
        <EventPreview
          id={PREVIEW_ID}
          events={preview.state.events}
          cameraName={cameraName}
          clock={clock}
          anchor={preview.state.anchor}
          onPlay={(event) => {
            preview.hide();
            onPlay(playFromMs(Date.parse(event.start), leadInMs), event);
            scale.current?.focus();
          }}
          onPointerEnter={preview.keep}
          onPointerLeave={preview.leave}
        />
      )}
      {open !== null && shown.length > 0 && (
        <ScrollerPopover
          title={shown.length === 1 ? 'Camera event' : `${String(shown.length)} camera events`}
          anchor={anchor}
          fallback={scale}
          wide
          onClose={() => {
            setOpen(null);
          }}
        >
          {skew !== null && <p className={styles.skew}>{skew}</p>}
          <ul className={styles.details}>
            {shown.map((event) => {
              const look = kindLook(event.source, event.kind);
              const startMs = Date.parse(event.start);
              const play = () => {
                setOpen(null);
                // A few seconds before the event, as search plays it (`playFrom.ts`).
                onPlay(playFromMs(startMs, leadInMs), event);
                // The popover is gone and the picture moves: the focus stays with the scale.
                scale.current?.focus();
              };
              return (
                <li key={event.id} className={styles.event}>
                  <EventsDialogPicture
                    event={event}
                    label={look.label}
                    cameraName={nameOf(cameraName, event)}
                    clock={clock}
                    onPlay={play}
                  />
                  <div className={styles.eventsDialogBody}>
                    <dl className={styles.facts}>
                      {/* The kind's glyph (outlined alarm, filled analytics, tinted Bullseye) and
                        its source in words, then the camera. */}
                      <dt>Kind</dt>
                      <dd>
                        <EventGlyph look={look} /> {look.label}
                      </dd>
                      <dt>Source</dt>
                      <dd>{look.sourceLabel}</dd>
                      <dt>Camera</dt>
                      <dd>{nameOf(cameraName, event)}</dd>
                      <dt>Time</dt>
                      <dd>
                        <time dateTime={event.start}>{clock.full(startMs)}</time>
                        {event.end === null ? (
                          <span className={styles.now}> Ongoing</span>
                        ) : (
                          <> to {clock.clock(Date.parse(event.end))}</>
                        )}
                      </dd>
                    </dl>
                    <span className={styles.eventActions}>
                      <Button onClick={play}>Play from here</Button>
                      {replayEntry !== null && replayEntry.cameraId === event.cameraId && (
                        <Button
                          onClick={() => {
                            play();
                            // The event's window: its start to its end (its first seconds
                            // when it is longer than a replay takes).
                            replayEntry.open(
                              eventSpan(
                                startMs,
                                event.end === null ? null : Date.parse(event.end),
                                replayEntry.maxSeconds,
                                now,
                              ),
                            );
                          }}
                        >
                          {t('analysisReplay.entry.action')}
                        </Button>
                      )}
                    </span>
                  </div>
                </li>
              );
            })}
          </ul>
        </ScrollerPopover>
      )}
    </>
  );
}

/**
 * An event's picture in the events dialog: the strip's still for it (`useEventStill`,
 * the app's one loader, asked for as it comes near the screen), or the strip's own placeholder. A
 * press plays the event as "Play from here" does; the button stays, and is the one Tab stop.
 */
function EventsDialogPicture({
  event,
  label,
  cameraName,
  clock,
  onPlay,
}: {
  event: BoxEventModel;
  label: string;
  cameraName: string;
  clock: ZoneClock;
  onPlay: () => void;
}) {
  const still = useEventStill(event);
  // After a dwell of the pointer, or a long press, the picture loops the event's action.
  // It takes no focus (the button beside it is the Tab stop), so no keyboard preview.
  const preview = useHoverPreview(event);
  const time = clock.clock(Date.parse(event.start));
  return (
    <button
      type="button"
      className={styles.eventsDialogPicture}
      tabIndex={-1}
      aria-label={`${label} on ${cameraName} at ${time}. Play`}
      onClick={onPlay}
      {...preview.handlers}
    >
      <StillImage
        cameraName={cameraName}
        time={time}
        still={still}
        words={(ms) => clock.clock(ms)}
        minuteWords={(ms) => clock.minute(ms)}
        preview={preview.clip}
        className={styles.eventsDialogStill}
      />
    </button>
  );
}

/**
 * A group of the legend: how its sources are drawn (the camera's outlined alarms and filled
 * analytics; Bullseye's tinted detections), a box for the whole group, and a box for each kind
 * with its glyph. The kinds stay kinds of their own source (a hidden kind is `source|kind`), and
 * the same words from two sources are told apart. A group never holds another group's source.
 */
function SourceLegend({
  title,
  sources,
  hidden,
  onToggle,
  events,
}: Pick<EventMarksMenuProps, 'hidden' | 'onToggle' | 'events'> & {
  title: string;
  sources: readonly string[];
}) {
  const pairs = sources
    .flatMap((source) => {
      const seen = events.filter((event) => event.source === source).map((event) => event.kind);
      return [...new Set([...knownKinds(source), ...seen])].map((kind) => ({ source, kind }));
    })
    .sort(compareKinds);
  const labels = kindLabelsInGroup(pairs);
  const keyOf = ({ source, kind }: { source: string; kind: string }) => `${source}|${kind}`;
  const hiddenKeys = [
    ...sources.filter((source) => hidden.has(source)),
    ...pairs.map(keyOf).filter((key) => hidden.has(key)),
  ];
  const sourceHidden = (source: string) => hidden.has(source);
  const shown = (pair: { source: string; kind: string }) =>
    !sourceHidden(pair.source) && !hidden.has(keyOf(pair));
  // Nothing of the group is drawn: its sources are hidden, or each of its kinds is.
  const noneShown = !pairs.some(shown);
  /**
   * A tick on a kind of a hidden source shows that kind alone: the source comes back with each of
   * its other kinds hidden, so "Show all" off and then one tick is that one kind, never all.
   */
  const tick = (pair: { source: string; kind: string }) => {
    if (!sourceHidden(pair.source)) {
      onToggle(keyOf(pair));
      return;
    }
    onToggle(pair.source);
    for (const other of pairs) {
      if (other.source !== pair.source) continue;
      const key = keyOf(other);
      if ((other.kind === pair.kind) === hidden.has(key)) onToggle(key);
    }
  };
  return (
    <fieldset className={styles.group}>
      <legend className={styles.legend}>{title}</legend>
      {sources.map((source) => (
        <p key={source} className={styles.how}>
          <SourceGlyph source={source} /> {sourceDrawn(source)}
        </p>
      ))}
      <Checkbox
        label="Show all"
        checked={!noneShown}
        indeterminate={!noneShown && hiddenKeys.length > 0}
        onChange={() => {
          // Anything hidden: show it all. Nothing hidden: hide the group's sources.
          if (hiddenKeys.length > 0) for (const key of hiddenKeys) onToggle(key);
          else for (const source of sources) onToggle(source);
        }}
      />
      {pairs.map((pair) => {
        const look = kindLook(pair.source, pair.kind);
        const words = labels.get(`${pair.source}.${pair.kind}`) ?? pair.kind;
        return (
          <Checkbox
            key={keyOf(pair)}
            className={styles.kind}
            title={words}
            label={
              <span className={styles.kindLabel}>
                <EventGlyph look={look} />
                <Truncate>{words}</Truncate>
              </span>
            }
            checked={shown(pair)}
            onChange={() => {
              tick(pair);
            }}
          />
        );
      })}
    </fieldset>
  );
}

const DETECTOR_SOURCES: readonly string[] = [DETECTOR_SOURCE];

interface EventMarksMenuProps {
  /** The sources and the kinds the filter holds hidden (`useMarkFilter`). */
  hidden: ReadonlySet<string>;
  onToggle: (key: string) => void;
  /** The events loaded, so that a kind this app does not know is in the menu as well. */
  events: readonly BoxEventModel[];
  /** Where the focus goes when the button is gone. */
  scale: RefObject<HTMLElement | null>;
}

/**
 * The legend and the filter of the marks, in the scroller's header: the Camera group, then
 * Bullseye's detections; each source with how it is drawn (outlined, filled or tinted), and under
 * it its kinds, each with its own glyph. Unchecking one
 * takes its marks off the scale at once; the button says in a number how many are hidden.
 */
export function EventMarksMenu({ hidden, onToggle, events, scale }: EventMarksMenuProps) {
  const button = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const name = hidden.size > 0 ? `Event marks, ${String(hidden.size)} hidden` : 'Event marks';
  return (
    <>
      <button
        ref={button}
        type="button"
        className={styles.menuButton}
        aria-label={name}
        title={name}
        aria-haspopup="dialog"
        aria-expanded={open}
        data-filtered={hidden.size > 0 ? '' : undefined}
        onClick={() => {
          setOpen((last) => !last);
        }}
      >
        <Icon icon={ListFilter} size="sm" />
        {hidden.size > 0 && (
          <span className={styles.menuBadge} aria-hidden="true">
            {hidden.size}
          </span>
        )}
      </button>
      {open && (
        <ScrollerPopover
          title="Event marks"
          anchor={button}
          fallback={scale}
          onClose={() => {
            setOpen(false);
          }}
        >
          <div className={styles.menu}>
            <SourceLegend
              title={groupWords(CAMERA_GROUP)}
              sources={MARK_SOURCES}
              hidden={hidden}
              onToggle={onToggle}
              events={events}
            />
            <SourceLegend
              title={groupWords(detectionGroupOf(DETECTOR_SOURCE))}
              sources={DETECTOR_SOURCES}
              hidden={hidden}
              onToggle={onToggle}
              events={events}
            />
          </div>
        </ScrollerPopover>
      )}
    </>
  );
}
