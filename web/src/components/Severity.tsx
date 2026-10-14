import { cx } from './cx';
import styles from './Severity.module.css';

export type SeverityLevel = 1 | 2 | 3 | 4;

const WORD: Record<SeverityLevel, string> = {
  1: 'Information',
  2: 'Notice',
  3: 'Warning',
  4: 'Critical',
};

export interface SeverityProps {
  level: SeverityLevel;
  /** The word read out; defaults to Information, Notice, Warning, Critical. */
  label?: string;
  className?: string;
}

/**
 * Severity as four short segments, the first `level` of them filled in the level's colour
 * (success, accent, warning, danger). Drawn by us; read out as "Severity: Warning, 3 of 4".
 */
export function Severity({ level, label, className }: SeverityProps) {
  return (
    <span
      role="img"
      aria-label={`Severity: ${label ?? WORD[level]}, ${level} of 4`}
      data-level={level}
      className={cx(styles.severity, styles[`level${level}`], className)}
    >
      {[1, 2, 3, 4].map((segment) => (
        <span key={segment} className={cx(styles.segment, segment <= level && styles.filled)} />
      ))}
    </span>
  );
}
