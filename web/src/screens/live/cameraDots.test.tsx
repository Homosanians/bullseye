import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { CameraDots } from './CameraDots';

test('a dot per camera, the current one marked', () => {
  render(<CameraDots count={4} index={2} visible />);
  const list = screen.getByRole('list', { name: 'Camera 3 of 4' });
  const dots = screen.getAllByRole('listitem');
  expect(dots).toHaveLength(4);
  expect(dots[2]).toHaveAttribute('aria-current', 'true');
  expect(dots.filter((dot) => dot.hasAttribute('aria-current'))).toHaveLength(1);
  expect(list).toHaveAttribute('data-shown');
});

test('hidden dots stay in place, unshown', () => {
  render(<CameraDots count={4} index={0} visible={false} />);
  expect(screen.getByRole('list')).not.toHaveAttribute('data-shown');
});

test('past nine cameras no dots are drawn and the position is spoken', () => {
  render(<CameraDots count={12} index={2} visible />);
  expect(screen.queryByRole('list')).toBeNull();
  expect(screen.queryAllByRole('listitem')).toHaveLength(0);
  expect(screen.getByText('Camera 3 of 12')).toHaveClass('sr-only');
});
