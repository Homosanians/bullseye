import { useState, type ReactNode } from 'react';
import { Button } from './Button';
import { Modal, ModalActions } from './Modal';

export interface ConfirmDialogProps {
  title: string;
  /** What will happen, in a sentence or two. */
  children: ReactNode;
  /** The confirm button's words: "Remove", "Discard changes". */
  confirmLabel: string;
  /** Red confirm button, for an action that cannot be undone. */
  destructive?: boolean;
  /** The confirmed action is running: its button busy until it is done (the caller closes the dialog). */
  busy?: boolean;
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
  destructive = false,
  busy = false,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  return (
    <Modal title={title} onClose={onCancel} compact>
      <div style={{ marginTop: 'var(--space-4)' }}>{children}</div>
      <ModalActions>
        <Button block onClick={onCancel}>
          Cancel
        </Button>
        <Button
          variant={destructive ? 'destructive' : 'primary'}
          block
          busy={busy}
          onClick={onConfirm}
        >
          {confirmLabel}
        </Button>
      </ModalActions>
    </Modal>
  );
}

export interface ConfirmActionProps extends Omit<ConfirmDialogProps, 'onCancel' | 'title'> {
  /** The link's words; also the dialog's title unless `title` is given. */
  label: string;
  title?: string;
  disabled?: boolean;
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
  ...dialog
}: ConfirmActionProps) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button
        variant={destructive ? 'linkDanger' : 'link'}
        aria-haspopup="dialog"
        disabled={disabled}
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
          onConfirm={() => {
            setOpen(false);
            onConfirm();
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
