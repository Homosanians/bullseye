import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Sparkline } from './Sparkline';

test('it is one picture named by its label and summary', () => {
  render(
    <Sparkline label="Load over the last 24 hours" values={[1, 2, 3]} summary="3 s/min now" />,
  );
  expect(
    screen.getByRole('img', { name: 'Load over the last 24 hours: 3 s/min now' }),
  ).toBeInTheDocument();
});

test('a gap is never drawn as zero: each run of measured points is its own area', () => {
  const { container } = render(
    <Sparkline label="Load" values={[1, 2, null, null, 4, 5, null, 3]} summary="3" />,
  );
  // Two runs of two or more points (an area and an edge each), and a lone point as a dot.
  expect(container.querySelectorAll('g')).toHaveLength(2);
  expect(container.querySelectorAll('line')).toHaveLength(1);
});

test('nothing measured draws nothing and says so', () => {
  const { container } = render(
    <Sparkline label="Load" values={[null, null]} summary="Not measured yet" />,
  );
  expect(container.querySelectorAll('path, line')).toHaveLength(0);
  expect(screen.getByRole('img', { name: 'Load: Not measured yet' })).toBeInTheDocument();
});
