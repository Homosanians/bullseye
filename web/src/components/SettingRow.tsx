import { RotateCcw } from 'lucide-react';
import { createContext, useContext, useId, type ReactNode } from 'react';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import { InfoTip } from './InfoTip';
import styles from './SettingRow.module.css';

/** The ids a row hands its control, so the label and the notes under it belong to the control. */
export interface SettingRowIds {
  /** Give it to the control as `id`: the row's label is a `<label for>` it. */
  controlId: string;
  /** For a control that is a group (radios, a segmented choice): `aria-labelledby`. */
  labelId: string;
  /** The notes under the control (source, hint); add it to the control's `aria-describedby`. */
  noteId: string;
}

/** Makes every row inside stacked (a side panel's settings). */
export const StackedRows = createContext(false);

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
  /** Small text under the control: where the value comes from, a hint, a warning. */
  note?: ReactNode;
  /** The control, or a function given the ids to wire it with. */
  children: ReactNode | ((ids: SettingRowIds) => ReactNode);
  /** Always label over control, as in a narrow side panel (phone width stacks any row). */
  stacked?: boolean;
  className?: string;
}

/**
 * One setting: a label column of fixed width (with its (i) tip) and a control column. Rows stack
 * the label over the control below 640 px. The row draws no card; a `SettingGroup` around rows
 * does, when the page wants one.
 */
export function SettingRow({
  label,
  info,
  badge,
  labelFor = 'field',
  note,
  children,
  stacked = false,
  className,
}: SettingRowProps) {
  const base = useId();
  const stack = useContext(StackedRows) || stacked;
  const ids: SettingRowIds = {
    controlId: `${base}-control`,
    labelId: `${base}-label`,
    noteId: `${base}-note`,
  };

  return (
    <div className={cx(styles.row, stack && styles.stacked, className)}>
      <div className={styles.label}>
        {labelFor === 'field' ? (
          <label id={ids.labelId} htmlFor={ids.controlId}>
            {label}
          </label>
        ) : (
          <span id={ids.labelId}>{label}</span>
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
        {badge}
      </div>
      <div className={styles.control}>
        {typeof children === 'function' ? children(ids) : children}
        {note !== undefined && note !== null && (
          <div id={ids.noteId} className={styles.note}>
            {note}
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

export interface SettingSourceProps {
  /** "Default", "Set here", "Inherits: 30 days", "Set for this camera". */
  text: string;
  /** Shown when the value is set in this layer: the link that returns it to inheriting. */
  onReset?: () => void;
  /** Names the reset for assistive technology: "Reset Total days to the default". */
  resetLabel?: string;
  /** The visible word of the reset link. */
  resetText?: string;
  disabled?: boolean;
}

/** Where a value comes from, with a reset link when it is set in this layer. */
export function SettingSource({
  text,
  onReset,
  resetLabel,
  resetText = 'Reset',
  disabled = false,
}: SettingSourceProps) {
  return (
    <span className={styles.source}>
      <span>{text}</span>
      {onReset && (
        <Button
          variant="link"
          className={styles.reset}
          aria-label={resetLabel}
          disabled={disabled}
          onClick={onReset}
        >
          <Icon icon={RotateCcw} size="xs" />
          {resetText}
        </Button>
      )}
    </span>
  );
}
