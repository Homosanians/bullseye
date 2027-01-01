import { Component, createRef, type ReactNode } from 'react';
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
 *
 * A class for `getSnapshotBeforeUpdate`, which no hook gives: some browsers take the focus from a field
 * the moment it is switched off, before any effect runs, so who had it is asked before.
 */
export class SavingFields extends Component<SavingFieldsProps> {
  private readonly fields = createRef<HTMLFieldSetElement>();
  private focused: { field: HTMLElement; meanwhile: Element | null } | null = null;
  /** What was marked at the press, while a save is on its way: an older refusal, not this answer's. */
  private marked: Set<Element> | null = null;

  override componentDidMount() {
    if (this.props.busy) this.switchedOff(document.activeElement);
  }

  override getSnapshotBeforeUpdate(before: SavingFieldsProps): Element | null {
    return this.props.busy && !before.busy ? document.activeElement : null;
  }

  override componentDidUpdate(before: SavingFieldsProps, _: unknown, focused: Element | null) {
    if (this.props.busy === before.busy) return;
    if (this.props.busy) this.switchedOff(focused);
    else this.answered();
  }

  private marks(): HTMLElement[] {
    return [...(this.fields.current?.querySelectorAll<HTMLElement>('[aria-invalid="true"]') ?? [])];
  }

  private switchedOff(field: Element | null) {
    this.marked = new Set(this.marks());
    if (!(field instanceof HTMLElement) || this.fields.current?.contains(field) !== true) return;
    const dialog = field.closest<HTMLElement>('[role="dialog"]');
    dialog?.focus({ preventScroll: true });
    this.focused = { field, meanwhile: dialog };
  }

  private answered() {
    const was = this.focused;
    this.focused = null;
    const before = this.marked;
    this.marked = null;
    const refused = before === null ? undefined : this.marks().find((field) => !before.has(field));
    refused?.focus();
    if (was === null || (refused && document.activeElement === refused)) return;
    // Somebody who went on to Cancel meanwhile stays there.
    const now = document.activeElement;
    if (now === null || now === document.body || now === was.meanwhile || now === was.field)
      was.field.focus({ preventScroll: true });
  }

  override render() {
    const { busy, className, children } = this.props;
    return (
      <fieldset
        ref={this.fields}
        role="none"
        disabled={busy}
        className={className ?? styles.fields}
      >
        {children}
      </fieldset>
    );
  }
}
