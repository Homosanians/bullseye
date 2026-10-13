import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { Select } from './Select';

const OPTIONS = [
  { value: 'outdoor', label: 'Outdoor' },
  { value: 'indoor', label: 'Indoor' },
];

test('is a labelled native select with its options', () => {
  render(<Select label="Tag" options={OPTIONS} defaultValue="indoor" />);

  const select = screen.getByRole('combobox', { name: 'Tag' });
  expect(select).toHaveValue('indoor');
  expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual([
    'Outdoor',
    'Indoor',
  ]);
});

test('reports the chosen option', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Select label="Tag" options={OPTIONS} onChange={onChange} />);

  await user.selectOptions(screen.getByRole('combobox'), 'Indoor');

  expect(screen.getByRole('combobox')).toHaveValue('indoor');
  expect(onChange).toHaveBeenCalledOnce();
});

test('is reached with Tab', async () => {
  const user = userEvent.setup();
  render(<Select label="Tag" options={OPTIONS} />);

  await user.tab();

  expect(screen.getByRole('combobox')).toHaveFocus();
});

test('renders the outline and the filled variant', () => {
  const { rerender } = render(<Select label="Tag" options={OPTIONS} />);
  const box = () => screen.getByRole('combobox').parentElement;
  expect(box()).toHaveClass('select');
  expect(box()).not.toHaveClass('filled');

  rerender(<Select label="Tag" options={OPTIONS} variant="filled" />);
  expect(box()).toHaveClass('filled');
});

test('keeps its name with a hidden label and can be disabled', () => {
  render(<Select label="Cameras" hideLabel options={OPTIONS} disabled />);

  expect(screen.getByRole('combobox', { name: 'Cameras' })).toBeDisabled();
});
