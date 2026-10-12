import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { SegmentedControl, type SegmentedControlProps } from './SegmentedControl';

type Range = '1d' | '1w' | '1m';

function Ranges(
  props: Partial<SegmentedControlProps<Range>> & { onPick?: (value: Range) => void },
) {
  const [value, setValue] = useState<Range>('1d');
  return (
    <SegmentedControl
      label="Range"
      options={[
        { value: '1d', label: '1D' },
        { value: '1w', label: '1W' },
        { value: '1m', label: <svg />, ariaLabel: 'One month' },
      ]}
      {...props}
      value={value}
      onChange={(next) => {
        setValue(next);
        props.onPick?.(next);
      }}
    />
  );
}

test('is a named group of options with one selected', () => {
  render(<Ranges />);

  expect(screen.getByRole('radiogroup', { name: 'Range' })).toHaveClass('outline');
  expect(screen.getByRole('radio', { name: '1D' })).toBeChecked();
  expect(screen.getByRole('radio', { name: '1W' })).not.toBeChecked();
  expect(screen.getByRole('radio', { name: '1D' }).parentElement).toHaveClass('selected');
  expect(screen.getByRole('radio', { name: '1W' }).parentElement).not.toHaveClass('selected');
});

test('names an icon-only option', () => {
  render(<Ranges />);

  expect(screen.getByRole('radio', { name: 'One month' })).toBeInTheDocument();
});

test('changes by click', async () => {
  const user = userEvent.setup();
  const onPick = vi.fn();
  render(<Ranges onPick={onPick} />);

  await user.click(screen.getByText('1W'));

  expect(onPick).toHaveBeenCalledWith('1w');
  expect(screen.getByRole('radio', { name: '1W' })).toBeChecked();
});

test('Tab reaches the selected option and the arrow keys move the choice', async () => {
  const user = userEvent.setup();
  const onPick = vi.fn();
  render(<Ranges onPick={onPick} />);

  await user.tab();
  expect(screen.getByRole('radio', { name: '1D' })).toHaveFocus();

  await user.keyboard('{ArrowRight}');
  expect(onPick).toHaveBeenLastCalledWith('1w');
  expect(screen.getByRole('radio', { name: '1W' })).toHaveFocus();

  await user.keyboard('{ArrowLeft}');
  expect(onPick).toHaveBeenLastCalledWith('1d');
});

test('renders the track variant and the full-width layout', () => {
  render(<Ranges variant="track" fill />);

  expect(screen.getByRole('radiogroup')).toHaveClass('track', 'fill');
});
