import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { SegmentedControl, type SegmentedControlProps } from './SegmentedControl';
import { cssClass } from '../test/cssClass';
import styles from './SegmentedControl.module.css';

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

  expect(screen.getByRole('radiogroup', { name: 'Range' })).toHaveClass(cssClass(styles, 'track'));
  expect(screen.getByRole('radio', { name: '1D' })).toBeChecked();
  expect(screen.getByRole('radio', { name: '1W' })).not.toBeChecked();
  expect(screen.getByRole('radio', { name: '1D' }).parentElement).toHaveClass(
    cssClass(styles, 'selected'),
  );
  expect(screen.getByRole('radio', { name: '1W' }).parentElement).not.toHaveClass(
    cssClass(styles, 'selected'),
  );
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
  render(<Ranges fill />);

  expect(screen.getByRole('radiogroup')).toHaveClass(
    cssClass(styles, 'track'),
    cssClass(styles, 'fill'),
  );
});

test('an option can carry a mark and a reason, and the chosen one picked again is a retry', async () => {
  const user = userEvent.setup();
  const onPick = vi.fn();
  const onReselect = vi.fn();
  const reason = "Main stream couldn't start. Showing the sub stream.";
  render(
    <SegmentedControl
      label="Picture quality"
      options={[
        { value: 'sub', label: 'LQ' },
        { value: 'main', label: 'HQ', mark: true, title: reason, description: reason },
      ]}
      value="main"
      onChange={onPick}
      onReselect={onReselect}
    />,
  );
  const hq = screen.getByRole('radio', { name: 'HQ' });
  const lq = screen.getByRole('radio', { name: 'LQ' });
  expect(hq).toHaveAccessibleDescription(reason);
  expect(hq.parentElement).toHaveAttribute('title', reason);
  expect(hq.parentElement?.querySelector('[data-tone="warning"]')).not.toBeNull();
  expect(lq.parentElement?.querySelector('[data-tone]')).toBeNull();
  expect(lq).not.toHaveAccessibleDescription();

  await user.click(hq);
  expect(onReselect).toHaveBeenCalledWith('main');
  expect(onPick).not.toHaveBeenCalled();

  // Space on the selected option, with the keyboard, is the same retry.
  hq.focus();
  await user.keyboard(' ');
  expect(onReselect).toHaveBeenCalledTimes(2);
  expect(onPick).not.toHaveBeenCalled();

  // A pick of the other option is a change, never a retry.
  await user.click(lq);
  expect(onPick).toHaveBeenCalledWith('sub');
  expect(onReselect).toHaveBeenCalledTimes(2);
});
