import { useState, type ReactNode, type Ref } from 'react';
import { Button } from './Button';
import { Modal, ModalActions } from './Modal';
import { useOpeningPress } from './openingPress';
import { SavingFields } from './SavingFields';
import type { SaveFailure } from './saveFailure';

export interface ConfirmDialogProps {
  title: string;
  /** What will happen, in a sentence or two. */
  children: ReactNode;
  /** The confirm button's words: "Remove", "Discard changes". */
  confirmLabel: string;
  /** The cancel button's words: "Keep editing" where cancelling keeps a draft. */
  cancelLabel?: string;
  /** Red confirm button, for an action that cannot be undone. */
  destructive?: boolean;
  /** The confirmed action is running: its button busy until it is done (the caller closes the dialog). */
  busy?: boolean;
  /** The box refused the confirmed action: the dialog stays, the reason on its confirm button (README rule 23). */
  saveFailure?: SaveFailure | null;
  /**
   * The confirm button is off until the dialog's required choice is made, and this says which, in
   * words ("Pick the perimeter's cameras or zones first."): on its wrapper's tooltip, as a disabled
   * button gets no hover, and in its description. Only for a choice inside the dialog itself. A
   * dialog with such a choice passes null once it is made, so its button stays the same element.
   */
  confirmDisabledReason?: string | null;
  onConfirm: () => void;
  onCancel: () => void;
}

/**
 * Asks before an action. Cancel is first and takes the focus, so Enter right after opening does
 * not confirm by mistake; Escape cancels. The second half of a double-tap on what asked does not confirm either: on a phone the
 * confirm button may rise right under the finger.
 */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  cancelLabel = 'Cancel',
  destructive = false,
  busy = false,
  saveFailure = null,
  confirmDisabledReason,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  const isOpeningPress = useOpeningPress();
  const off = typeof confirmDisabledReason === 'string';
  const confirm = (
    <Button
      variant={destructive ? 'destructive' : 'primary'}
      block
      busy={busy}
      saveFailure={saveFailure}
      disabled={off}
      {...(off ? { 'aria-description': confirmDisabledReason } : {})}
      onClick={(event) => {
        if (!isOpeningPress(event)) onConfirm();
      }}
    >
      {confirmLabel}
    </Button>
  );
  return (
    <Modal title={title} onClose={onCancel} compact>
      <div style={{ marginTop: 'var(--space-4)' }}>
        <SavingFields busy={busy}>{children}</SavingFields>
      </div>
      <ModalActions>
        <Button block onClick={onCancel}>
          {cancelLabel}
        </Button>
        {confirmDisabledReason === undefined ? (
          confirm
        ) : (
          <span
            {...(off ? { title: confirmDisabledReason } : {})}
            style={{ display: 'flex', flex: '1 1 0' }}
          >
            {confirm}
          </span>
        )}
      </ModalActions>
    </Modal>
  );
}

export interface ConfirmActionProps extends Omit<
  ConfirmDialogProps,
  'onCancel' | 'title' | 'onConfirm'
> {
  /** The link's words; also the dialog's title unless `title` is given. */
  label: string;
  /**
   * The link's accessible name where its words alone do not say which row it acts on ("Delete
   * footage of Bakery"); it starts with the words, so speech input still finds it.
   */
  name?: string;
  title?: string;
  disabled?: boolean;
  /**
   * Why it is disabled, in words ("In use by Smart search. Choose another model first."): on its
   * wrapper's tooltip, as a disabled button gets no hover, and in its description. Only while disabled.
   */
  disabledReason?: string;
  /**
   * The confirmed action, as the promise of the server's answer: the dialog stays open, its button
   * busy, until it settles (README rule 23); then the dialog closes either way, and the caller says
   * a refusal (`saveFailure` marks it on the link). A question whose answer asks nothing of the
   * server is a `ConfirmDialog`, which its caller closes.
   */
  onConfirm: () => Promise<unknown>;
  /** The action's refusal, marked on the link (README rule 23). */
  saveFailure?: SaveFailure | null;
  className?: string;
  /**
   * What the link stands in now, where that may change under an open question (a screen turned): the
   * question then opens anew over it, and not under the dialog the link came to stand in.
   */
  layer?: string;
  /** The link, for a screen that moves the focus to it. */
  ref?: Ref<HTMLButtonElement>;
}

/**
 * A text-link action that asks first: it looks like the other links of a row (red when
 * destructive) and opens a `ConfirmDialog`.
 */
export function ConfirmAction({
  label,
  name,
  title,
  destructive = false,
  disabled,
  disabledReason,
  onConfirm,
  saveFailure = null,
  className,
  busy: running = false,
  layer,
  ref,
  ...dialog
}: ConfirmActionProps) {
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const why = disabled ? disabledReason : undefined;
  const button = (
    <Button
      ref={ref}
      variant={destructive ? 'linkDanger' : 'link'}
      aria-haspopup="dialog"
      aria-label={name}
      disabled={disabled}
      aria-description={why}
      saveFailure={saveFailure}
      className={className}
      onClick={() => {
        setOpen(true);
      }}
    >
      {label}
    </Button>
  );
  return (
    <>
      {why === undefined ? button : <span title={why}>{button}</span>}
      {open && (
        <ConfirmDialog
          key={layer}
          title={title ?? label}
          destructive={destructive}
          busy={busy || running}
          onConfirm={() => {
            setBusy(true);
            const close = () => {
              setBusy(false);
              setOpen(false);
            };
            onConfirm().then(close, close);
          }}
          onCancel={() => {
            setOpen(false);
          }}
          {...dialog}
        />
      )}
    </>
  );
}
