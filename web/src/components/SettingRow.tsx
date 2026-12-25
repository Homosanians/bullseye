import { RotateCcw, type LucideIcon } from 'lucide-react';
import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { useTranslation } from 'react-i18next';
import { useDismiss } from '../screens/useDismiss';
import { BottomSheet } from './BottomSheet';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import { Popover } from './Popover';
import { InfoTip } from './InfoTip';
import { Skeleton, SkeletonGroup } from './Skeleton';
import styles from './SettingRow.module.css';
import { SAVE_FAILED_CLASS, saveFailureProps, type SaveFailure } from './saveFailure';
import { DESKTOP_QUERY } from '../breakpoints';
import { useRemeasure } from './useFits';
import { PHONE_QUERY, useMediaQuery } from './useMediaQuery';

/** The ids a row hands its control, so the label, the note and the error belong to the control. */
export interface SettingRowIds {
  /** Give it to the control as `id`: the row's label is a `<label for>` it. */
  controlId: string;
  /** For a control that is a group (radios, a segmented choice): `aria-labelledby`. */
  labelId: string;
  /** The note under the control (visible, or only read out). */
  noteId: string;
  /** The row's error, when it has one. */
  errorId: string;
  /**
   * Give it to the control as its description (`describedBy`): the ids of the note and of the
   * error that are in the page, joined; undefined when there is neither.
   */
  describedBy: string | undefined;
  /** True when the row has an error: give it to the control as `invalid`. */
  invalid: boolean;
  /**
   * Set while the control is in a phone's sheet (`kind="choice"`): a control that saves the moment
   * it is changed (not through the page's save bar) calls it once the save succeeded, so the sheet
   * closes on success; a refusal leaves it open, the refusal on the control.
   */
  closeSheet?: () => void;
}

/** Makes every row inside compact: the label left, the control at the right end (a side panel). */
export const CompactRows = createContext(false);

/**
 * Draws every row inside as on a phone (`true`) or as on a wide window (`false`), whatever the
 * window is: the design-system page shows both placements side by side. Null (the default): the
 * window decides (`PHONE_QUERY`).
 */
export const PhoneRows = createContext<boolean | null>(null);

/** The rows a search found, lit, with the words it matched marked in their labels. */
export interface RowHighlight {
  /** The rows to light, by key: the row's `path`, or `label:<label>` for a row without one. */
  rows: ReadonlySet<string>;
  /** Draws a label with the matched words marked. */
  mark: (text: string) => ReactNode;
}

export const RowHighlightContext = createContext<RowHighlight | null>(null);

/** The small reset button after a row's label: shown only when it would change something. */
export interface SettingReset {
  /** The tooltip: short, "Reset to default: 30 days". */
  text: string;
  /** The button's name, with the setting's label: "Reset Total days to default: 30 days". Defaults to `text`. */
  name?: string;
  onReset: () => void;
  disabled?: boolean;
}

/** The rotate-ccw reset of a setting, as a row shows it after its label; a table of settings uses it too. */
export function SettingResetButton({ reset }: { reset: SettingReset }) {
  return (
    <button
      type="button"
      className={styles.reset}
      aria-label={reset.name ?? reset.text}
      title={reset.text}
      disabled={reset.disabled}
      data-setting-reset=""
      onClick={reset.onReset}
    >
      <Icon icon={RotateCcw} size="xs" />
    </button>
  );
}

/**
 * The accent dot before a label: the value is set in this layer (a camera's override). With
 * `shown` false it holds its place undrawn, so whatever follows it never moves when the value
 * changes (`SettingCell`: a table's column stays lined up).
 */
export function SettingMark({ shown = true }: { shown?: boolean }) {
  return (
    <span
      className={cx(styles.overrideMark, !shown && styles.overrideMarkSpace)}
      data-setting-mark={shown ? 'shown' : 'space'}
      aria-hidden="true"
    />
  );
}

/**
 * What a row's control is, which alone decides where it sits (one rule per
 * control kind, so the same kind never sits beside its label in one row and below it in another):
 *
 * - `compact` (default): a switch, a short number field, two short segments (`shortSegments`), a
 *   button. In the right column at every width.
 * - `choice`: segments that are not `shortSegments`, a select, a list of radios, a number with its
 *   unit, a switch with a number. In the right column; on a phone a "label … value" row, the
 *   whole row one button that opens a `BottomSheet` with the control. No chevron: the value
 *   changes in place, nothing is gone to.
 * - `slider`: in the right column; on a phone under its label at the full width, its value at the
 *   right of the label's line.
 * - `block`: a table, a list, a tree, a schedule: not a row but a block of its own, its label a
 *   heading over the control at the full width, at every width.
 */
export type SettingRowKind = 'compact' | 'choice' | 'slider' | 'block';

/** Where a row's control is drawn, as `data-placement` says it. */
export type SettingPlacement = 'right' | 'sheet' | 'below' | 'block';

interface SettingRowBase {
  label: string;
  /** The text of the (i) tip after the label. */
  info?: ReactNode;
  /** After the label and its tip, such as a `Badge` "Labs". */
  badge?: ReactNode;
  /**
   * `field` (default): the label is a `<label>` for the control with `controlId`.
   * `group`: the label is plain text; the control names itself with `labelId`.
   */
  labelFor?: 'field' | 'group';
  /** A rotate-ccw button after the label and its tip; leave it out when there is nothing to reset. */
  reset?: SettingReset;
  /** Small visible text under the control: a hint. Nothing when there is nothing to say. */
  note?: ReactNode;
  /**
   * An action that belongs to the note's words, on the note's line after them (a calibrated
   * threshold's "Accept 35%" beside "Raise to 35% suggested"). Never part of the control's
   * description: only the note's words are read out with the control.
   */
  noteAction?: ReactNode;
  /**
   * Read out with the control but not shown: where the value comes from ("Default value",
   * "Follows the global setting: 30 days"), so a screen reader user loses nothing the eye skips.
   */
  description?: string;
  /** The server's refusal of this setting: shown under the control, which is marked invalid. */
  error?: string;
  /** A small accent mark before the label: the value is set in this layer (a camera's override). */
  marked?: boolean;
  /** The setting's path, so that a refusal elsewhere can find and focus this row. */
  path?: string;
  /** The control, or a function given the ids to wire it with. */
  children: ReactNode | ((ids: SettingRowIds) => ReactNode);
  /**
   * A control that saves at once: its refused save (`useSaveFailures().of`). The control marks
   * itself; in a sheet row, whose control is in the sheet, the row's value is marked too, with the
   * reason in its description, so the refusal shows once the sheet has closed.
   */
  saveFailure?: SaveFailure | null;
  className?: string;
}

export type SettingRowProps = SettingRowBase &
  (
    | { kind?: 'compact' | 'block'; summary?: undefined }
    | {
        kind: 'choice' | 'slider';
        /**
         * The value in words, short ("On events", "10 min", "40%"): a phone's summary row shows it
         * (`choice`), or the label's line over a slider (`slider`).
         */
        summary: string;
      }
  );

/**
 * Whether a segmented choice is short enough to sit beside its label on a phone (`compact`): two
 * segments of a few words, 16 characters together at most ("By space | By time", "Main | Sub").
 * Three or more, or two long ones, are a `choice`, a sheet
 * there. Decided by the choices, never by measuring, so the same choice is always placed alike.
 * Every row that holds a `SegmentedControl` asks this one rule.
 */
export function shortSegments(choices: readonly { label: ReactNode }[]): boolean {
  if (choices.length > 2) return false;
  const length = choices.reduce(
    (sum, one) => sum + (typeof one.label === 'string' ? one.label.length : 0),
    0,
  );
  return length <= 16;
}

/**
 * The `kind` and `summary` of a row whose control is a `SegmentedControl`: spread on the row
 * (`<SettingRow {...segmentedKind(options, value)}>`), so every segmented row asks `shortSegments`.
 */
export function segmentedKind(
  options: readonly { value: string; label: ReactNode }[],
  value: string,
): { kind: 'choice'; summary: string } | { kind?: undefined; summary?: undefined } {
  if (shortSegments(options)) return {};
  const label = options.find((one) => one.value === value)?.label;
  return { kind: 'choice', summary: typeof label === 'string' ? label : value };
}

/** A descendant that is cut: its content is wider than its box (an inline box, 0 wide, never counts). */
function overflows(element: HTMLElement): boolean {
  // A field scrolls its own text (an input's scroll width is its text's): never a cut control.
  if (element.matches('input, select, textarea')) return false;
  return element.clientWidth > 1 && element.scrollWidth > element.clientWidth + 1;
}

/**
 * A row narrower than this follows the phone's rules (a choice is a sheet row, a slider goes under
 * its label), whatever the window: a narrow panel or column is a phone's width (owner, PR 478
 * re-review: "decided by the row's own width, not the window's").
 */
export const NARROW_ROW_PX = 420;

/**
 * The row's own width, kept up to date (ResizeObserver); null until it is known, or where nothing
 * lays the row out (a test's DOM), and the window's width decides instead.
 */
function useRowWidth(row: RefObject<HTMLDivElement | null>): number | null {
  const [width, setWidth] = useState<number | null>(null);
  useLayoutEffect(() => {
    const box = row.current;
    if (!box) return;
    const read = () => {
      const next = box.clientWidth;
      setWidth(next > 0 ? next : null);
    };
    read();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(read);
    observer.observe(box);
    return () => {
      observer.disconnect();
    };
  }, [row]);
  return width;
}

/**
 * Whether a choice fits its right column (a row of 420 px or more): the row measures the control
 * where it lies, and when the row or any part of the control is cut, remembers the width the
 * control needs and returns it (the row then opens a sheet instead). Off (`enabled` false) it is
 * always null.
 *
 * Hysteresis: a row only comes back from a sheet when the window gets wider (and 60 % of the row
 * then holds the width it needs). Its own width is not enough: a row's width can change with what
 * it holds (a sheet row's summary is narrower than its control), and a row that came back on that
 * would be cut again at once, flipping between the two at one width.
 *
 * A row measured before the web font has loaded is measured again once it has
 * (`document.fonts.ready`): the fallback font's wider words must not leave it a sheet for good.
 */
function useNeededWidth(
  row: RefObject<HTMLDivElement | null>,
  line: RefObject<HTMLDivElement | null>,
  enabled: boolean,
): number | null {
  // The width the control needs, and the window's width when it did not fit.
  const [needs, setNeeds] = useState<{ width: number; window: number } | null>(null);
  if (!enabled && needs !== null) setNeeds(null);
  // The skeleton is shared (`useRemeasure`): after every render (the control may have grown), when
  // the row's width changes, and once the web font has loaded. Unlike `useFits`, which measures a
  // hidden copy at its widest, this measures the control where it lies, so it must remember the
  // width it needed; the font's arrival forgets it, and the row is measured afresh.
  useRemeasure({
    enabled,
    measure: () => {
      const box = row.current;
      if (!enabled || !box) return;
      if (needs !== null) {
        // Only a wider window brings it back: at one width the row never flips back and forth.
        if (window.innerWidth > needs.window && box.clientWidth * 0.6 >= needs.width) {
          setNeeds(null);
        }
        return;
      }
      const control = line.current;
      if (!control) return;
      const parts = [control, ...control.querySelectorAll<HTMLElement>('*')];
      if (overflows(box) || parts.some(overflows)) {
        setNeeds({
          width: Math.max(...parts.map((part) => part.scrollWidth)),
          window: window.innerWidth,
        });
      }
    },
    observe: () => [row.current],
    fontsReady: () => {
      setNeeds(null);
    },
  });
  return enabled && needs !== null ? needs.width : null;
}

/** Where a kind of control is drawn: the one rule (`SettingRowKind`). */
export function placementOf(kind: SettingRowKind, phone: boolean): SettingPlacement {
  if (kind === 'block') return 'block';
  if (!phone || kind === 'compact') return 'right';
  return kind === 'choice' ? 'sheet' : 'below';
}

/**
 * One setting: its label and its control. On a wide page a label column of fixed width and the
 * control column; compact (inside `CompactRows`, and any row below 1024 px) the label on the left
 * and one right column (at least `--size-setting-control`, growing to its control up to 60 % of
 * the row) where every control sits, on one right edge. Where the control goes is decided by its
 * `kind` (`placementOf`); only between 600 and 1023 px is a `choice` measured, and one that does
 * not fit its column opens a sheet as on a phone (owner, PR 478 review). The note and the error go
 * under it. The row draws no card; a `SettingGroup` around rows does, when the page wants one.
 */
export function SettingRow({
  label,
  info,
  badge,
  reset,
  labelFor = 'field',
  note,
  noteAction,
  description,
  error,
  marked = false,
  path,
  children,
  kind = 'compact',
  summary,
  saveFailure,
  className,
}: SettingRowProps) {
  const { t } = useTranslation('core');
  const base = useId();
  const stack = useContext(CompactRows);
  const highlight = useContext(RowHighlightContext);
  const phoneWindow = useMediaQuery(PHONE_QUERY);
  // A "label … value" row opens a bottom sheet below 1024 px, and a popover by the row on a desktop
  // window (a narrow row in a 400 px panel: never a phone's sheet on a desktop, PR 478 review).
  const desktopWindow = useMediaQuery(DESKTOP_QUERY);
  const forced = useContext(PhoneRows);
  const [sheetOpen, setSheetOpen] = useState(false);
  const rowRef = useRef<HTMLDivElement>(null);
  const lineRef = useRef<HTMLDivElement>(null);
  // The phone's rules by the row's own width (under 420 px); the window's until it is known.
  const rowWidth = useRowWidth(rowRef);
  const phone = forced ?? (rowWidth === null ? phoneWindow : rowWidth < NARROW_ROW_PX);
  // A choice in the right column is measured: the width it needs when it did not fit, else null.
  const measured = kind === 'choice' && forced === null && !phone;
  const needs = useNeededWidth(rowRef, lineRef, measured);
  const placement = measured && needs !== null ? 'sheet' : placementOf(kind, phone);
  const lit = highlight?.rows.has(path ?? `label:${label}`) ?? false;
  const labelText = lit && highlight ? highlight.mark(label) : label;
  const hasNote = (note !== undefined && note !== null && note !== false) || Boolean(description);
  const noteId = `${base}-note`;
  const errorId = `${base}-error`;
  const sheet = placement === 'sheet';
  const inPopover = sheet && desktopWindow && forced === null;
  const [summaryButton, setSummaryButton] = useState<HTMLButtonElement | null>(null);
  const popoverId = `${base}-popover`;
  const popoverBody = useRef<HTMLDivElement>(null);
  // Done, or a save that succeeds at once (`ids.closeSheet`). The bottom sheet gives the focus back
  // itself (its focus trap); the popover has none, so the row's value takes it here, as Escape does.
  const closeSheet = useCallback(() => {
    setSheetOpen(false);
    if (inPopover) summaryButton?.focus();
  }, [inPopover, summaryButton]);
  const closePopover = useCallback(
    (byKeyboard: boolean) => {
      setSheetOpen(false);
      if (byKeyboard) summaryButton?.focus();
    },
    [summaryButton],
  );
  useDismiss(inPopover && sheetOpen, rowRef, closePopover);
  useEffect(() => {
    if (!inPopover || !sheetOpen) return;
    const body = popoverBody.current;
    if (!body) return;
    // The focus goes in, to the control's first stop (the checked radio of a group), else the box.
    const first =
      body.querySelector<HTMLElement>('input:checked') ??
      body.querySelector<HTMLElement>('input, select, button, textarea, [tabindex="0"]');
    (first ?? body).focus();
  }, [inPopover, sheetOpen]);
  const ids: SettingRowIds = {
    closeSheet: sheet ? closeSheet : undefined,
    controlId: `${base}-control`,
    labelId: `${base}-label`,
    noteId,
    errorId,
    describedBy:
      [error ? errorId : null, hasNote ? noteId : null].filter(Boolean).join(' ') || undefined,
    invalid: Boolean(error),
  };
  const visibleNote = note !== undefined && note !== null && note !== false;
  const control = typeof children === 'function' ? children(ids) : children;
  // In a sheet row the control is not in the row, so nothing there for a `<label for>` to name.
  const labelIsFor = labelFor === 'field' && !sheet;
  const summaryId = `${base}-summary`;
  const summaryButtonId = `${base}-summary-button`;
  const changeId = `${base}-change`;
  const failureId = `${base}-failure`;
  const failed = sheet && Boolean(saveFailure);
  // The reason is said through the row's own description, not a second `aria-description`.
  const failureMark = {
    ...saveFailureProps(sheet ? saveFailure : null),
    'aria-description': undefined,
  };

  return (
    <div
      ref={rowRef}
      className={cx(
        styles.row,
        stack && styles.compact,
        styles[placement],
        phone && styles.phone,
        kind === 'slider' && styles.slider,
        lit && styles.lit,
        className,
      )}
      data-setting-path={path}
      data-setting-row={path ?? `label:${label}`}
      data-placement={placement}
      data-search-hit={lit ? '' : undefined}
    >
      <div className={styles.label}>
        {marked && <SettingMark />}
        {labelIsFor || sheet ? (
          // A choice row's label is its button's too: a press on the words opens the choice.
          <label id={ids.labelId} htmlFor={sheet ? summaryButtonId : ids.controlId}>
            {labelText}
          </label>
        ) : (
          <span id={ids.labelId}>{labelText}</span>
        )}
        {info !== undefined && (
          <InfoTip
            about={label}
            placement={stack ? 'bottom' : 'top'}
            align={stack ? 'start' : 'center'}
          >
            {info}
          </InfoTip>
        )}
        {reset && <SettingResetButton reset={reset} />}
        {badge}
      </div>
      {placement === 'below' && (
        // The slider reads its value out itself (aria-valuetext); this is the eye's copy.
        <span className={styles.labelValue} aria-hidden="true">
          {summary}
        </span>
      )}
      <div className={styles.control}>
        <div ref={lineRef} className={styles.line}>
          {sheet ? (
            <button
              ref={setSummaryButton}
              id={summaryButtonId}
              type="button"
              {...failureMark}
              className={cx(styles.summary, failed && SAVE_FAILED_CLASS)}
              aria-labelledby={`${ids.labelId} ${summaryId} ${changeId}`}
              aria-describedby={
                [ids.describedBy, failed ? failureId : null].filter(Boolean).join(' ') || undefined
              }
              data-invalid={ids.invalid || failed ? '' : undefined}
              aria-haspopup="dialog"
              aria-expanded={sheetOpen}
              aria-controls={inPopover && sheetOpen ? popoverId : undefined}
              data-setting-summary=""
              onClick={() => {
                setSheetOpen((was) => (inPopover ? !was : true));
              }}
            >
              <span id={summaryId} className={styles.summaryValue}>
                {summary}
              </span>
              <span id={changeId} className="sr-only">
                {t('settingRow.change')}
              </span>
              {failed && (
                <span id={failureId} className="sr-only">
                  {saveFailure?.reason}
                </span>
              )}
            </button>
          ) : (
            control
          )}
        </div>
        {error && (
          <p id={errorId} className={styles.error}>
            {error}
          </p>
        )}
        {hasNote && !noteAction && (
          <div id={noteId} className={visibleNote ? styles.note : 'sr-only'}>
            {description && <span className="sr-only">{description}</span>}
            {visibleNote && note}
          </div>
        )}
        {noteAction && (
          <div className={styles.note}>
            {hasNote && (
              <span id={noteId} className={visibleNote ? styles.noteWords : 'sr-only'}>
                {description && <span className="sr-only">{description}</span>}
                {visibleNote && note}
              </span>
            )}
            {noteAction}
          </div>
        )}
      </div>
      {inPopover && sheetOpen && (
        // On a desktop window: the same control in a popover by the row; Escape, a press outside or
        // Tab past its last control closes it, and a save that succeeds at once does too.
        <Popover
          anchor={summaryButton}
          id={popoverId}
          placement="bottom-end"
          role="dialog"
          aria-label={label}
          className={styles.choicePopover}
          onTabOut={() => {
            closePopover(true);
          }}
        >
          <div ref={popoverBody} tabIndex={-1} className={styles.sheetControl}>
            {labelFor === 'field' && (
              <label className="sr-only" htmlFor={ids.controlId}>
                {label}
              </label>
            )}
            {control}
          </div>
        </Popover>
      )}
      {sheet && !inPopover && sheetOpen && (
        // The same control as the row's, so a change is kept as the row keeps it (the page's draft
        // and its save bar); the sheet saves nothing itself, and Done or Escape closes it.
        <BottomSheet title={label} onClose={closeSheet}>
          <div className={styles.sheetControl}>
            {/* The sheet's title is the label for the eye; a field named by the row's label keeps its name here. */}
            {labelFor === 'field' && (
              <label className="sr-only" htmlFor={ids.controlId}>
                {label}
              </label>
            )}
            {control}
          </div>
          <div className={styles.sheetFoot}>
            <Button variant="primary" onClick={closeSheet}>
              {t('settingRow.done')}
            </Button>
          </div>
        </BottomSheet>
      )}
    </div>
  );
}
export interface SettingRowsSkeletonProps {
  /** The group it stands in, by its title: all a screen reader hears of the wait. */
  label: string;
  /** How many rows are about to come. */
  rows: number;
  /** How many `SettingNote`s stand over the rows. */
  notes?: number;
}

/**
 * The rows of a `SettingGroup` whose values are on their way: a label and a value each, on the
 * rows' own grid, so the card keeps its height and nothing jumps when they come.
 */
export function SettingRowsSkeleton({ label, rows, notes = 0 }: SettingRowsSkeletonProps) {
  const compact = useContext(CompactRows);
  return (
    <SkeletonGroup label={label}>
      {Array.from({ length: notes }, (_, at) => (
        <SettingNote key={at}>
          <Skeleton width="18em" />
        </SettingNote>
      ))}
      {Array.from({ length: rows }, (_, at) => (
        <div key={at} className={cx(styles.row, compact && styles.compact)}>
          <div className={styles.label}>
            {/* Labels differ in length: a column of equal bars reads as a table. */}
            <Skeleton width={at % 2 === 0 ? '6em' : '9em'} />
          </div>
          <div className={styles.control}>
            <div className={cx(styles.line, styles.skeletonValue)}>
              <Skeleton width={at % 3 === 1 ? '7em' : '5em'} />
            </div>
          </div>
        </div>
      ))}
    </SkeletonGroup>
  );
}

export interface SettingGroupProps {
  /** The bold heading of the group. */
  title?: string;
  /** What the group is for: an (i) tip after the heading. Explanations go here, not in text. */
  info?: ReactNode;
  /**
   * After the heading and its (i), on its line: a setting the whole group shows, its mark and reset
   * (`SettingMark`, `SettingResetButton`), as the Event types table's Alert list.
   */
  titleAfter?: ReactNode;
  /** Text under the heading: a value or a state only, never an explanation (use `info`). */
  description?: ReactNode;
  /** At the right of the heading: text links such as "Manage". */
  action?: ReactNode;
  /**
   * The card's own actions (Save, Send a test): its foot, under a hairline across the card, the
   * primary first. Every card with its own Save uses it; no screen builds its own save row.
   */
  footer?: ReactNode;
  /** `card` (default): a rounded raised card. `plain`: rows on the page, as a long list. */
  variant?: 'card' | 'plain';
  children: ReactNode;
  className?: string;
}

/** Related rows, in a card with an optional heading, or plain on the page. */
export function SettingGroup({
  title,
  info,
  titleAfter,
  description,
  action,
  footer,
  variant = 'card',
  children,
  className,
}: SettingGroupProps) {
  const titleId = useId();
  return (
    <section
      aria-labelledby={title ? titleId : undefined}
      className={cx(styles.group, variant === 'plain' && styles.plain, className)}
    >
      {(title || action) && (
        <div className={styles.groupHead}>
          {title && (
            <h3 id={titleId} className={styles.groupTitle}>
              {title}
            </h3>
          )}
          {title && info !== undefined && (
            <InfoTip about={title} placement="bottom" align="start" className={styles.headInfo}>
              {info}
            </InfoTip>
          )}
          {title && titleAfter !== undefined && (
            <span className={styles.groupTitleAfter}>{titleAfter}</span>
          )}
          {action && <div className={styles.groupAction}>{action}</div>}
        </div>
      )}
      {description && <div className={styles.groupDescription}>{description}</div>}
      {children}
      {footer !== undefined && <div className={styles.groupFooter}>{footer}</div>}
    </section>
  );
}

/**
 * A bold sub-heading that splits a long list of rows ("Advanced"). `info` is an (i) tip after it:
 * what the rows under it are for, instead of a paragraph.
 */
export function SettingSubheading({
  children,
  info,
  path,
  marked = false,
  reset,
  block,
}: {
  children: string;
  info?: ReactNode;
  /**
   * The setting whose control is the whole section under this heading (the model library's
   * Object detection list is `detection.model`): the heading is then that setting's one title, as
   * a row's label is. A search lights it, a link or a refusal focuses it, and it carries the
   * setting's mark and reset, so no row label repeats it under the heading.
   */
  path?: string;
  /** The setting's accent mark before the heading (set in this layer), as a row's. */
  marked?: boolean;
  /** The setting's reset after the heading, as a row's. */
  reset?: SettingReset;
  /** The module whose block in a camera's panel it opens (`data-module-block`): where a link to the block lands. */
  block?: string;
}) {
  const base = useId();
  const highlight = useContext(RowHighlightContext);
  const lit = path !== undefined && (highlight?.rows.has(path) ?? false);
  return (
    // The tip is beside the heading, not in it, so the heading's name stays its words.
    <div
      className={cx(styles.subheading, lit && styles.subheadingLit)}
      data-subheading=""
      data-module-block={block}
      data-setting-path={path}
      data-setting-row={path}
      data-search-hit={lit ? '' : undefined}
    >
      {/* One box for the label's parts, as a row's label column (it draws no box of its own). */}
      <div className={styles.subheadingLabel}>
        {marked && <SettingMark />}
        <h3
          // A setting's title is its label, as a row's (`-label`), for whatever reads a row's label.
          id={path === undefined ? undefined : `${base}-label`}
          className={styles.subheadingTitle}
          tabIndex={path === undefined ? undefined : -1}
          data-setting-heading={path === undefined ? undefined : ''}
        >
          {lit && highlight ? highlight.mark(children) : children}
        </h3>
        {info !== undefined && (
          <InfoTip about={children} placement="bottom" align="start">
            {info}
          </InfoTip>
        )}
        {reset && <SettingResetButton reset={reset} />}
      </div>
    </div>
  );
}

export interface SettingNoteProps {
  children: ReactNode;
  /** A small mark before the text, such as an (i). */
  icon?: LucideIcon;
  className?: string;
}

/**
 * A block of secondary text on a settings page: between cards, or inside one. It has no margin of
 * its own: the gap to its neighbours comes from the stack it sits in (a settings form, a page,
 * a panel), which spaces every card and note by one token. Use it instead of a bare paragraph.
 */
export function SettingNote({ children, icon, className }: SettingNoteProps) {
  return (
    <p className={cx(styles.settingNote, className)} data-setting-note="">
      {icon && <Icon icon={icon} size="sm" />}
      <span>{children}</span>
    </p>
  );
}
