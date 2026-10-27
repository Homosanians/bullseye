import { RotateCcw, type LucideIcon } from 'lucide-react';
import { createContext, useContext, useId, type ReactNode } from 'react';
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

/** Makes every row inside stacked (a side panel's settings). */
export const StackedRows = createContext(false);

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

/** The accent dot before a label: the value is set in this layer (a camera's override). */
export function SettingMark() {
  return <span className={styles.mark} aria-hidden="true" />;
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
  /** Always label over control, as in a narrow side panel (phone width stacks any row). */
  stacked?: boolean;
  className?: string;
}

/**
 * One setting: a label column of fixed width (with its (i) tip) and a control column. The control
 * sits in a 32 px line centred on the label's line; the note and the error go under it. Rows stack
 * the label over the control below 600 px. The row draws no card; a `SettingGroup` around rows
 * does, when the page wants one.
 */
export function SettingRow({
  label,
  info,
  badge,
  reset,
  labelFor = 'field',
  note,
  description,
  error,
  marked = false,
  path,
  children,
  stacked = false,
  className,
}: SettingRowProps) {
  const base = useId();
  const stack = useContext(StackedRows) || stacked;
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

  return (
    <div
      className={cx(styles.row, stack && styles.stacked, lit && styles.lit, className)}
      data-setting-path={path}
      data-setting-row={path ?? `label:${label}`}
      data-search-hit={lit ? '' : undefined}
    >
      <div className={styles.label}>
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
        <div className={styles.line}>
          {typeof children === 'function' ? children(ids) : children}
        </div>
        {error && (
          <p id={errorId} className={styles.error}>
            {error}
          </p>
        )}
        {hasNote && (
          <div id={noteId} className={visibleNote ? styles.note : 'sr-only'}>
            {description && <span className="sr-only">{description}</span>}
            {visibleNote && note}
          </div>
        )}
      </div>
    </div>
  );
}

export interface SettingGroupProps {
  /** The bold heading of the group. */
  title?: string;
  /** Text under the heading. */
  description?: ReactNode;
  /** At the right of the heading: text links such as "Manage". */
  action?: ReactNode;
  /** `card` (default): a rounded raised card. `plain`: rows on the page, as a long list. */
  variant?: 'card' | 'plain';
  children: ReactNode;
  className?: string;
}

/** Related rows, in a card with an optional heading, or plain on the page. */
export function SettingGroup({
  title,
  description,
  action,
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
          {action && <div className={styles.groupAction}>{action}</div>}
        </div>
      )}
      {description && <div className={styles.groupDescription}>{description}</div>}
      {children}
    </section>
  );
}

/** A bold sub-heading that splits a long list of rows ("Advanced"). */
export function SettingSubheading({ children }: { children: ReactNode }) {
  return <h3 className={styles.subheading}>{children}</h3>;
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
