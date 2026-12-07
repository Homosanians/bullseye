import {
  useContext,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { useTranslation } from 'react-i18next';
import { MenuButton } from '../components/MenuButton';
import { StatusDot } from '../components/StatusDot';
import styles from './screens.module.css';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';

/** A slot of the row kept empty: the control is there live but not in Playback (talk, PTZ). */
export const EMPTY_SLOT = Symbol('empty slot');

type Slot = ReactNode | typeof EMPTY_SLOT;

/**
 * A row of the "⋯" sheet. It runs `run`, or presses the first button of `held`: the bar's own
 * button, kept mounted out of sight, so that the row does what that button does (its popover, its
 * key, its state) and nothing is kept twice. A row whose button is not there (no permission, nothing
 * in this browser) is not shown. The row `events` presses the scroller's event filter, which
 * `TimeScroller` puts in the bar's slot (`StageMenuSlotContext`).
 */
export interface StageMoreRow {
  id: string;
  label: string;
  run?: () => void;
  held?: ReactNode;
  /** Shown but not choosable: a state said in words (zones paused), or a command that is busy. */
  disabled?: boolean;
}

/** The id of the row that opens the scroller's event filter. */
export const EVENTS_ROW = 'events';

/**
 * One camera's bar on a phone held upright: one fixed row of five, never scrolling, spread evenly:
 * the speaker, Hold to talk, PTZ, LQ/HQ and "⋯". A control the camera or the user lacks has no slot;
 * one kept empty (`EMPTY_SLOT`: talk and PTZ in Playback) keeps its place, unseen, out of the focus
 * order and read as nothing, so that the others never move between live and Playback. "⋯" opens a
 * `BottomSheet` titled with the camera's name, one row each (`more`).
 *
 * `children` are what the row holds besides the five: the steps and play/pause where no scroller
 * gives them the playhead's line (`PlayheadControls`), and controls kept mounted but not shown.
 *
 * `over` is what stands over the picture right above the row (the PTZ bar). It comes first in the
 * bar, so that Click to move and Presets follow the PTZ toggle in the focus order. While it is there,
 * its height (`--stage-over`, on the tile) lifts the zoom minimap above it, and the PTZ pad too
 * where it reaches into the picture's left half (`--stage-over-left`).
 */
export function StageRow({
  name,
  children,
  over,
  speaker,
  talk,
  ptz,
  quality,
  more,
  moreMark,
}: {
  name: string;
  children?: ReactNode;
  over?: ReactNode;
  speaker?: ReactNode;
  talk?: Slot;
  ptz?: Slot;
  quality?: ReactNode;
  more: readonly StageMoreRow[];
  /**
   * Something in the sheet of "⋯" needs a look (zones paused on a camera with no PTZ button): "⋯" carries the warning dot,
   * and its name says why ("More controls, zones paused").
   */
  moreMark?: string;
}) {
  const { t } = useTranslation();
  const bar = useRef<HTMLDivElement>(null);
  useOverHeight(bar);
  return (
    <div
      ref={bar}
      className={styles.stageBar}
      role="toolbar"
      aria-label={t('liveBar.controlsOf', { name })}
      data-overlay=""
      data-five=""
    >
      {over}
      <div className={styles.stageRow} data-row="">
        {children}
        {slot('speaker', speaker)}
        {slot('talk', talk)}
        {slot('ptz', ptz)}
        {slot('quality', quality)}
        <StageMore name={name} rows={more} mark={moreMark} />
      </div>
    </div>
  );
}

/**
 * A slot of the row: its control, kept empty, or none at all. A control carries its own
 * `data-slot` (the speaker and Hold to talk do already), so that one that draws nothing (a speaker
 * with no sound) takes no room.
 */
function slot(id: string, content: Slot) {
  if (content !== EMPTY_SLOT) return content;
  return <span key={id} className={styles.stageSlotEmpty} data-slot={id} aria-hidden="true" />;
}

/**
 * "⋯" and its sheet (`MenuButton` `sheet`). The rows' own buttons are held over "⋯", mounted and
 * out of sight (`visibility: hidden`: no focus, nothing read out, but a place on the screen, so that
 * a popover a button opens stands at "⋯"). Which rows there are is read from what is held, as it
 * comes and goes.
 */
function StageMore({
  name,
  rows,
  mark,
}: {
  name: string;
  rows: readonly StageMoreRow[];
  mark?: string;
}) {
  const setSlot = useContext(StageMenuSlotContext)?.set;
  const holder = useRef<HTMLSpanElement>(null);
  const present = useHeldButtons(holder);
  const button = (id: string) =>
    holder.current?.querySelector<HTMLButtonElement>(`[data-held="${id}"] button`) ?? null;
  const shown = rows.filter(
    (row) => row.run !== undefined || row.disabled === true || present.has(row.id),
  );
  return (
    <span className={styles.stageMoreSlot} data-slot="more">
      <MenuButton
        label={mark === undefined ? 'More controls' : `More controls, ${mark}`}
        menuLabel={name}
        sheet
        className={styles.stageMore}
        options={shown.map((row) => ({
          value: row.id,
          label: row.label,
          disabled:
            row.disabled === true || (row.run === undefined && present.get(row.id) === true),
        }))}
        onChoose={(id) => {
          const row = rows.find((each) => each.id === id);
          if (row?.run) row.run();
          else button(id)?.click();
        }}
      />
      {mark !== undefined && <StatusDot tone="warning" className={styles.stageButtonMark} />}
      <span ref={holder} className={styles.stageHeld}>
        {rows.map((row) =>
          row.id === EVENTS_ROW ? (
            <span key={row.id} data-held={row.id}>
              {setSlot && <span ref={setSlot} className={styles.stageMenuSlot} />}
            </span>
          ) : (
            row.held !== undefined && (
              <span key={row.id} data-held={row.id}>
                {row.held}
              </span>
            )
          ),
        )}
      </span>
    </span>
  );
}

/**
 * The rows whose held button is there, each with whether it is disabled: read again whenever a
 * button comes, goes or is disabled (the event filter comes later, through its portal).
 */
function useHeldButtons(holderRef: RefObject<HTMLElement | null>): ReadonlyMap<string, boolean> {
  const [present, setPresent] = useState<ReadonlyMap<string, boolean>>(new Map());
  useLayoutEffect(() => {
    const holder = holderRef.current;
    if (!holder) return undefined;
    const read = () => {
      const next = new Map<string, boolean>();
      for (const held of Array.from(holder.querySelectorAll<HTMLElement>('[data-held]'))) {
        const found = held.querySelector('button');
        if (found && held.dataset.held) next.set(held.dataset.held, found.disabled);
      }
      setPresent((last) => (sameMap(last, next) ? last : next));
    };
    read();
    if (typeof MutationObserver === 'undefined') return undefined;
    const mutations = new MutationObserver(read);
    mutations.observe(holder, {
      childList: true,
      subtree: true,
      attributes: true,
      attributeFilter: ['disabled'],
    });
    return () => {
      mutations.disconnect();
    };
  }, [holderRef]);
  return present;
}

function sameMap(a: ReadonlyMap<string, boolean>, b: ReadonlyMap<string, boolean>): boolean {
  if (a.size !== b.size) return false;
  for (const [key, value] of a) if (b.get(key) !== value) return false;
  return true;
}

/**
 * Keeps how tall what stands over the picture is said on the tile (`--stage-over`), and whether it
 * reaches into the picture's left half (`--stage-over-left`, for the PTZ pad there): measured as the
 * box over the picture comes, goes or changes size.
 */
function useOverHeight(barRef: RefObject<HTMLElement | null>) {
  useLayoutEffect(() => {
    const bar = barRef.current;
    if (!bar) return undefined;
    const tile = bar.parentElement;
    const measure = () => {
      const over = bar.querySelector<HTMLElement>(':scope > [data-over]');
      const height = over?.offsetHeight ?? 0;
      const lift = `calc(${String(height)}px + var(--space-2))`;
      if (height > 0) tile?.style.setProperty('--stage-over', lift);
      else tile?.style.removeProperty('--stage-over');
      const box = over?.getBoundingClientRect();
      const frame = tile?.getBoundingClientRect();
      const wide =
        box !== undefined && frame !== undefined && box.left < frame.left + frame.width / 2;
      if (height > 0 && wide) tile?.style.setProperty('--stage-over-left', lift);
      else tile?.style.removeProperty('--stage-over-left');
    };
    const resize = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(measure);
    const observe = () => {
      resize?.disconnect();
      const over = bar.querySelector(':scope > [data-over]');
      if (over) resize?.observe(over);
      measure();
    };
    const mutations =
      typeof MutationObserver === 'undefined' ? null : new MutationObserver(observe);
    mutations?.observe(bar, { childList: true });
    observe();
    return () => {
      mutations?.disconnect();
      resize?.disconnect();
      tile?.style.removeProperty('--stage-over');
      tile?.style.removeProperty('--stage-over-left');
    };
  }, [barRef]);
}
