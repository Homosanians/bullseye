import { ChevronDown } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { useBusyAfterDelay } from './busyDelay';
import { cx } from './cx';
import { Icon } from './Icon';
import { InfoTip } from './InfoTip';
import styles from './Collapsible.module.css';
import { TitleCount, type CountValue } from './TitleCount';

export interface CollapsibleProps {
  title: string;
  /** How many rows it holds, after its title (`TitleCount`), seen whether open or not. */
  count?: CountValue;
  /** Text under the title, shown whether open or not (a collapsible card's summary). */
  description?: ReactNode;
  /**
   * An (i) right after the title, outside the toggle: what the section holds, a short line for each part. The toggle
   * still takes a press anywhere on the heading row; the chevron stays at the row's end.
   */
  info?: ReactNode;
  defaultOpen?: boolean;
  /**
   * Opens it, and keeps it open while true: it holds a refused setting that must be seen, or a
   * row asked for. It then stays open until closed.
   */
  forceOpen?: boolean;
  /**
   * Open or closed as the caller keeps it (a state remembered, or opened from elsewhere on the
   * page), with `onOpenChange` told of each press. Absent: it keeps its own state.
   */
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  /**
   * `section` (default): a heading row with a chevron. `card`: the same in a rounded card.
   * `link`: a quiet link with its chevron after the words ("Why is this here?"), no rule above.
   */
  variant?: 'section' | 'card' | 'link';
  /**
   * What opening it asked for is still to come (README rule 24): past --motion-busy-delay the
   * chevron's place shows the busy spinner and the toggle is `aria-busy`. Never a status line.
   */
  waiting?: boolean;
  children: ReactNode;
  className?: string;
  /** The id of its outer box, for a link that goes to it. */
  id?: string;
}

/**
 * A section that opens and closes ("Advanced", "How it works", "Storage per camera"). The heading
 * holds a button with `aria-expanded` that controls the content; closed content is not rendered.
 */
export function Collapsible({
  title,
  count,
  description,
  info,
  defaultOpen = false,
  forceOpen = false,
  open: held,
  onOpenChange,
  variant = 'section',
  children,
  className,
  id,
  waiting = false,
}: CollapsibleProps) {
  const late = useBusyAfterDelay(waiting);
  const [opened, setOpen] = useState(defaultOpen || forceOpen);
  // Opened for a reason, it stays open after the reason goes: closing it is the person's choice.
  if (forceOpen && !opened) setOpen(true);
  const open = (held ?? opened) || forceOpen;
  const contentId = useId();
  const end = late.busy ? (
    <span className={styles.spinnerSlot} data-spinner="" aria-hidden="true">
      <span className={styles.spinner} />
    </span>
  ) : (
    <Icon icon={ChevronDown} size="sm" className={cx(styles.chevron, open && styles.open)} />
  );

  return (
    <div
      id={id}
      className={cx(
        styles.collapsible,
        variant === 'card' && styles.card,
        variant === 'link' && styles.link,
        className,
      )}
    >
      <h3 className={cx(styles.heading, info !== undefined && styles.withInfo)}>
        <button
          type="button"
          aria-expanded={open}
          aria-controls={contentId}
          aria-busy={late.busy || undefined}
          className={cx(styles.toggle, late.timer.className)}
          onAnimationEnd={late.timer.onAnimationEnd}
          onClick={() => {
            setOpen(!open);
            onOpenChange?.(!open);
          }}
        >
          <span className={styles.title}>
            {count === undefined ? title : <TitleCount title={title} count={count} />}
          </span>
          {info === undefined && end}
        </button>
        {info !== undefined && (
          <>
            <InfoTip about={title} placement="bottom" align="start" className={styles.info}>
              {info}
            </InfoTip>
            {/* The row's end, as without the tip: the toggle's press area covers it. */}
            <span className={styles.end}>{end}</span>
          </>
        )}
      </h3>
      {description && <div className={styles.description}>{description}</div>}
      <div id={contentId} className={styles.content} hidden={!open}>
        {open && children}
      </div>
    </div>
  );
}
