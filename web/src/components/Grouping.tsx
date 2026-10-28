import { useId, type ReactNode, type Ref } from 'react';
import { cx } from './cx';
import styles from './Grouping.module.css';

/*
 * Grouping and spacing (design-system README): what belongs together sits close (`--space-row`),
 * what does not sits apart (`--space-group`), and a named section starts with a divider and a
 * heading. Screens build their panels from these and set no margins of their own.
 */

/** Named sections, one under the other, each after a divider. */
export function Sections({
  children,
  className,
  ref,
}: {
  children: ReactNode;
  className?: string;
  ref?: Ref<HTMLDivElement>;
}) {
  return (
    <div ref={ref} className={cx(styles.sections, className)}>
      {children}
    </div>
  );
}

/**
 * Groups with no name over them, one under the other and `--space-group` apart: the fields of a
 * dialog's form, each field (its label and its control) a group of its own.
 */
export function Groups({ children, className }: { children: ReactNode; className?: string }) {
  return <div className={cx(styles.groups, className)}>{children}</div>;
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
