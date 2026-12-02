import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { Button } from './Button';
import { cssClass } from '../test/cssClass';
import styles from './Button.module.css';

test('is a real button that does not submit a form by default', () => {
  render(<Button>Cancel</Button>);

  const button = screen.getByRole('button', { name: 'Cancel' });
  expect(button).toHaveAttribute('type', 'button');
  expect(button).toHaveClass(cssClass(styles, 'button'), cssClass(styles, 'secondary'));
});

test.each(['primary', 'secondary', 'text'] as const)('renders the %s variant', (variant) => {
  render(<Button variant={variant}>Save</Button>);

  expect(screen.getByRole('button', { name: 'Save' })).toHaveClass(cssClass(styles, variant));
});

test('shares the row width when block', () => {
  render(<Button block>Proceed</Button>);

  expect(screen.getByRole('button')).toHaveClass(cssClass(styles, 'block'));
});

test('is activated by pointer, Enter and Space', async () => {
  const user = userEvent.setup();
  const onClick = vi.fn();
  render(<Button onClick={onClick}>Create</Button>);

  await user.click(screen.getByRole('button'));
  await user.keyboard('{Enter}');
  await user.keyboard(' ');

  expect(onClick).toHaveBeenCalledTimes(3);
});

test('does nothing and takes no focus when disabled', async () => {
  const user = userEvent.setup();
  const onClick = vi.fn();
  render(
    <Button variant="primary" disabled onClick={onClick}>
      Proceed
    </Button>,
  );

  const button = screen.getByRole('button');
  await user.click(button);
  await user.tab();

  expect(button).toBeDisabled();
  expect(button).not.toHaveFocus();
  expect(onClick).not.toHaveBeenCalled();
});

test('busy: a spinner in place of the label, the same width, aria-busy, and its clicks ignored', async () => {
  const onClick = vi.fn();
  const { rerender } = render(
    <Button variant="primary" onClick={onClick}>
      Save
    </Button>,
  );
  const button = screen.getByRole('button', { name: 'Save' });
  expect(button).not.toHaveAttribute('aria-busy');
  rerender(
    <Button variant="primary" busy onClick={onClick}>
      Save
    </Button>,
  );
  // Still named Save: the label is kept (hidden) so the button keeps its width.
  expect(button).toHaveAccessibleName('Save');
  expect(button).toHaveAttribute('aria-busy', 'true');
  expect(button.querySelector('[data-busy-label]')).toHaveTextContent('Save');
  expect(button.querySelector('[data-spinner]')).not.toBeNull();
  await userEvent.click(button);
  expect(onClick).not.toHaveBeenCalled();
});

test('waiting: its clicks are ignored from the first moment, before the delay turns it busy', async () => {
  const onClick = vi.fn();
  const onSubmit = vi.fn((event: { preventDefault: () => void }) => {
    event.preventDefault();
  });
  const { rerender } = render(
    <form onSubmit={onSubmit}>
      <Button type="submit" waiting onClick={onClick}>
        Find
      </Button>
    </form>,
  );
  const button = screen.getByRole('button', { name: 'Find' });
  // Not busy yet: no spinner, no aria-busy, and still a second press does nothing.
  expect(button).not.toHaveAttribute('aria-busy');
  expect(button.querySelector('[data-spinner]')).toBeNull();
  await userEvent.click(button);
  expect(onClick).not.toHaveBeenCalled();
  expect(onSubmit).not.toHaveBeenCalled();
  // The answer came: it answers again.
  rerender(
    <form onSubmit={onSubmit}>
      <Button type="submit" onClick={onClick}>
        Find
      </Button>
    </form>,
  );
  await userEvent.click(button);
  expect(onClick).toHaveBeenCalledTimes(1);
  expect(onSubmit).toHaveBeenCalledTimes(1);
});
