import { CircleAlert } from 'lucide-react';
import type { ReactNode, Ref } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './ErrorBlock.module.css';

export interface ErrorBlockProps {
  /** One short line of what failed ("No camera answered at that address"): the only danger-coloured words. */
  title: string;
  /** Why, in plain words, as normal secondary text under the title. */
  detail?: string | null;
  /** What to do. One hint is a sentence; two or more are steps, a list. */
  hints?: readonly string[];
  /** After the hints, in the same secondary text: a "Details" disclosure. */
  children?: ReactNode;
  id?: string;
  /** For a step that moves the focus to the explanation. */
  ref?: Ref<HTMLDivElement>;
  className?: string;
}

/**
 * A failure in a form, a dialog or a finder (patterns/feedback.md, Error): a danger icon and one
 * short title in the danger colour, then the reason and the hint as secondary text under the
 * title's words. A single hint is never a one-item list. An alert, so it is said when it appears.
 */
export function ErrorBlock({
  title,
  detail,
  hints = [],
  children,
  id,
  ref,
  className,
}: ErrorBlockProps) {
  const [onlyHint] = hints;
  return (
    <div
      id={id}
      ref={ref}
      tabIndex={ref ? -1 : undefined}
      role="alert"
      className={cx(styles.block, className)}
    >
      <div className={styles.title}>
        <Icon icon={CircleAlert} size="sm" className={styles.icon} />
        <strong>{title}</strong>
      </div>
      {(detail || hints.length > 0 || children) && (
        <div className={styles.body} data-testid="error-block-body">
          {detail && <p>{detail}</p>}
          {hints.length === 1 && <p>{onlyHint}</p>}
          {hints.length > 1 && (
            <ul>
              {hints.map((hint) => (
                <li key={hint}>{hint}</li>
              ))}
            </ul>
          )}
          {children}
        </div>
      )}
    </div>
  );
}
