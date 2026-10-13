import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { Slider } from './Slider';

test('is a labelled native slider that shows its value', () => {
  render(
    <Slider
      label="Match confidence"
      value={60}
      onChange={vi.fn()}
      formatValue={(value) => `${value}%`}
    />,
  );

  const slider = screen.getByRole('slider', { name: 'Match confidence' });
  expect(slider).toHaveAttribute('type', 'range');
  expect(slider).toHaveValue('60');
  expect(slider).toHaveAttribute('aria-valuetext', '60%');
  expect(screen.getByText('60%')).toBeInTheDocument();
});

test('passes the range and the step to the input, which gives the arrow keys their step', () => {
  render(<Slider label="Volume" value={4} min={2} max={10} step={2} onChange={vi.fn()} />);

  const slider = screen.getByRole('slider');
  expect(slider).toHaveAttribute('min', '2');
  expect(slider).toHaveAttribute('max', '10');
  expect(slider).toHaveAttribute('step', '2');
});

test('fills the track up to the value', () => {
  render(<Slider label="Volume" value={4} min={2} max={10} onChange={vi.fn()} />);

  expect(screen.getByRole('slider').style.getPropertyValue('--ratio')).toBe('0.25');
});

test('reports a new value as a number', () => {
  const onChange = vi.fn();
  render(<Slider label="Match confidence" value={60} onChange={onChange} />);

  fireEvent.change(screen.getByRole('slider'), { target: { value: '75' } });

  expect(onChange).toHaveBeenCalledWith(75);
});

test('is reached with Tab, and skipped when disabled', async () => {
  const user = userEvent.setup();
  const { rerender } = render(<Slider label="Match confidence" value={60} onChange={vi.fn()} />);

  await user.tab();
  expect(screen.getByRole('slider')).toHaveFocus();

  rerender(<Slider label="Match confidence" value={60} onChange={vi.fn()} disabled />);
  expect(screen.getByRole('slider')).toBeDisabled();
});
