import { Children, useLayoutEffect, useRef, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './ActionLinks.module.css';

/**
 * Marks each link that starts a new line once the row wraps, so that its divider is not drawn:
 * a divider stands only between two links on one line (a wrapped "| Edit on
 * the full picture" read as a stray mark). Measured after layout and again on every resize.
 */
function useLineStarts(divided: boolean, count: number) {
  const row = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const element = row.current;
    if (!divided || element === null) return undefined;
    const mark = () => {
      let lastTop: number | null = null;
      for (const item of Array.from(element.children) as HTMLElement[]) {
        const top = item.offsetTop;
        const starts = lastTop !== null && top > lastTop;
        if (starts) item.setAttribute('data-line-start', '');
        else item.removeAttribute('data-line-start');
        lastTop = top;
      }
    };
    mark();
    if (typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(mark);
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, [divided, count]);
  return row;
}

/**
 * Text-link actions in a row, a short vertical divider between them: "Create new | Manage" under
 * a table, "Download  Restore" in a setting row. Give it `Button variant="link"`s or links. When
 * the row wraps, a link that starts a line has no divider before it.
 */
export function ActionLinks({
  children,
  divided = true,
  label,
  className,
}: {
  children: ReactNode;
  /** The short divider between the links (default); without it they are 16 px apart. */
  divided?: boolean;
  /** Names the group when its links need context ("Cameras"). */
  label?: string;
  className?: string;
}) {
  const items = Children.toArray(children).filter(Boolean);
  const row = useLineStarts(divided, items.length);
  return (
    <div
      ref={row}
      role={label ? 'group' : undefined}
      aria-label={label}
      className={cx(styles.links, divided && styles.divided, className)}
    >
      {items.map((item, index) => (
        <span key={index} className={styles.item}>
          {item}
        </span>
      ))}
    </div>
  );
}

export type StatusWordTone = 'success' | 'info' | 'warning' | 'danger' | 'muted';

/**
 * A status said in words, coloured where the colour carries meaning ("Online", "Offline",
 * "Excellent"). The text variants of the status colours pass 4.5:1.
 */
export function StatusText({
  tone,
  children,
  className,
}: {
  tone: StatusWordTone;
  children: ReactNode;
  className?: string;
}) {
  return <span className={cx(styles[tone], className)}>{children}</span>;
}
