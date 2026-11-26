import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ListMenu, type ListMenuOption } from './ListMenu';

const ROWS: ListMenuOption[] = [
  { value: 'gate', label: 'Gate' },
  { value: 'yard', label: 'Yard' },
  { value: 'drive', label: 'Dune' },
];

test('rows read again while the menu has the keys keep the active row by its value', async () => {
  const onChoose = vi.fn();
  const user = userEvent.setup();
  const menu = (options: ListMenuOption[]) => (
    <ListMenu
      label="Saved filters"
      options={options}
      value="gate"
      takeFocus
      onChoose={onChoose}
      onClose={vi.fn()}
    />
  );
  const { rerender } = render(menu(ROWS));
  await user.keyboard('{ArrowDown}');
  expect(screen.getByRole('menuitemradio', { name: 'Yard' })).toHaveFocus();
  // A filter saved elsewhere arrives above it: Yard stays the active row, so Enter picks Yard.
  rerender(menu([{ value: 'alarms', label: 'Camera alarms' }, ...ROWS]));
  expect(screen.getByRole('menuitemradio', { name: 'Yard' })).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(onChoose).toHaveBeenCalledWith('yard');
});

test('the active row gone, the keys stay on the row in its place', async () => {
  const onChoose = vi.fn();
  const user = userEvent.setup();
  const menu = (options: ListMenuOption[]) => (
    <ListMenu
      label="Saved filters"
      options={options}
      value="gate"
      takeFocus
      onChoose={onChoose}
      onClose={vi.fn()}
    />
  );
  const { rerender } = render(menu(ROWS));
  await user.keyboard('{ArrowDown}');
  rerender(menu(ROWS.filter((row) => row.value !== 'yard')));
  await user.keyboard('{Enter}');
  expect(onChoose).toHaveBeenCalledWith('drive');
});
