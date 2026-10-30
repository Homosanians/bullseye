import { render, screen, waitFor } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Skeleton, SkeletonGroup } from './Skeleton';

test('A skeleton shape is hidden from a screen reader and takes the size it is given', () => {
  render(<Skeleton shape="block" width={96} height="54px" />);

  const bone = screen.getByTestId('skeleton-bone');
  expect(bone).toHaveAttribute('aria-hidden', 'true');
  expect(bone).toHaveAttribute('data-shape', 'block');
  expect(bone).toHaveStyle({ width: '96px', height: '54px' });
});

test('A skeleton group is busy and says what is loading in a polite status', async () => {
  render(
    <SkeletonGroup label="Loading events…">
      <Skeleton />
      <Skeleton />
    </SkeletonGroup>,
  );

  expect(screen.getByTestId('skeleton-group')).toHaveAttribute('aria-busy', 'true');
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('Loading events…');
  });
  expect(screen.getAllByTestId('skeleton-bone')).toHaveLength(2);
});
