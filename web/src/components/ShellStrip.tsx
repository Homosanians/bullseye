import type { ReactNode } from 'react';
import { cx } from './cx';
import styles from './ShellStrip.module.css';

/** The strip's own parts, for what goes in it: its words (they truncate first) and its actions (they never shrink). */
export const shellStripText = styles.text;
export const shellStripAction = styles.action;

/**
 * The shell's one row under the top bar (patterns/feedback.md, Connection; patterns/system.md,
 * Updates): one calm line, muted words on the raised surface, that pushes the screen down and never
 * covers it. It says one thing at a time: the connection first (`ConnectionBar`), else a newer
 * release to an admin (`UpdateNotice`). Never two strips: the shell's `--shell-top` counts one.
 */
export function ShellStrip({
  placement = 'page',
  testId,
  children,
}: {
  /** The shell's row under the top bar (the app); `inline` on its own (the design system page). */
  placement?: 'page' | 'inline';
  testId: string;
  children: ReactNode;
}) {
  return (
    <div
      className={cx(styles.bar, placement === 'inline' && styles.inline)}
      data-testid={testId}
      // The shell's strip moves --shell-top down by its height (ShellStrip.module.css).
      data-shell-notice={placement === 'page' ? '' : undefined}
    >
      {children}
    </div>
  );
}
