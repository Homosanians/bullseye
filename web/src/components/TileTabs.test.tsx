import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Bell, Car, PersonStanding } from 'lucide-react';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { TileTabs } from './TileTabs';
import { cssClass } from '../test/cssClass';
import styles from './TileTabs.module.css';

function Triggers({ onPick, small }: { onPick?: (value: string) => void; small?: boolean }) {
  const [value, setValue] = useState('person');
  return (
    <TileTabs
      label="Trigger source"
      smallCaptions={small}
      tabs={[
        { value: 'person', label: 'Person', icon: PersonStanding },
        { value: 'vehicle', label: 'Vehicle', icon: Car },
        { value: 'alarm', label: 'Alarm', icon: Bell, panelId: 'alarm-panel' },
      ]}
      value={value}
      onChange={(next) => {
        setValue(next);
        onPick?.(next);
      }}
    />
  );
}

const tab = (name: string) => screen.getByRole('tab', { name });

test('is a named tab list with one selected tile', () => {
  render(<Triggers />);

  expect(screen.getByRole('tablist', { name: 'Trigger source' })).toBeInTheDocument();
  expect(screen.getAllByRole('tab')).toHaveLength(3);
  expect(tab('Person')).toHaveAttribute('aria-selected', 'true');
  expect(tab('Person')).toHaveClass(cssClass(styles, 'selected'));
  expect(tab('Vehicle')).toHaveAttribute('aria-selected', 'false');
  expect(tab('Vehicle')).not.toHaveClass(cssClass(styles, 'selected'));
  expect(tab('Alarm')).toHaveAttribute('aria-controls', 'alarm-panel');
});

test('selects a tile by click', async () => {
  const user = userEvent.setup();
  const onPick = vi.fn();
  render(<Triggers onPick={onPick} />);

  await user.click(tab('Vehicle'));

  expect(onPick).toHaveBeenCalledWith('vehicle');
  expect(tab('Vehicle')).toHaveAttribute('aria-selected', 'true');
});

test('only the selected tile is in the Tab order', async () => {
  const user = userEvent.setup();
  render(<Triggers />);

  expect(tab('Person')).toHaveAttribute('tabindex', '0');
  expect(tab('Vehicle')).toHaveAttribute('tabindex', '-1');

  await user.tab();
  expect(tab('Person')).toHaveFocus();
  await user.tab();
  expect(document.body).toHaveFocus();
});

test('arrow keys move the selection and wrap around; Home and End jump', async () => {
  const user = userEvent.setup();
  render(<Triggers />);
  await user.tab();

  await user.keyboard('{ArrowRight}');
  expect(tab('Vehicle')).toHaveFocus();
  expect(tab('Vehicle')).toHaveAttribute('aria-selected', 'true');

  await user.keyboard('{ArrowRight}{ArrowRight}');
  expect(tab('Person')).toHaveFocus();

  await user.keyboard('{ArrowLeft}');
  expect(tab('Alarm')).toHaveFocus();

  await user.keyboard('{Home}');
  expect(tab('Person')).toHaveAttribute('aria-selected', 'true');

  await user.keyboard('{End}');
  expect(tab('Alarm')).toHaveAttribute('aria-selected', 'true');
  expect(tab('Alarm')).toHaveFocus();
});

test('renders the small captions of the Action card', () => {
  render(<Triggers small />);

  expect(tab('Person')).toHaveClass(cssClass(styles, 'tile'), cssClass(styles, 'small'));
});
