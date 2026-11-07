import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { SortableList } from './SortableList';

const ITEMS = ['Door', 'Gate', 'Yard'];

function show(onMove = vi.fn()) {
  render(
    <SortableList
      label="My filters"
      items={ITEMS}
      keyOf={(item) => item}
      nameOf={(item) => item}
      render={(item) => <span>{item}</span>}
      onMove={onMove}
    />,
  );
  return onMove;
}

test('from the keyboard: Space lifts, the arrows move, Space drops, each step said aloud', async () => {
  const onMove = show();
  const user = userEvent.setup();
  screen.getByRole('button', { name: 'Move Door' }).focus();
  await user.keyboard(' ');
  expect(screen.getByRole('status')).toHaveTextContent('Door, 1 of 3. Lifted');
  await user.keyboard('{ArrowDown}{ArrowDown}');
  expect(screen.getByRole('status')).toHaveTextContent('Door, 3 of 3');
  expect(
    within(screen.getByRole('list', { name: 'My filters' }))
      .getAllByRole('listitem')
      .map((row) => row.textContent),
  ).toEqual(['Gate', 'Yard', 'Door']);
  await user.keyboard(' ');
  expect(onMove).toHaveBeenCalledWith(['Gate', 'Yard', 'Door']);
  expect(screen.getByRole('status')).toHaveTextContent('Door, 3 of 3. Dropped.');
});

test('Escape puts the row back, and nothing is written', async () => {
  const onMove = show();
  const user = userEvent.setup();
  screen.getByRole('button', { name: 'Move Gate' }).focus();
  await user.keyboard(' {ArrowUp}{Escape}');
  expect(
    within(screen.getByRole('list', { name: 'My filters' }))
      .getAllByRole('listitem')
      .map((row) => row.textContent),
  ).toEqual(ITEMS);
  expect(onMove).not.toHaveBeenCalled();
});

test('a drop the list refuses is shown refused, said aloud, and put back', async () => {
  const onMove = vi.fn();
  render(
    <SortableList
      label="My filters"
      items={ITEMS}
      keyOf={(item) => item}
      nameOf={(item) => item}
      render={(item) => <span>{item}</span>}
      onMove={onMove}
      canDrop={(_key, order) => order[0] === 'Door'}
      refusal="Pinned filters stay first"
    />,
  );
  const user = userEvent.setup();
  screen.getByRole('button', { name: 'Move Gate' }).focus();
  await user.keyboard(' {ArrowUp}');
  expect(screen.getByRole('status')).toHaveTextContent('Pinned filters stay first');
  expect(screen.getAllByRole('listitem')[0]).toHaveAttribute('data-refused');
  await user.keyboard(' ');
  expect(onMove).not.toHaveBeenCalled();
  expect(screen.getAllByRole('listitem').map((row) => row.textContent)).toEqual(ITEMS);
});

test('a list that changes under a lifted row cancels the drag', async () => {
  const onMove = vi.fn();
  const props = {
    label: 'My filters',
    keyOf: (item: string) => item,
    nameOf: (item: string) => item,
    render: (item: string) => <span>{item}</span>,
    onMove,
  };
  const { rerender } = render(<SortableList {...props} items={ITEMS} />);
  const user = userEvent.setup();
  screen.getByRole('button', { name: 'Move Door' }).focus();
  await user.keyboard(' {ArrowDown}');
  rerender(<SortableList {...props} items={[...ITEMS, 'Porch']} />);
  expect(screen.getAllByRole('listitem').map((row) => row.textContent)).toEqual([
    ...ITEMS,
    'Porch',
  ]);
  expect(screen.getByRole('status')).toHaveTextContent('The list changed');
});
