import { useId, type ReactNode, type Ref } from 'react';
import { cx } from './cx';
import styles from './Grouping.module.css';

/*
 * Grouping and spacing (design-system README): what belongs together sits close (`--space-row`),
 * what does not sits apart (`--space-group`), and a named section starts with a divider and a
 * heading. Screens build their panels from these and set no margins of their own.
 */

/**
 * The stack: groups, or named sections, one under the other and `--space-group` apart. Groups
 * with no name over them are the fields of a dialog's form, each field (its label and its
 * control) a group of its own; named sections each start after a divider.
 */
export function Groups({
  children,
  className,
  ref,
}: {
  children: ReactNode;
  className?: string;
  ref?: Ref<HTMLDivElement>;
}) {
  return (
    <div ref={ref} className={cx(styles.groups, className)}>
      {children}
    </div>
  );
}

/** A named section of groups: a group (for assistive technology) named by its heading. */
export function Section({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return (
    <section role="group" aria-labelledby={id} className={styles.section}>
      <h3 id={id} className={styles.sectionTitle}>
        {title}
      </h3>
      {children}
    </section>
  );
}

/**
 * One group: the controls of one setting or topic (a label and its control, a control and its
 * note, related switches), close together. `label` names it over its controls, with an `info`.
 */
export function Group({
  label,
  info,
  children,
}: {
  label?: string;
  info?: ReactNode;
  children: ReactNode;
}) {
  return (
    <div className={styles.group}>
      {label !== undefined && (
        <span className={styles.groupLabel}>
          {label}
          {info}
        </span>
      )}
      {children}
    </div>
  );
}
