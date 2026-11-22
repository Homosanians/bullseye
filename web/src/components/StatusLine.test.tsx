import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { StatusLine } from './StatusLine';

test('a status line is one polite line with a small mark, muted by default', () => {
  render(
    <StatusLine data-testid="note">The footage could not be loaded. Trying again.</StatusLine>,
  );
  const line = screen.getByRole('status');
  expect(line).toHaveTextContent('The footage could not be loaded. Trying again.');
  expect(line).toHaveAttribute('data-tone', 'muted');
  expect(line).toHaveAttribute('data-testid', 'note');
  expect(line.querySelector('svg[aria-hidden="true"]')).not.toBeNull();
});

test('a status line is danger only when asked, for a state the person must act on', () => {
  render(<StatusLine tone="danger">The browser refused the microphone.</StatusLine>);
  expect(screen.getByRole('status')).toHaveAttribute('data-tone', 'danger');
});
