import { ChevronRight, type LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from '../components/Icon';
import { Switch } from '../components/Switch';
import styles from './filters.module.css';

/**
 * A row of the editor's When or Then (the approved mockup): the label at the
 * left, the value at the right, then a chevron, as the row opens its panel.
 */
export function PanelRow({
  label,
  value,
  onOpen,
}: {
  label: string;
  value: string;
  onOpen?: () => void;
}) {
  return (
    <button
      type="button"
      className={styles.filtersSettingRow}
      aria-label={`${label}: ${value}`}
      onClick={onOpen}
    >
      <span className={styles.filtersSettingLabel}>{label}</span>
      <span className={styles.filtersSettingValue}>{value}</span>
      <span className={styles.filtersChevron} data-chevron="" aria-hidden="true">
        <Icon icon={ChevronRight} size="sm" />
      </span>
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
}: {
  label: string;
  /** Shown only when there is something to say ("Push, important"). */
  value?: string;
  /** A press on the value opens its panel. */
  onOpen?: () => void;
  /** The row's tooltip: what the switch does, in place of an info icon on the row. */
  title?: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
}): ReactNode {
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

/** The colour a fact row's icon says it in. */
export type FactTone = 'success' | 'danger' | 'warning' | 'muted' | 'neutral';

/**
 * A row that only says (the "Why is this here?" panel): an icon, the name at
 * the left, the value at the right in secondary text; no chevron, nothing to press. A list item:
 * its group is a `filtersGroup` list. The icon is named (`mark`) for a screen reader.
 */
export function FactRow({
  icon,
  tone,
  mark,
  label,
  value,
}: {
  icon: LucideIcon;
  tone: FactTone;
  mark: string;
  label: string;
  value: string;
}) {
  return (
    <li className={styles.filtersSettingRow} data-static="" data-fact="">
      <span className={styles.filtersFactIcon} data-tone={tone} role="img" aria-label={mark}>
        <Icon icon={icon} size="sm" />
      </span>
      <span className={styles.filtersFactLabel}>{label}</span>
      {value !== '' && <span className={styles.filtersFactValue}>{value}</span>}
    </li>
  );
}
