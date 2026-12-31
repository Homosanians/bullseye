import { fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { ConfirmDialog } from './ConfirmDialog';
import { Modal } from './Modal';
import { SidePanel } from './SidePanel';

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

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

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
  await wait(600);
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
  fireEvent.pointerDown(button, { clientX: 300, clientY: 500 });
  fireEvent.click(button, { clientX: 300, clientY: 500, detail: 2 });
  expect(onConfirm).not.toHaveBeenCalled();
});

test('a slow double-tap is one too: what counts is how soon the second press begins, not when it ends', async () => {
  const { onConfirm, button } = open();
  await wait(400);
  fireEvent.pointerDown(button, { clientX: 282, clientY: 778 });
  await wait(200);
  fireEvent.click(button, { clientX: 282, clientY: 778, detail: 1 });
  expect(onConfirm).not.toHaveBeenCalled();
});

test('a double-click on the button itself, once the question was read, confirms', async () => {
  const { onConfirm, button } = open();
  await wait(600);
  fireEvent.pointerDown(button, { clientX: 300, clientY: 500 });
  fireEvent.click(button, { clientX: 300, clientY: 500, detail: 2 });
  expect(onConfirm).toHaveBeenCalledOnce();
});

test('nor does a second tap beside a panel close it', () => {
  const onClose = vi.fn();
  render(<button type="button">Gate opener</button>);
  fireEvent.pointerDown(screen.getByRole('button'), { clientX: 60, clientY: 300 });
  render(
    <SidePanel title="Gate opener" mode="modal" onClose={onClose}>
      It may read.
    </SidePanel>,
  );
  press(screen.getByTestId('side-panel-layer'), 62, 301);
  expect(onClose).not.toHaveBeenCalled();
  press(screen.getByTestId('side-panel-layer'), 300, 20);
  expect(onClose).toHaveBeenCalledOnce();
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
