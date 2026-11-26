import { RotateCcw, type LucideIcon } from 'lucide-react';
import {
  createContext,
  useContext,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
  type RefObject,
} from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import { InfoTip } from './InfoTip';
import styles from './SettingRow.module.css';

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
}

/** Makes every row inside compact: the label left, the control at the right end (a side panel). */
export const CompactRows = createContext(false);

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
 * Whether a compact row's control has no room beside its label (it would wrap): the row then
 * puts the label on top and the control under it, from the left. CSS cannot see a wrap, so the row measures itself as it would lie on one line.
 */
function useWrapped(
  row: RefObject<HTMLDivElement | null>,
  label: RefObject<HTMLDivElement | null>,
  line: RefObject<HTMLDivElement | null>,
  enabled: boolean,
): boolean {
  const [wrapped, setWrapped] = useState(false);
  const remeasure = useRef<(() => void) | null>(null);
  useLayoutEffect(() => {
    const box = row.current;
    const head = label.current;
    const control = line.current;
    if (!enabled || !box || !head || !control) return;
    const wideClass = styles.wide ?? '';
    const measure = () => {
      // Measured as one line would lie: without the stacked look this hook may have set.
      const stacked = wideClass !== '' && box.classList.contains(wideClass);
      if (stacked) box.classList.remove(wideClass);
      const next = control.getBoundingClientRect().top >= head.getBoundingClientRect().bottom;
      if (stacked) box.classList.add(wideClass);
      setWrapped(next);
    };
    measure();
    remeasure.current = measure;
    if (typeof ResizeObserver === 'undefined') return;
    // The row's width, and the control's own size: stacked, the line is full width and does not
    // change when what is in it shrinks, so its children are watched too.
    const observer = new ResizeObserver(measure);
    observer.observe(box);
    observer.observe(control);
    for (const child of control.children) observer.observe(child);
    return () => {
      remeasure.current = null;
      observer.disconnect();
    };
  }, [row, label, line, enabled]);
  // A render can change the label or swap the control: measured again after each.
  useLayoutEffect(() => {
    remeasure.current?.();
  });
  return enabled && wrapped;
}

export interface SettingRowProps {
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
   * A control too wide to sit beside its label (a slider, a table, a list of radios): in a
   * compact row it goes under the label at the full width. Everything else stays on the right.
   */
  wide?: boolean;
  className?: string;
}

/**
 * One setting: a label column of fixed width (with its (i) tip) and a control column. The control
 * sits in a 32 px line centred on the label's line; the note and the error go under it. Compact
 * (inside `CompactRows`, and any row below 1024 px) the label is on the left and the control at
 * the right end of its line; only a `wide` control goes under the label. The row draws no card; a
 * `SettingGroup` around rows does, when the page wants one.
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
  wide = false,
  className,
}: SettingRowProps) {
  const base = useId();
  const rowRef = useRef<HTMLDivElement>(null);
  const labelRef = useRef<HTMLDivElement>(null);
  const lineRef = useRef<HTMLDivElement>(null);
  const stack = useContext(CompactRows);
  const highlight = useContext(RowHighlightContext);
  const lit = highlight?.rows.has(path ?? `label:${label}`) ?? false;
  const labelText = lit && highlight ? highlight.mark(label) : label;
  const hasNote = (note !== undefined && note !== null && note !== false) || Boolean(description);
  const noteId = `${base}-note`;
  const errorId = `${base}-error`;
  const ids: SettingRowIds = {
    controlId: `${base}-control`,
    labelId: `${base}-label`,
    noteId,
    errorId,
    describedBy:
      [error ? errorId : null, hasNote ? noteId : null].filter(Boolean).join(' ') || undefined,
    invalid: Boolean(error),
  };
  const visibleNote = note !== undefined && note !== null && note !== false;
  const wrapped = useWrapped(rowRef, labelRef, lineRef, !wide);

  return (
    <div
      ref={rowRef}
      className={cx(
        styles.row,
        stack && styles.compact,
        (wide || wrapped) && styles.wide,
        lit && styles.lit,
        className,
      )}
      data-setting-path={path}
      data-setting-row={path ?? `label:${label}`}
      data-search-hit={lit ? '' : undefined}
    >
      <div ref={labelRef} className={styles.label}>
        {marked && <SettingMark />}
        {labelFor === 'field' ? (
          <label id={ids.labelId} htmlFor={ids.controlId}>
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
      <div className={styles.control}>
        <div ref={lineRef} className={styles.line}>
          {typeof children === 'function' ? children(ids) : children}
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
    </div>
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
