import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { CountBars } from './CountBars';

afterEach(() => {
  cleanup();
});

test('a bar per count, as tall as its share of the largest, named by its words', () => {
  render(
    <CountBars
      label="Last 24 hours"
      summary="Seen 6 times in the last 24 hours"
      values={[0, 2, 4, 0]}
      axis={['15:00', 'Now']}
    />,
  );
  const picture = screen.getByRole('img', {
    name: 'Last 24 hours: Seen 6 times in the last 24 hours',
  });
  const bars = picture.querySelectorAll('[data-bar]');
  expect(bars).toHaveLength(4);
  expect((bars[1] as HTMLElement).style.height).toBe('50%');
  expect((bars[2] as HTMLElement).style.height).toBe('100%');
  // A zero is drawn as no bar, never as a sliver that reads as one.
  expect(bars[0]).toHaveAttribute('data-zero');
  expect(bars[3]).toHaveAttribute('data-zero');
  // The axis words are the picture's, under it, not read twice.
  expect(screen.getByText('15:00').closest('[aria-hidden="true"]')).not.toBeNull();
});

test('a quiet span draws no bar and its scale never divides by zero', () => {
  render(<CountBars label="Last 24 hours" summary="Not seen" values={[0, 0, 0]} />);
  const bars = screen.getByRole('img').querySelectorAll('[data-bar]');
  expect([...bars].every((bar) => bar.hasAttribute('data-zero'))).toBe(true);
});
