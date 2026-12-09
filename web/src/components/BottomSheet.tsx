import { X } from 'lucide-react';
import { useId, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import styles from './BottomSheet.module.css';
import { Icon } from './Icon';
import { useFocusTrap } from './useFocusTrap';

export interface BottomSheetProps {
  title: string;
  /** Called on Escape, on the close button and on a press on the scrim above the sheet. */
  onClose: () => void;
  /** Right after the title, on its line: an (i) that explains the sheet. */
  titleAfter?: ReactNode;
  /** Icon actions in the title bar, before the close (a player's previous, next and download). */
  headerActions?: ReactNode;
  children: ReactNode;
}

/**
 * A sheet that rises from the bottom edge over a scrim, for the phone: the navigation's "More"
 * is one. Like the modal, it makes the page behind inert, holds the focus and closes on Escape.
 * It keeps clear of the home indicator with the safe-area inset. In full screen it is drawn inside
 * the element in full screen, the only one the browser draws then.
 */
export function BottomSheet({
  title,
  onClose,
  titleAfter,
  headerActions,
  children,
}: BottomSheetProps) {
  const titleId = useId();
  const scrim = useRef<HTMLDivElement>(null);
  const sheet = useRef<HTMLDivElement>(null);
  // With an (i) by the title the sheet itself takes the focus: its first stop would be the (i),
  // whose tip opens on focus and would cover the sheet's first rows unasked.
  useFocusTrap(scrim, sheet, {
    onEscape: onClose,
    initialFocus: titleAfter === undefined ? 'content' : 'container',
  });

  return createPortal(
    // The scrim is a pointer shortcut only; Escape and the close button do the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={scrim}
      className={styles.scrim}
      data-testid="sheet-scrim"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div
        ref={sheet}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={styles.sheet}
      >
        <div
          className={
            headerActions === undefined ? styles.head : `${styles.head} ${styles.withActions}`
          }
        >
          {titleAfter === undefined ? (
            <h2 id={titleId} className={styles.title}>
              {title}
            </h2>
          ) : (
            // The (i) stays beside the words; the line takes the room the actions leave.
            <span className={styles.titleLine}>
              <h2 id={titleId} className={styles.title}>
                {title}
              </h2>
              {titleAfter}
            </span>
          )}
          {headerActions}
          <button
            type="button"
            className={styles.close}
            aria-label="Close"
            data-modal-close=""
            onClick={onClose}
          >
            <Icon icon={X} size="sm" />
          </button>
        </div>
        {children}
      </div>
    </div>,
    // In full screen only the full-screen element is drawn: the sheet goes in it.
    document.fullscreenElement instanceof HTMLElement ? document.fullscreenElement : document.body,
  );
}
