import type { LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { Icon } from './Icon';
import styles from './FactRow.module.css';

/** The colour a fact row's icon says it in. */
export type FactTone = 'success' | 'danger' | 'warning' | 'muted' | 'neutral';

/**
 * A row that only says (approved with the "Why is this here?" panel): an icon
 * in its tone, the name at the left, the value at the right in secondary text; no chevron,
 * nothing to press. Long words wrap rather than run past the row. The icon is named (`mark`)
 * for a screen reader. A list item: it goes in a `FactList`.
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
    <li className={styles.row}>
      <span className={styles.icon} data-tone={tone} role="img" aria-label={mark}>
        <Icon icon={icon} size="sm" />
      </span>
      <span className={styles.label}>{label}</span>
      {value !== '' && <span className={styles.value}>{value}</span>}
    </li>
  );
}

/**
 * Fact rows as one bordered group, a hairline between two rows, named by `label` (its heading's
 * words). `note`, in place of rows, is one quiet line in the group.
 */
export function FactList({
  label,
  note = null,
  children,
}: {
  label: string;
  note?: string | null;
  children?: ReactNode;
}) {
  return (
    <ul className={styles.list} aria-label={label}>
      {note !== null ? <li className={styles.note}>{note}</li> : children}
    </ul>
  );
}
