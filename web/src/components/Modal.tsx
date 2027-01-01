import { X } from 'lucide-react';
import { useId, useLayoutEffect, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { Icon } from './Icon';
import { cx } from './cx';
import styles from './Modal.module.css';
import { useOpeningPress } from './openingPress';
import { useFocusTrap } from './useFocusTrap';

export interface ModalProps {
  /** Words, or words with a `NameChip` when the title names a person ("Set a password for …"). */
  title: ReactNode;
  /**
   * Called on Escape, on the close button and on a press on the scrim. It is a request: a dialog that holds what cannot be
   * had again asks first (a `ConfirmDialog` over it) and stays until the answer.
   */
  onClose: () => void;
  /**
   * Where the focus goes when the dialog opens. `content` (default): the first field
   * or button of the content. `dialog`: the dialog itself, for content that is still
   * loading; the caller moves the focus on when the content is there. `title`: the dialog's
   * title, for a progress window with no field to start on.
   */
  initialFocus?: 'content' | 'dialog' | 'title';
  /** On a phone, a short question rises from the bottom instead of filling the screen. */
  compact?: boolean;
  /** `wide`: room for a picture (`--size-modal-wide`) instead of the 340 px dialog. */
  size?: 'default' | 'wide';
  /**
   * Icon actions in the title bar, before the close (a player's previous, next and download): the
   * title then sits at the start of the bar, not centred.
   */
  headerActions?: ReactNode;
  children: ReactNode;
}

/**
 * A field that takes the focus is brought into view, after the on-screen keyboard has had time
 * to open and shrink the viewport (it does not, on a wide screen, where nothing is covered).
 */
/**
 * The centered 340 px dialog over a scrim that covers the whole viewport, top bar
 * and rail included. While it is open the page behind it is inert and does not
 * scroll; focus moves into the dialog, Tab stays inside it, Escape closes it, and
 * focus returns to where it was.
 */
export function Modal({
  title,
  onClose,
  initialFocus = 'content',
  compact = false,
  size = 'default',
  headerActions,
  children,
}: ModalProps) {
  const titleId = useId();
  const isOpeningPress = useOpeningPress();
  const scrim = useRef<HTMLDivElement>(null);
  const dialog = useRef<HTMLDivElement>(null);
  // On the page's own events, not React's: content that is drawn into an element the dialog only holds
  // (the filter editor) tells its React parents, which the dialog is not. Before the trap, which
  // gives the first field the focus.
  useLayoutEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    let settle: ReturnType<typeof setTimeout> | undefined;
    const clearSettle = () => {
      clearTimeout(settle);
    };
    const keepInView = ({ target: field }: globalThis.FocusEvent) => {
      if (!(field instanceof HTMLInputElement || field instanceof HTMLTextAreaElement)) return;
      clearSettle();
      settle = setTimeout(() => {
        if (document.activeElement === field && typeof field.scrollIntoView === 'function') {
          field.scrollIntoView({ block: 'center', behavior: 'smooth' });
        }
      }, 300);
    };
    element.addEventListener('focusin', keepInView);
    element.addEventListener('focusout', clearSettle);
    return () => {
      clearSettle();
      element.removeEventListener('focusin', keepInView);
      element.removeEventListener('focusout', clearSettle);
    };
  }, []);
  useFocusTrap(scrim, dialog, {
    onEscape: onClose,
    initialFocus: initialFocus === 'content' ? 'content' : 'container',
  });
  const heading = useRef<HTMLHeadingElement>(null);
  // After the trap has focused the dialog, the title takes the focus: a screen reader reads it,
  // and nothing in the dialog's text shows a caret.
  useLayoutEffect(() => {
    if (initialFocus === 'title') heading.current?.focus();
  }, [initialFocus]);

  return createPortal(
    // The scrim is a pointer shortcut only; Escape and the close button do the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={scrim}
      className={styles.scrim}
      data-testid="scrim"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget && !isOpeningPress(event)) onClose();
      }}
    >
      <div
        ref={dialog}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={cx(styles.modal, compact && styles.compact, size === 'wide' && styles.wide)}
      >
        {/* A div, not a header: outside the page layout a header would be a second banner landmark. */}
        <div className={cx(styles.title, headerActions !== undefined && styles.withActions)}>
          <h2 ref={heading} id={titleId} tabIndex={-1} className={styles.heading}>
            {title}
          </h2>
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
    document.body,
  );
}

/**
 * The modal's button row: 20 px above, equal-width `block` buttons 8 px apart,
 * secondary left, primary right. Goes last inside the modal, or inside its form.
 */
export function ModalActions({ children }: { children: ReactNode }) {
  return <div className={styles.actions}>{children}</div>;
}
