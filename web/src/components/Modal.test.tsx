import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { Button } from './Button';
import { Modal, ModalActions } from './Modal';

function Example({ onClose = vi.fn() }: { onClose?: () => void }) {
  return (
    <Modal title="New camera found" onClose={onClose}>
      <label>
        Username <input />
      </label>
      <ModalActions>
        <Button block>Cancel</Button>
        <Button variant="primary" block>
          Proceed
        </Button>
      </ModalActions>
    </Modal>
  );
}

test('is a modal dialog named by its title, on a scrim', () => {
  render(<Example />);

  const dialog = screen.getByRole('dialog', { name: 'New camera found' });
  expect(dialog).toHaveAttribute('aria-modal', 'true');
  expect(screen.getByRole('heading', { name: 'New camera found' })).toBeInTheDocument();
  expect(screen.getByTestId('scrim')).toContainElement(dialog);
  // The scrim covers the whole page, so it must not sit inside the app's layout.
  expect(screen.getByTestId('scrim').parentElement).toBe(document.body);
});

test('moves focus to the first field, not to the close button', () => {
  render(<Example />);

  expect(screen.getByRole('textbox', { name: 'Username' })).toHaveFocus();
});

test('focuses the dialog itself when it has nothing but the close button', () => {
  render(
    <Modal title="Notice" onClose={vi.fn()}>
      <p>Nothing to do here.</p>
    </Modal>,
  );

  expect(screen.getByRole('dialog')).toHaveFocus();
});

test('keeps Tab inside the dialog in both directions', async () => {
  const user = userEvent.setup();
  render(
    <>
      <button>Outside</button>
      <Example />
    </>,
  );
  const close = screen.getByRole('button', { name: 'Close' });
  const proceed = screen.getByRole('button', { name: 'Proceed' });

  await user.tab();
  await user.tab();
  expect(proceed).toHaveFocus();

  await user.tab();
  expect(close).toHaveFocus();

  await user.tab({ shift: true });
  expect(proceed).toHaveFocus();
});

test('closes on Escape', async () => {
  const user = userEvent.setup();
  const onClose = vi.fn();
  render(<Example onClose={onClose} />);

  await user.keyboard('{Escape}');

  expect(onClose).toHaveBeenCalledOnce();
});

test('closes on the close button', async () => {
  const user = userEvent.setup();
  const onClose = vi.fn();
  render(<Example onClose={onClose} />);

  await user.click(screen.getByRole('button', { name: 'Close' }));

  expect(onClose).toHaveBeenCalledOnce();
});

test('closes on a press on the scrim, not on a press inside the dialog', () => {
  const onClose = vi.fn();
  render(<Example onClose={onClose} />);

  fireEvent.mouseDown(screen.getByRole('dialog'));
  expect(onClose).not.toHaveBeenCalled();

  fireEvent.mouseDown(screen.getByTestId('scrim'));
  expect(onClose).toHaveBeenCalledOnce();
});

test('returns focus to the control that opened it', async () => {
  const user = userEvent.setup();
  function Opener() {
    const [open, setOpen] = useState(false);
    return (
      <>
        <button
          onClick={() => {
            setOpen(true);
          }}
        >
          Add camera
        </button>
        {open && (
          <Example
            onClose={() => {
              setOpen(false);
            }}
          />
        )}
      </>
    );
  }
  render(<Opener />);

  await user.click(screen.getByRole('button', { name: 'Add camera' }));
  expect(screen.getByRole('textbox', { name: 'Username' })).toHaveFocus();

  await user.keyboard('{Escape}');

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Add camera' })).toHaveFocus();
});
