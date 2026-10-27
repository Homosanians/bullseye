import { useId, type ReactNode, type Ref } from 'react';
import { cx } from './cx';
import styles from './ControlList.module.css';

/**
 * The rows of a narrow panel (a popover, a phone sheet), label over control: the design system's
 * control list. Its groups are split by a divider and a heading.
 */
export function ControlList({
  children,
  className,
  ref,
}: {
  children: ReactNode;
  className?: string;
  ref?: Ref<HTMLDivElement>;
}) {
  return (
    <div ref={ref} className={cx(styles.list, className)}>
      {children}
    </div>
  );
}

/** One group of a control list, under its heading: a group with the heading as its name. */
export function ControlGroup({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return (
    <section role="group" aria-labelledby={id} className={styles.group}>
      <h3 id={id} className={styles.title}>
        {title}
      </h3>
      {children}
    </section>
  );
}

/**
 * Switches one after another in a group: 32 px lines with no gap between them, so that they read
 * as one list and not as groups of their own.
 */
export function ControlRun({ children }: { children: ReactNode }) {
  return <div className={styles.run}>{children}</div>;
}
