import { fireEvent, render, screen, within } from '@testing-library/react';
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

test('Escape on a lifted row goes no further; on a row at rest it does', async () => {
  const outside = vi.fn();
  document.addEventListener('keydown', outside);
  try {
    show();
    const user = userEvent.setup();
    screen.getByRole('button', { name: 'Move Gate' }).focus();
    await user.keyboard(' ');
    outside.mockClear();
    await user.keyboard('{Escape}');
    expect(outside).not.toHaveBeenCalled();
    await user.keyboard('{Escape}');
    expect(outside).toHaveBeenCalledTimes(1);
  } finally {
    document.removeEventListener('keydown', outside);
  }
});

test('leaving a lifted row drops it where it is shown', async () => {
  const onMove = show();
  const user = userEvent.setup();
  screen.getByRole('button', { name: 'Move Door' }).focus();
  await user.keyboard(' {ArrowDown}');
  await user.tab();
  expect(onMove).toHaveBeenCalledTimes(1);
  expect(onMove).toHaveBeenCalledWith(['Gate', 'Door', 'Yard']);
});

/** Rows 40 px high, and a list that holds the pointer. */
function layOut() {
  const list = screen.getByRole('list');
  const hold = vi.fn();
  list.setPointerCapture = hold;
  for (const [at, row] of screen.getAllByRole('listitem').entries()) {
    row.getBoundingClientRect = () => ({ top: at * 40, height: 40 }) as DOMRect;
  }
  return { list, hold };
}

test('the list holds the pointer, since the dragged row itself moves in the page', () => {
  const onMove = show();
  const { list, hold } = layOut();
  fireEvent.pointerDown(screen.getByRole('button', { name: 'Move Door' }), {
    button: 0,
    pointerId: 1,
    clientY: 20,
  });
  expect(hold).toHaveBeenCalledWith(1);
  fireEvent.pointerMove(list, { pointerId: 1, clientY: 119 });
  fireEvent.pointerUp(list, { pointerId: 1 });
  expect(onMove).toHaveBeenCalledTimes(1);
  expect(onMove).toHaveBeenCalledWith(['Gate', 'Yard', 'Door']);
});

test('a drag the list cancelled stays cancelled while the pointer goes on', () => {
  const onMove = vi.fn();
  const props = {
    label: 'My filters',
    keyOf: (item: string) => item,
    nameOf: (item: string) => item,
    render: (item: string) => <span>{item}</span>,
    onMove,
  };
  const { rerender } = render(<SortableList {...props} items={ITEMS} />);
  const { list } = layOut();
  fireEvent.pointerDown(screen.getByRole('button', { name: 'Move Door' }), {
    button: 0,
    pointerId: 1,
    clientY: 20,
  });
  rerender(<SortableList {...props} items={['Gate', 'Yard']} />);
  fireEvent.pointerMove(list, { pointerId: 1, clientY: 10 });
  fireEvent.pointerUp(list, { pointerId: 1 });
  expect(screen.getAllByRole('listitem').map((row) => row.textContent)).toEqual(['Gate', 'Yard']);
  expect(onMove).not.toHaveBeenCalled();
});
