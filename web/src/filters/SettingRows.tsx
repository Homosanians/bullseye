import { ChevronDown } from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from '../components/Icon';
import { cx } from '../components/cx';
import type { SaveFailure } from '../components/saveFailure';
import { Switch } from '../components/Switch';
import styles from './filters.module.css';
import list from './SwitchRow.module.css';

/**
 * A row of the editor's When or Then (the approved mockup): the label at the
 * left, the value at the right, then the disclosure's down caret, turned while open: the row opens
 * its editor in place, under it, and goes nowhere, so never a "›".
 */
export function PanelRow({
  label,
  value,
  onOpen,
  expanded,
}: {
  label: string;
  value: string;
  onOpen?: () => void;
  /** The row edits in place below it: said as expanded or not. */
  expanded?: boolean;
}) {
  return (
    <button
      type="button"
      className={styles.filtersSettingRow}
      aria-label={`${label}: ${value}`}
      onClick={onOpen}
      aria-expanded={expanded}
    >
      <span className={styles.filtersSettingLabel}>{label}</span>
      <span className={styles.filtersSettingValue}>{value}</span>
      <Icon
        icon={ChevronDown}
        size="sm"
        className={cx(styles.filtersCaret, expanded === true && styles.filtersCaretOpen)}
      />
    </button>
  );
}

/**
 * A switch row: the label at the left, a short value (a press on it may open a panel), the switch
 * at the right end. The switch is named by the label.
 */
export function SwitchRow({
  label,
  value,
  onOpen,
  title,
  checked,
  disabled,
  onChange,
  detail,
  leading,
  meta,
  quiet = false,
  saveFailure = null,
}: {
  label: string;
  /** Shown only when there is something to say ("Push, important"). */
  value?: string;
  /** A press on the value opens its panel; with `detail`, a press on the row's name does. */
  onOpen?: () => void;
  /** The row's tooltip: what the switch does, in place of an info icon on the row. */
  title?: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
  /**
   * The list form (the Notifications tab): a 52 px row, this line in secondary
   * text under the name ("Normal, e-mail only"), and the name, the line and `meta` one button
   * that opens the row's panel. `value` is not shown in this form.
   */
  detail?: string;
  /** Before the name in the list form: an `IconTile`, for the box's own notices only. */
  leading?: ReactNode;
  /** Small and muted at the right of the list form, before the switch ("22:14", "12 d"). */
  meta?: string;
  /** The list form drawn quieter: a row that is off. */
  quiet?: boolean;
  /** The switch's own save failed (README rule 23). */
  saveFailure?: SaveFailure | null;
}): ReactNode {
  if (detail !== undefined) {
    const words = (
      <>
        <span className={list.text}>
          <span className={list.name} title={label}>
            {label}
          </span>
          <span className={list.detail} title={detail}>
            {detail}
          </span>
        </span>
        {meta !== undefined && meta !== '' && <span className={list.meta}>{meta}</span>}
      </>
    );
    return (
      <div
        className={cx(styles.filtersSettingRow, list.row)}
        data-static=""
        data-switch-row=""
        data-quiet={quiet ? '' : undefined}
        title={title}
      >
        {leading}
        {onOpen === undefined ? (
          <span className={list.main}>{words}</span>
        ) : (
          <button type="button" className={list.main} onClick={onOpen}>
            {words}
          </button>
        )}
        <span className={styles.filtersSwitchEnd}>
          <Switch
            label={label}
            hideLabel
            checked={checked}
            disabled={disabled}
            onChange={onChange}
            saveFailure={saveFailure}
          />
        </span>
      </div>
    );
  }
  return (
    <div className={styles.filtersSettingRow} data-static="" data-switch-row="" title={title}>
      <span className={styles.filtersSettingLabel}>{label}</span>
      {value !== undefined && value !== '' && onOpen !== undefined ? (
        <button
          type="button"
          className={styles.filtersSettingValueButton}
          aria-label={`${label}: ${value}`}
          onClick={onOpen}
        >
          {value}
        </button>
      ) : (
        <span className={styles.filtersSettingValue}>{value ?? ''}</span>
      )}
      <span className={styles.filtersSwitchEnd}>
        <Switch label={label} hideLabel checked={checked} disabled={disabled} onChange={onChange} />
      </span>
    </div>
  );
}

/** The read-only row of the same panels: the shared `FactRow` (components/FactRow). */
export { FactList, FactRow, type FactTone } from '../components/FactRow';
