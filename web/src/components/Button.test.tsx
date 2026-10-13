import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { Button } from './Button';

test('is a real button that does not submit a form by default', () => {
  render(<Button>Cancel</Button>);

  const button = screen.getByRole('button', { name: 'Cancel' });
  expect(button).toHaveAttribute('type', 'button');
  expect(button).toHaveClass('button', 'secondary');
});

test.each(['primary', 'secondary', 'text'] as const)('renders the %s variant', (variant) => {
  render(<Button variant={variant}>Save</Button>);

  expect(screen.getByRole('button', { name: 'Save' })).toHaveClass(variant);
});

test('shares the row width when block', () => {
  render(<Button block>Proceed</Button>);

  expect(screen.getByRole('button')).toHaveClass('block');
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
