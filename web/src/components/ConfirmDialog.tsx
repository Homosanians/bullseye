import { useState, type ReactNode } from 'react';
import { Button } from './Button';
import { Modal, ModalActions } from './Modal';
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
  onConfirm: () => void;
  onCancel: () => void;
}

/**
 * Asks before an action. Cancel is first and takes the focus, so Enter right after opening does
 * not confirm by mistake; Escape cancels.
 */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  cancelLabel = 'Cancel',
  destructive = false,
  busy = false,
  saveFailure = null,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  return (
    <Modal title={title} onClose={onCancel} compact>
      <div style={{ marginTop: 'var(--space-4)' }}>{children}</div>
      <ModalActions>
        <Button block onClick={onCancel}>
          {cancelLabel}
        </Button>
        <Button
          variant={destructive ? 'destructive' : 'primary'}
          block
          busy={busy}
          saveFailure={saveFailure}
          onClick={onConfirm}
        >
          {confirmLabel}
        </Button>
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
  title?: string;
  disabled?: boolean;
  /**
   * The confirmed action. One that returns a promise keeps the dialog open, its button busy, until
   * the box answers (README rule 23); then the dialog closes either way, a refusal marked on the
   * link (`saveFailure`) by the caller.
   */
  onConfirm: () => unknown;
  /** The action's refusal, marked on the link (README rule 23). */
  saveFailure?: SaveFailure | null;
  className?: string;
}

/**
 * A text-link action that asks first: it looks like the other links of a row (red when
 * destructive) and opens a `ConfirmDialog`.
 */
export function ConfirmAction({
  label,
  title,
  destructive = false,
  disabled,
  onConfirm,
  saveFailure = null,
  className,
  busy: running = false,
  ...dialog
}: ConfirmActionProps) {
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  return (
    <>
      <Button
        variant={destructive ? 'linkDanger' : 'link'}
        aria-haspopup="dialog"
        disabled={disabled}
        saveFailure={saveFailure}
        className={className}
        onClick={() => {
          setOpen(true);
        }}
      >
        {label}
      </Button>
      {open && (
        <ConfirmDialog
          title={title ?? label}
          destructive={destructive}
          busy={busy || running}
          onConfirm={() => {
            const done = onConfirm();
            if (!(done instanceof Promise)) {
              setOpen(false);
              return;
            }
            setBusy(true);
            const close = () => {
              setBusy(false);
              setOpen(false);
            };
            done.then(close, close);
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
