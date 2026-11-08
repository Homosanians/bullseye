import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Skeleton, SkeletonGroup } from './Skeleton';

test('A skeleton shape is hidden from a screen reader and takes the size it is given', () => {
  render(<Skeleton shape="block" width={96} height="54px" />);

  const bone = screen.getByTestId('skeleton-bone');
  expect(bone).toHaveAttribute('aria-hidden', 'true');
  expect(bone).toHaveAttribute('data-shape', 'block');
  expect(bone).toHaveStyle({ width: '96px', height: '54px' });
});

test('A skeleton group is busy and named by its place, with no loading words', () => {
  render(
    <SkeletonGroup label="Events">
      <Skeleton />
      <Skeleton />
    </SkeletonGroup>,
  );

  expect(screen.getByRole('group', { name: 'Events' })).toHaveAttribute('aria-busy', 'true');
  expect(screen.queryByRole('status')).toBeNull();
  expect(screen.getAllByTestId('skeleton-bone')).toHaveLength(2);
});
