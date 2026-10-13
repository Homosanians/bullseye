import { X } from 'lucide-react';
import { useEffect, useId, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { Icon } from './Icon';
import styles from './Modal.module.css';

export interface ModalProps {
  title: string;
  /** Called on Escape, on the close button and on a press on the scrim. */
  onClose: () => void;
  /**
   * Where the focus goes when the dialog opens. `content` (default): the first field
   * or button of the content. `dialog`: the dialog itself, for content that is still
   * loading; the caller moves the focus on when the content is there.
   */
  initialFocus?: 'content' | 'dialog';
  children: ReactNode;
}

const FOCUSABLE =
  'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])';

/**
 * The centered 340 px dialog over a scrim that covers the whole viewport, top bar
 * and rail included. While it is open the page behind it is inert and does not
 * scroll; focus moves into the dialog, Tab stays inside it, Escape closes it, and
 * focus returns to where it was.
 */
export function Modal({ title, onClose, initialFocus = 'content', children }: ModalProps) {
  const titleId = useId();
  const scrim = useRef<HTMLDivElement>(null);
  const dialog = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  const startOn = useRef(initialFocus);

  useEffect(() => {
    close.current = onClose;
  });

  useEffect(() => {
    const previous = document.activeElement;
    const element = dialog.current;
    if (!element) return;

    // Everything beside the scrim is the page behind it. `inert` takes it out of the
    // Tab order, the pointer's reach and the accessibility tree; the Tab handling
    // below stays for browsers without `inert`.
    const behind = Array.from(document.body.children).filter(
      (sibling) => sibling !== scrim.current && !sibling.hasAttribute('inert'),
    );
    for (const sibling of behind) sibling.setAttribute('inert', '');
    const overflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';

    // The first field or button of the content; the close button only if there is nothing else.
    const targets = Array.from(element.querySelectorAll<HTMLElement>(FOCUSABLE));
    const first = targets.find((target) => !target.hasAttribute('data-modal-close'));
    (startOn.current === 'dialog' ? element : (first ?? element)).focus();

    function onKeyDown(event: KeyboardEvent) {
      if (!element) return;
      if (event.key === 'Escape') {
        event.stopPropagation();
        close.current();
        return;
      }
      if (event.key !== 'Tab') return;

      const focusable = Array.from(element.querySelectorAll<HTMLElement>(FOCUSABLE));
      const firstStop = focusable[0];
      const lastStop = focusable[focusable.length - 1];
      if (!firstStop || !lastStop) {
        event.preventDefault();
        return;
      }
      const active = document.activeElement;
      if (event.shiftKey && (active === firstStop || !element.contains(active))) {
        event.preventDefault();
        lastStop.focus();
      } else if (!event.shiftKey && (active === lastStop || !element.contains(active))) {
        event.preventDefault();
        firstStop.focus();
      }
    }

    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      for (const sibling of behind) sibling.removeAttribute('inert');
      document.body.style.overflow = overflow;
      // After `inert` is gone: an inert element cannot take the focus.
      if (previous instanceof HTMLElement) previous.focus();
    };
  }, []);

  return createPortal(
    // The scrim is a pointer shortcut only; Escape and the close button do the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions
    <div
      ref={scrim}
      className={styles.scrim}
      data-testid="scrim"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div
        ref={dialog}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={styles.modal}
      >
        {/* A div, not a header: outside the page layout a header would be a second banner landmark. */}
        <div className={styles.title}>
          <h2 id={titleId}>{title}</h2>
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
