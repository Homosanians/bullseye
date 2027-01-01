import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { createPortal } from 'react-dom';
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

test('makes the page behind it inert and stops it scrolling, and undoes both on close', () => {
  document.body.style.overflow = 'auto';
  const { rerender } = render(
    <>
      <main>Page</main>
      <Example />
    </>,
  );
  const page = screen.getByText('Page').closest('body > *');
  const scrim = screen.getByTestId('scrim');

  expect(page).toHaveAttribute('inert');
  expect(scrim).not.toHaveAttribute('inert');
  expect(document.body.style.overflow).toBe('hidden');

  rerender(<main>Page</main>);

  expect(page).not.toHaveAttribute('inert');
  expect(document.body.style.overflow).toBe('auto');
  document.body.style.overflow = '';
});

test('leaves alone what was inert before it opened', () => {
  const aside = document.createElement('aside');
  aside.setAttribute('inert', '');
  document.body.append(aside);

  const { unmount } = render(<Example />);
  unmount();

  expect(aside).toHaveAttribute('inert');
  aside.remove();
});

test('can start with the focus on the dialog itself, for content that is still loading', () => {
  render(
    <Modal title="Add camera" onClose={vi.fn()} initialFocus="dialog">
      <button>Cancel</button>
    </Modal>,
  );

  expect(screen.getByRole('dialog')).toHaveFocus();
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

/*
 * A window's heading has space after it. The space is the
 * Modal's own, from one token, on a wide screen and in the phone sheet, so every dialog gets it.
 */
test('the content starts --space-under-title below the title, on every width', () => {
  const read = (path: string) =>
    readFileSync(resolve(import.meta.dirname, path), 'utf8').replaceAll('\r\n', '\n');
  const css = read('./Modal.module.css');
  expect(read('../styles/tokens.css')).toMatch(/--space-under-title: var\(--space-\d\);/);
  const wide = /\n\.title \{[^}]*\}/.exec(css)?.[0] ?? '';
  expect(wide).toContain('margin-bottom: var(--space-under-title);');
  const phone = /\n {2}\.title \{[^}]*\}/.exec(css)?.[0] ?? '';
  expect(phone).toContain('margin: 0 calc(-1 * var(--space-4)) var(--space-under-title);');
  // The phone sheet is a flex column, which does not collapse margins: a first child adds none.
  expect(css).toMatch(/\.modal > \.title \+ \* \{\s*margin-top: 0;\s*\}/);
});

test('the second half of a double-click that opened it is no press beside it', () => {
  const onClose = vi.fn();
  render(<Example onClose={onClose} />);
  fireEvent.mouseDown(screen.getByTestId('scrim'), { detail: 2 });
  expect(onClose).not.toHaveBeenCalled();
  fireEvent.mouseDown(screen.getByTestId('scrim'), { detail: 1 });
  expect(onClose).toHaveBeenCalledOnce();
});

/** The fields that were brought into view, in order; jsdom has no such call of its own. */
function watchScrolls() {
  const brought: string[] = [];
  const own = Object.getOwnPropertyDescriptor(Element.prototype, 'scrollIntoView');
  Element.prototype.scrollIntoView = function (this: Element) {
    brought.push(this.getAttribute('aria-label') ?? this.tagName);
  };
  return {
    brought,
    end: () => {
      if (own === undefined) Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      else Object.defineProperty(Element.prototype, 'scrollIntoView', own);
    },
  };
}

test('a field that takes the focus is brought into view once the keyboard has opened, and only the last of them', () => {
  vi.useFakeTimers();
  const scrolls = watchScrolls();
  try {
    render(
      <Modal title="Form" onClose={() => undefined}>
        <input aria-label="First" />
        <input aria-label="Second" />
        <button type="button">Save</button>
      </Modal>,
    );
    // The first field has the focus as the dialog opens.
    expect(scrolls.brought).toEqual([]);
    vi.advanceTimersByTime(300);
    expect(scrolls.brought).toEqual(['First']);

    screen.getByLabelText('Second').focus();
    vi.advanceTimersByTime(100);
    screen.getByLabelText('First').focus();
    vi.advanceTimersByTime(300);
    expect(scrolls.brought).toEqual(['First', 'First']);

    // A button is no field: it has no keyboard to hide it.
    screen.getByRole('button', { name: 'Save' }).focus();
    vi.advanceTimersByTime(300);
    expect(scrolls.brought).toHaveLength(2);
  } finally {
    scrolls.end();
    vi.useRealTimers();
  }
});

test('a field of content that is drawn into an element the dialog only holds is brought into view too', () => {
  vi.useFakeTimers();
  const scrolls = watchScrolls();
  const held = document.createElement('div');
  try {
    render(
      <>
        <Modal title="Form" onClose={() => undefined}>
          <div
            ref={(slot) => {
              slot?.append(held);
            }}
          />
        </Modal>
        {createPortal(<input aria-label="Held" />, held)}
      </>,
    );
    screen.getByLabelText('Held').focus();
    vi.advanceTimersByTime(300);
    expect(scrolls.brought.at(-1)).toBe('Held');
  } finally {
    scrolls.end();
    vi.useRealTimers();
  }
});
