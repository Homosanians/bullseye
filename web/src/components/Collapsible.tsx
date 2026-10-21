import { ChevronDown } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Collapsible.module.css';

export interface CollapsibleProps {
  title: string;
  /** Text under the title, shown whether open or not (a collapsible card's summary). */
  description?: ReactNode;
  defaultOpen?: boolean;
  /**
   * Opens it, and keeps it open while true: it holds a refused setting that must be seen, or a
   * row asked for. It then stays open until closed.
   */
  forceOpen?: boolean;
  /** `section` (default): a heading row with a chevron. `card`: the same in a rounded card. */
  variant?: 'section' | 'card';
  children: ReactNode;
  className?: string;
}

/**
 * A section that opens and closes ("Advanced", "How it works"). The heading holds a button with
 * `aria-expanded` that controls the content; closed content is not rendered.
 */
export function Collapsible({
  title,
  description,
  defaultOpen = false,
  forceOpen = false,
  variant = 'section',
  children,
  className,
}: CollapsibleProps) {
  const [opened, setOpen] = useState(defaultOpen || forceOpen);
  // Opened for a reason, it stays open after the reason goes: closing it is the person's choice.
  if (forceOpen && !opened) setOpen(true);
  const open = opened || forceOpen;
  const contentId = useId();

  return (
    <div className={cx(styles.collapsible, variant === 'card' && styles.card, className)}>
      <h3 className={styles.heading}>
        <button
          type="button"
          aria-expanded={open}
          aria-controls={contentId}
          className={styles.toggle}
          onClick={() => {
            setOpen((was) => !was);
          }}
        >
          <span className={styles.title}>{title}</span>
          <Icon icon={ChevronDown} size="sm" className={cx(styles.chevron, open && styles.open)} />
        </button>
      </h3>
      {description && <div className={styles.description}>{description}</div>}
      <div id={contentId} className={styles.content} hidden={!open}>
        {open && children}
      </div>
    </div>
  );
}
