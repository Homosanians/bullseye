import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { Checkbox } from './Checkbox';
import { Radio, RadioGroup, radiosStack } from './Radio';

test('radio group: only two short choices sit side by side; any other list stacks', () => {
  const auto = { value: 'auto', label: 'Automatic' };
  const fixed = { value: 'fixed', label: 'Fixed' };
  expect(radiosStack([auto, fixed])).toBe(false);
  expect(radiosStack([auto, fixed, { value: 'off', label: 'Off' }])).toBe(true);
  expect(radiosStack([auto, { value: 'days', label: 'For a number of days' }])).toBe(true);
  expect(radiosStack([auto, { ...fixed, after: 'why' }])).toBe(true);
});

test('checkbox: toggles by label click and by Space', async () => {
  const user = userEvent.setup();
  render(<Checkbox label="Person" />);
  const box = screen.getByRole('checkbox', { name: 'Person' });
  expect(box).not.toBeChecked();

  await user.click(screen.getByText('Person'));
  expect(box).toBeChecked();

  await user.keyboard(' ');
  expect(box).not.toBeChecked();
});

test('checkbox: shows the checked state it is given', () => {
  render(<Checkbox label="Vehicle" checked onChange={vi.fn()} />);

  expect(screen.getByRole('checkbox')).toBeChecked();
});

test('checkbox: does not toggle when disabled', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Checkbox label="Animal" disabled onChange={onChange} />);

  await user.click(screen.getByText('Animal'));

  expect(screen.getByRole('checkbox')).toBeDisabled();
  expect(onChange).not.toHaveBeenCalled();
});

test('radio: is a labelled native radio', async () => {
  const user = userEvent.setup();
  render(<Radio label="All" name="cameras" />);

  await user.click(screen.getByText('All'));

  expect(screen.getByRole('radio', { name: 'All' })).toBeChecked();
});

function Scope({ onChange }: { onChange?: (value: string) => void }) {
  const [value, setValue] = useState('all');
  return (
    <RadioGroup
      label="Cameras"
      options={[
        { value: 'all', label: 'All' },
        { value: 'custom', label: 'Custom' },
        { value: 'none', label: 'None', disabled: true },
      ]}
      value={value}
      onChange={(next) => {
        setValue(next);
        onChange?.(next);
      }}
    />
  );
}

test('radio group: is named and shows the selected option', () => {
  render(<Scope />);

  expect(screen.getByRole('radiogroup', { name: 'Cameras' })).toBeInTheDocument();
  expect(screen.getByRole('radio', { name: 'All' })).toBeChecked();
  expect(screen.getByRole('radio', { name: 'Custom' })).not.toBeChecked();
  expect(screen.getByRole('radio', { name: 'None' })).toBeDisabled();
});

test('radio group: changes by click', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Scope onChange={onChange} />);

  await user.click(screen.getByText('Custom'));

  expect(onChange).toHaveBeenCalledWith('custom');
  expect(screen.getByRole('radio', { name: 'Custom' })).toBeChecked();
});

test('radio group: Tab reaches the selected option and the arrow keys move the choice', async () => {
  const user = userEvent.setup();
  const onChange = vi.fn();
  render(<Scope onChange={onChange} />);

  await user.tab();
  expect(screen.getByRole('radio', { name: 'All' })).toHaveFocus();

  await user.keyboard('{ArrowRight}');
  expect(onChange).toHaveBeenLastCalledWith('custom');
  expect(screen.getByRole('radio', { name: 'Custom' })).toHaveFocus();

  await user.keyboard('{ArrowLeft}');
  expect(onChange).toHaveBeenLastCalledWith('all');
});
