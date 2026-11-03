import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { PageBar } from './PageBar';

test('the page bar says which page of how many, and its arrows turn the pages', async () => {
  const user = userEvent.setup();
  const onPrevious = vi.fn();
  const onNext = vi.fn();
  render(<PageBar page={1} pages={3} onPrevious={onPrevious} onNext={onNext} />);

  const bar = screen.getByRole('navigation', { name: 'Camera pages' });
  expect(bar).toHaveTextContent('Page 2 of 3');
  await user.click(screen.getByRole('button', { name: 'Previous page' }));
  await user.click(screen.getByRole('button', { name: 'Next page' }));
  expect(onPrevious).toHaveBeenCalledTimes(1);
  expect(onNext).toHaveBeenCalledTimes(1);
  // The arrows name their key in the tooltip.
  expect(screen.getByRole('button', { name: 'Next page' })).toHaveAttribute(
    'title',
    'Next page (Page Down)',
  );
});

test('the first page has no previous and the last no next', () => {
  const { rerender } = render(
    <PageBar page={0} pages={2} onPrevious={() => undefined} onNext={() => undefined} />,
  );
  expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Next page' })).toBeEnabled();
  rerender(<PageBar page={1} pages={2} onPrevious={() => undefined} onNext={() => undefined} />);
  expect(screen.getByRole('button', { name: 'Previous page' })).toBeEnabled();
  expect(screen.getByRole('button', { name: 'Next page' })).toBeDisabled();
});
