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
 * With the answer the focus goes to the field that was refused, else back to the one that had it. The
 * dialog holds it meanwhile, so that Escape and Tab go on from there and not from the page. A form
 * that wants it elsewhere moves it in an effect: at the answer itself its fields are still off.
 */
export function SavingFields({ busy, className, children }: SavingFieldsProps) {
  const fields = useRef<HTMLFieldSetElement>(null);
  const focused = useRef<{ field: HTMLElement; meanwhile: Element | null } | null>(null);
  /** What was marked at the press, while a save is on its way: an older refusal, not this answer's. */
  const marked = useRef<Set<Element> | null>(null);
  useLayoutEffect(() => {
    const marks = [
      ...(fields.current?.querySelectorAll<HTMLElement>('[aria-invalid="true"]') ?? []),
    ];
    if (busy) {
      marked.current = new Set(marks);
      const field = document.activeElement;
      if (!(field instanceof HTMLElement) || fields.current?.contains(field) !== true) return;
      const dialog = field.closest<HTMLElement>('[role="dialog"]');
      dialog?.focus({ preventScroll: true });
      focused.current = { field, meanwhile: dialog };
      return;
    }
    const was = focused.current;
    focused.current = null;
    const before = marked.current;
    marked.current = null;
    const refused = before === null ? undefined : marks.find((field) => !before.has(field));
    refused?.focus();
    if (was === null || (refused && document.activeElement === refused)) return;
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
