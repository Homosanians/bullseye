import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { StatusDot } from './StatusDot';
import { Table, type SortState, type TableColumn } from './Table';

interface Camera {
  id: string;
  name: string;
  model: string;
}

const CAMERAS: Camera[] = [
  { id: 'gate', name: 'Gate', model: 'Bullet 4K' },
  { id: 'yard', name: 'Yard', model: 'Dome 2K' },
  { id: 'hall', name: 'Hall', model: 'Turret 2K' },
];

const COLUMNS: TableColumn<Camera>[] = [
  { key: 'dot', header: 'State', hideHeader: true, kind: 'dot', render: () => <StatusDot /> },
  { key: 'name', header: 'Name', sortable: true, width: 180, render: (camera) => camera.name },
  { key: 'model', header: 'Model', render: (camera) => camera.model },
];

function Cameras({
  rows = CAMERAS,
  sort = null,
  onSort,
  onSelect,
}: {
  rows?: Camera[];
  sort?: SortState | null;
  onSort?: (key: string) => void;
  onSelect?: (key: string) => void;
}) {
  const [selected, setSelected] = useState<string | null>(null);
  return (
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={rows}
      rowKey={(camera) => camera.id}
      sort={sort}
      onSort={onSort}
      selection={{
        columnKey: 'name',
        selectedKey: selected,
        onSelect: (key) => {
          setSelected(key);
          onSelect?.(key);
        },
      }}
      empty="No cameras."
    />
  );
}

const row = (name: string) => {
  const found = screen.getByRole('button', { name }).closest('tr');
  if (!found) throw new Error(`no row for ${name}`);
  return found;
};

test('renders a named table with a header row and one row per item', () => {
  render(<Cameras />);

  const table = screen.getByRole('table', { name: 'Cameras' });
  expect(
    within(table)
      .getAllByRole('columnheader')
      .map((th) => th.textContent),
  ).toEqual(['State', 'Name', 'Model']);
  expect(within(table).getAllByRole('row')).toHaveLength(4);
  expect(within(row('Yard')).getByText('Dome 2K')).toBeInTheDocument();
});

test('hides a header visually but keeps it for assistive technology', () => {
  render(<Cameras />);

  expect(screen.getByText('State')).toHaveClass('sr-only');
});

test('renders the status dot column', () => {
  render(<Cameras />);

  const cell = row('Gate').querySelector('td');
  expect(cell).toHaveClass('dotCell');
  expect(cell?.querySelector('[data-tone="success"]')).not.toBeNull();
});

test('a sortable header is a button; other headers are not', () => {
  render(<Cameras />);

  expect(screen.getByRole('button', { name: 'Name' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Model' })).not.toBeInTheDocument();
});

test('announces the sort state of a sortable header', () => {
  const { rerender } = render(<Cameras />);
  const header = () => screen.getByRole('columnheader', { name: 'Name' });
  expect(header()).toHaveAttribute('aria-sort', 'none');
  expect(screen.getByRole('columnheader', { name: 'Model' })).not.toHaveAttribute('aria-sort');

  rerender(<Cameras sort={{ key: 'name', direction: 'ascending' }} />);
  expect(header()).toHaveAttribute('aria-sort', 'ascending');
  expect(screen.getByRole('button', { name: 'Name' })).toHaveClass('sorted');

  rerender(<Cameras sort={{ key: 'name', direction: 'descending' }} />);
  expect(header()).toHaveAttribute('aria-sort', 'descending');
});

test('asks for a sort by click, Enter and Space on the header', async () => {
  const user = userEvent.setup();
  const onSort = vi.fn();
  render(<Cameras onSort={onSort} />);

  await user.click(screen.getByRole('button', { name: 'Name' }));
  await user.keyboard('{Enter}');
  await user.keyboard(' ');

  expect(onSort).toHaveBeenCalledTimes(3);
  expect(onSort).toHaveBeenCalledWith('name');
});

test('no row is selected at first', () => {
  render(<Cameras />);

  for (const tr of screen.getAllByRole('row').slice(1)) {
    expect(tr).toHaveAttribute('aria-selected', 'false');
  }
});

test('selects a row by click and marks it', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  render(<Cameras onSelect={onSelect} />);

  await user.click(screen.getByRole('button', { name: 'Yard' }));

  expect(onSelect).toHaveBeenCalledWith('yard');
  expect(row('Yard')).toHaveAttribute('aria-selected', 'true');
  expect(row('Yard')).toHaveClass('selected');
  expect(screen.getByRole('button', { name: 'Yard' })).toHaveAttribute('aria-pressed', 'true');
  expect(row('Gate')).toHaveAttribute('aria-selected', 'false');
});

test('rows are reached with Tab, walked with the arrow keys and selected with Enter or Space', async () => {
  const user = userEvent.setup();
  render(<Cameras />);

  await user.tab(); // the Name header
  await user.tab();
  expect(screen.getByRole('button', { name: 'Gate' })).toHaveFocus();

  await user.keyboard('{ArrowDown}{ArrowDown}');
  expect(screen.getByRole('button', { name: 'Hall' })).toHaveFocus();
  await user.keyboard('{ArrowDown}');
  expect(screen.getByRole('button', { name: 'Hall' })).toHaveFocus();

  await user.keyboard('{Enter}');
  expect(row('Hall')).toHaveAttribute('aria-selected', 'true');

  await user.keyboard('{ArrowUp}');
  await user.keyboard(' ');
  expect(row('Yard')).toHaveAttribute('aria-selected', 'true');
  expect(row('Hall')).toHaveAttribute('aria-selected', 'false');
});

test('shows the empty text when there are no rows', () => {
  render(<Cameras rows={[]} />);

  expect(screen.getByRole('cell', { name: 'No cameras.' })).toHaveAttribute('colspan', '3');
});

test('without selection, cells hold plain content', () => {
  render(<Table label="Cameras" columns={COLUMNS} rows={CAMERAS} rowKey={(c) => c.id} />);

  expect(screen.getByRole('cell', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Gate' })).not.toBeInTheDocument();
  expect(screen.getAllByRole('row')[1]).not.toHaveAttribute('aria-selected');
});
