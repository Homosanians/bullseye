import { CircleCheck, type LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Toast.module.css';

export interface ToastProps {
  title: string;
  /** One or more `ToastRow`s. */
  children?: ReactNode;
  className?: string;
}

/** A status message: announced politely by screen readers, never takes focus. */
export function Toast({ title, children, className }: ToastProps) {
  return (
    <div role="status" className={cx(styles.toast, className)}>
      <div className={styles.title}>{title}</div>
      {children}
    </div>
  );
}

export interface ToastRowProps {
  icon?: LucideIcon;
  /** Ends the row with the green check circle. */
  done?: boolean;
  children: ReactNode;
}

export function ToastRow({ icon, done = false, children }: ToastRowProps) {
  return (
    <div className={styles.row}>
      {icon && <Icon icon={icon} className={styles.icon} />}
      <span className={styles.text}>{children}</span>
      {done && (
        <>
          <Icon icon={CircleCheck} className={styles.done} />
          <span className="sr-only">Done</span>
        </>
      )}
    </div>
  );
}
