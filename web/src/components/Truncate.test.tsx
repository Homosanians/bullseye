import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { FilterGroup } from './FilterColumn';
import { Truncate } from './Truncate';

const LONG = 'Dahua DH-IPC-PT1239HP-PV-0280B-S2 with a very long model name';

test('a long text keeps its whole text in the title and sits in an element that ends in an ellipsis', () => {
  render(<Truncate>{LONG}</Truncate>);

  const text = screen.getByText(LONG);
  expect(text).toHaveAttribute('title', LONG);
  // The CSS module is not loaded in jsdom: the class is what carries the ellipsis.
  expect(text.className).toMatch(/truncate/);
});

test('a filter option with a long model name is truncated and its count stays beside it', () => {
  render(
    <FilterGroup
      title="Model"
      options={[{ value: 'long', label: LONG, count: 7, checked: false }]}
      onToggle={() => undefined}
    />,
  );

  const name = screen.getByText(LONG);
  expect(name).toHaveAttribute('title', LONG);
  const count = screen.getByText('(7)');
  // The count is outside the truncated element.
  expect(name).not.toContainElement(count);
  expect(screen.getByRole('checkbox', { name: `${LONG} (7)` })).toBeInTheDocument();
});
