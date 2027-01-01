import { useLayoutEffect, useRef, type ReactNode } from 'react';
import styles from './SavingFields.module.css';

export interface SavingFieldsProps {
  /** The save is on its way, until it is answered. */
  busy: boolean;
  /** The layout of the fields, where they have one of their own. */
  className?: string;
  /** The fields alone: Cancel and the busy button stay outside, and keep working. */
  children: ReactNode;
}

/**
 * The fields of a form that closes, or moves on, once its save is answered: they take nothing while
 * the save is on its way, so nothing typed meanwhile can be lost with the form. A form that stays on
 * screen takes changes and keeps them (`changedSince`).
 *
 * A field that had the focus gets it back with the answer. The dialog holds it meanwhile, so that
 * Escape and Tab go on from there and not from the page.
 */
export function SavingFields({ busy, className, children }: SavingFieldsProps) {
  const fields = useRef<HTMLFieldSetElement>(null);
  const focused = useRef<{ field: HTMLElement; meanwhile: Element | null } | null>(null);
  useLayoutEffect(() => {
    if (busy) {
      const field = document.activeElement;
      if (!(field instanceof HTMLElement) || fields.current?.contains(field) !== true) return;
      const dialog = field.closest<HTMLElement>('[role="dialog"]');
      dialog?.focus({ preventScroll: true });
      focused.current = { field, meanwhile: dialog };
      return;
    }
    const was = focused.current;
    focused.current = null;
    if (was === null) return;
    // Somebody who went on to Cancel meanwhile stays there.
    const now = document.activeElement;
    if (now === null || now === document.body || now === was.meanwhile || now === was.field)
      was.field.focus({ preventScroll: true });
  }, [busy]);
  return (
    <fieldset ref={fields} role="none" disabled={busy} className={className ?? styles.fields}>
      {children}
    </fieldset>
  );
}
