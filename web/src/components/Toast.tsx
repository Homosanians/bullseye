import { CircleCheck, X, type LucideIcon } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Toast.module.css';

/**
 * Where toasts appear. It is a polite live region and must be in the page before
 * the first toast: a screen reader announces a region whose content changes, and
 * often not one that appears already filled. Render it always, with or without a toast.
 */
export function ToastRegion({ children, className }: { children: ReactNode; className?: string }) {
  return (
    <div role="status" data-toasts="" className={className}>
      {children}
    </div>
  );
}

export interface ToastProps {
  title: string;
  /** One or more `ToastRow`s. */
  children?: ReactNode;
  /** Adds the close button, and is called by it and by the timeout. */
  onDismiss?: () => void;
  /**
   * Dismisses the toast after this many milliseconds. The time does not run while
   * the pointer or the keyboard focus is on the toast. Needs `onDismiss`.
   */
  dismissAfterMs?: number;
  className?: string;
}

/** A short message that never takes the focus. Goes inside a `ToastRegion`. */
export function Toast({ title, children, onDismiss, dismissAfterMs, className }: ToastProps) {
  const [held, setHeld] = useState(false);
  const dismiss = useRef(onDismiss);

  useEffect(() => {
    dismiss.current = onDismiss;
  });

  useEffect(() => {
    if (dismissAfterMs === undefined || held) return;
    const timer = setTimeout(() => dismiss.current?.(), dismissAfterMs);
    return () => {
      clearTimeout(timer);
    };
  }, [dismissAfterMs, held]);

  const hold = () => {
    setHeld(true);
  };
  const release = () => {
    setHeld(false);
  };

  return (
    // Pointer and focus only pause the timeout; they are not a way to operate the toast.

    <div
      className={cx(styles.toast, className)}
      onMouseEnter={hold}
      onMouseLeave={release}
      onFocus={hold}
      onBlur={release}
    >
      <div className={styles.title}>
        <span className={styles.titleText}>{title}</span>
        {onDismiss && (
          <button type="button" className={styles.dismiss} aria-label="Dismiss" onClick={onDismiss}>
            <Icon icon={X} size="sm" />
          </button>
        )}
      </div>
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
