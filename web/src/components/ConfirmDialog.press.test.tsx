import { fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { ConfirmDialog } from './ConfirmDialog';
import { Modal } from './Modal';

/*
 * A layer that opens under the finger is not answered by the second half of the press that opened it: on a phone a question rises
 * from the bottom, where the button that asked it was.
 */

/** A whole press at a place, as a finger or a mouse makes one. A finger's second tap counts as a first one again. */
function press(target: HTMLElement, x: number, y: number) {
  fireEvent.pointerDown(target, { clientX: x, clientY: y });
  fireEvent.mouseDown(target, { clientX: x, clientY: y, detail: 1 });
  fireEvent.click(target, { clientX: x, clientY: y, detail: 1 });
}

function Asking({ onConfirm }: { onConfirm: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button
        type="button"
        onClick={() => {
          setOpen(true);
        }}
      >
        Done
      </button>
      {open && (
        <ConfirmDialog
          title="Close it?"
          confirmLabel="Close"
          onConfirm={onConfirm}
          onCancel={() => undefined}
        >
          It is gone then.
        </ConfirmDialog>
      )}
    </>
  );
}

function open() {
  const onConfirm = vi.fn();
  render(<Asking onConfirm={onConfirm} />);
  press(screen.getByRole('button', { name: 'Done' }), 280, 780);
  const button = screen
    .getAllByRole('button', { name: 'Close' })
    .find((each) => !each.hasAttribute('data-modal-close')) as HTMLElement;
  return { onConfirm, button };
}

test('a second tap at the same place does not confirm', () => {
  const { onConfirm, button } = open();
  press(button, 284, 776);
  expect(onConfirm).not.toHaveBeenCalled();
});

test('a press elsewhere confirms at once', () => {
  const { onConfirm, button } = open();
  press(button, 280, 500);
  expect(onConfirm).toHaveBeenCalledOnce();
});

test('a press at the same place confirms once the person has had the time to read', async () => {
  const { onConfirm, button } = open();
  await new Promise((resolve) => setTimeout(resolve, 600));
  press(button, 280, 780);
  expect(onConfirm).toHaveBeenCalledOnce();
});

test('a key confirms at once: it has no place', () => {
  const { onConfirm, button } = open();
  fireEvent.click(button, { detail: 0 });
  expect(onConfirm).toHaveBeenCalledOnce();
});

test('the second half of a double-click does not confirm wherever it lands', () => {
  const { onConfirm, button } = open();
  fireEvent.click(button, { clientX: 300, clientY: 500, detail: 2 });
  expect(onConfirm).not.toHaveBeenCalled();
});

test('nor does a second tap beside a dialog close it', () => {
  const onClose = vi.fn();
  render(<button type="button">New token</button>);
  fireEvent.pointerDown(screen.getByRole('button'), { clientX: 60, clientY: 300 });
  render(
    <Modal title="New token" onClose={onClose}>
      <input aria-label="Name" />
    </Modal>,
  );
  press(screen.getByTestId('scrim'), 62, 301);
  expect(onClose).not.toHaveBeenCalled();
  press(screen.getByTestId('scrim'), 500, 20);
  expect(onClose).toHaveBeenCalledOnce();
});
