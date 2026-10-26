import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { CustomRange } from './CustomRange';

const ZONE = 'Europe/Berlin';
const NOW = Date.parse('2026-11-01T12:00:00Z');

function renderRange(from: string, to: string) {
  const onApply = vi.fn();
  render(
    <CustomRange
      zone={ZONE}
      now={NOW}
      initial={{ from: Date.parse(from), to: Date.parse(to) }}
      onApply={onApply}
      onCancel={() => undefined}
    />,
  );
  return { onApply, user: userEvent.setup() };
}

test('a range across the day the clocks go back keeps its real length', async () => {
  // 01:30 to 04:00 on the wall clock of 25 October 2026 in Berlin: 3.5 hours of real time, not 2.5.
  const { onApply, user } = renderRange('2026-10-24T23:30:00Z', '2026-10-25T03:00:00Z');
  await user.click(screen.getByRole('button', { name: 'Apply' }));
  expect(onApply).toHaveBeenCalledWith({
    from: Date.parse('2026-10-24T23:30:00Z'),
    to: Date.parse('2026-10-25T03:00:00Z'),
  });
});

test('a time in the hour the clocks skip is refused with words', async () => {
  const { onApply, user } = renderRange('2026-03-29T00:30:00Z', '2026-03-29T10:00:00Z');
  fireEvent.change(screen.getByLabelText('Start time'), { target: { value: '02:30' } });
  await user.click(screen.getByRole('button', { name: 'Apply' }));
  expect(await screen.findByRole('alert')).toHaveTextContent(
    'the hour skipped by the daylight saving change',
  );
  expect(onApply).not.toHaveBeenCalled();
});

test('an end before the start is refused', async () => {
  const { onApply, user } = renderRange('2026-10-25T03:00:00Z', '2026-10-25T04:00:00Z');
  await user.click(screen.getByRole('radio', { name: 'To' }));
  fireEvent.change(screen.getByLabelText('End time'), { target: { value: '01:00' } });
  await user.click(screen.getByRole('button', { name: 'Apply' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('The end must be after the start.');
  expect(onApply).not.toHaveBeenCalled();
});
