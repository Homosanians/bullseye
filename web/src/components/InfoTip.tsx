import { Info } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './InfoTip.module.css';

export interface InfoTipProps {
  /** What the tip is about, for the button's name: "More about Total days". */
  about: string;
  /** One or more short paragraphs. Plain text: a tip holds no links or controls. */
  children: ReactNode;
  /** Opens above the button (default) or below it, when the tip would leave the top of a panel. */
  placement?: 'top' | 'bottom';
  /** `center` (default) over the button, or `start`: from the button's left edge, for a narrow column. */
  align?: 'center' | 'start';
  className?: string;
}

/**
 * The (i) after a label. A real button, so it is reached by Tab; the tip opens while the button
 * is hovered or focused and closes on Escape or when both leave. The tip is the button's
 * description (`aria-describedby`), so a screen reader reads it when the button is reached, and
 * it stays in the page while closed, so the description is always there.
 */
export function InfoTip({
  about,
  children,
  placement = 'top',
  align = 'center',
  className,
}: InfoTipProps) {
  const tipId = useId();
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const [dismissed, setDismissed] = useState(false);
  const open = (hovered || focused) && !dismissed;

  return (
    // Pointer events only open and close the tip; the button inside is the control.
    <span
      className={cx(styles.wrap, align === 'start' && styles.wrapStart, className)}
      onMouseEnter={() => {
        setHovered(true);
        if (!focused) setDismissed(false);
      }}
      onMouseLeave={() => {
        setHovered(false);
      }}
    >
      <button
        type="button"
        className={styles.button}
        aria-label={`More about ${about}`}
        aria-describedby={tipId}
        onFocus={() => {
          setFocused(true);
          if (!hovered) setDismissed(false);
        }}
        onBlur={() => {
          setFocused(false);
        }}
        onKeyDown={(event) => {
          if (event.key === 'Escape' && open) {
            // Closes the tip only: a dialog or panel around it stays open.
            event.stopPropagation();
            setDismissed(true);
          }
        }}
      >
        <Icon icon={Info} size="sm" />
      </button>
      <span
        id={tipId}
        role="tooltip"
        className={cx(
          styles.tip,
          placement === 'bottom' && styles.bottom,
          align === 'start' && styles.start,
        )}
        data-open={open ? '' : undefined}
      >
        {children}
      </span>
    </span>
  );
}
