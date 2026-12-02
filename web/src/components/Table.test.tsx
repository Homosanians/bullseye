import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { english } from '../i18n/generated/english';
import { StatusDot } from './StatusDot';
import { Table, type SortState, type TableColumn } from './Table';
import { cssClass } from '../test/cssClass';
import styles from './Table.module.css';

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
  expect(cell).toHaveClass(cssClass(styles, 'dotCell'));
  expect(cell?.querySelector('[data-tone="success"]')).not.toBeNull();
});

test('a dot column with no width of its own is 24 px, not a share of the spare width', () => {
  render(<Cameras />);

  const cols = screen.getByRole('table', { name: 'Cameras' }).querySelectorAll('col');
  expect(cols[0]).toHaveStyle({ width: '24px' });
  expect(cols[2]?.getAttribute('style')).toBeNull();
});

test('a dot column keeps a width it sets', () => {
  render(
    <Table
      label="Wide dots"
      columns={[
        {
          key: 'dot',
          header: 'State',
          hideHeader: true,
          kind: 'dot',
          width: 40,
          render: () => <StatusDot />,
        },
        { key: 'name', header: 'Name', render: (camera: Camera) => camera.name },
      ]}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
    />,
  );

  const cols = screen.getByRole('table', { name: 'Wide dots' }).querySelectorAll('col');
  expect(cols[0]).toHaveStyle({ width: '40px' });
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
  expect(screen.getByRole('button', { name: 'Name' })).toHaveClass(cssClass(styles, 'sorted'));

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

const pressed = (name: string) => screen.getByRole('button', { name }).getAttribute('aria-pressed');

test('no row is selected at first', () => {
  render(<Cameras />);

  expect(['Gate', 'Yard', 'Hall'].map(pressed)).toEqual(['false', 'false', 'false']);
});

test('selects a row by click and marks it', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  render(<Cameras onSelect={onSelect} />);

  await user.click(screen.getByRole('button', { name: 'Yard' }));

  expect(onSelect).toHaveBeenCalledWith('yard');
  expect(pressed('Yard')).toBe('true');
  expect(row('Yard')).toHaveClass(cssClass(styles, 'selected'));
  expect(pressed('Gate')).toBe('false');
});

test('says "pressed" on the row button only: a plain table row has no selected state', async () => {
  const user = userEvent.setup();
  render(<Cameras />);

  await user.click(screen.getByRole('button', { name: 'Yard' }));

  for (const tr of screen.getAllByRole('row')) {
    expect(tr).not.toHaveAttribute('aria-selected');
  }
});

test('a click on any cell of the row selects it, once', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  render(<Cameras onSelect={onSelect} />);

  await user.click(screen.getByText('Dome 2K'));
  expect(onSelect).toHaveBeenCalledExactlyOnceWith('yard');

  // The button is inside the row: its click must not count twice.
  await user.click(screen.getByRole('button', { name: 'Hall' }));
  expect(onSelect).toHaveBeenCalledTimes(2);
  expect(onSelect).toHaveBeenLastCalledWith('hall');
});

test('selecting cell text with the pointer does not select the row', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  render(<Cameras onSelect={onSelect} />);
  const cell = screen.getByText('Dome 2K');

  // A drag across the text leaves a selection behind when the click arrives.
  await user.pointer([
    { keys: '[MouseLeft>]', target: cell, offset: 0 },
    { target: cell, offset: 4 },
    { keys: '[/MouseLeft]' },
  ]);

  expect(window.getSelection()?.toString()).toBe('Dome');
  expect(onSelect).not.toHaveBeenCalled();
});

test('no layer covers the cells, so their text can be selected', () => {
  render(<Cameras />);

  // The row button used to stretch an ::after over the whole row.
  // Gone from Table.module.css, so matched by its name inside the scoped class.
  expect(screen.getByRole('button', { name: 'Gate' }).className).not.toMatch(/rowCover/);
  expect(row('Gate')).toHaveClass(cssClass(styles, 'selectable'));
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
  expect(pressed('Hall')).toBe('true');

  await user.keyboard('{ArrowUp}');
  await user.keyboard(' ');
  expect(pressed('Yard')).toBe('true');
  expect(pressed('Hall')).toBe('false');
});

test('shows the empty text when there are no rows', () => {
  render(<Cameras rows={[]} />);

  expect(screen.getByRole('cell', { name: 'No cameras.' })).toHaveAttribute('colspan', '3');
});

test('without selection, cells hold plain content', () => {
  render(<Table label="Cameras" columns={COLUMNS} rows={CAMERAS} rowKey={(c) => c.id} />);

  expect(screen.getByRole('cell', { name: 'Gate' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Gate' })).not.toBeInTheDocument();
  expect(screen.getAllByRole('row')[1]).not.toHaveClass(cssClass(styles, 'selectable'));
});

test('rows whose data did not change are not drawn again, and keep their element', () => {
  const drawn = vi.fn((camera: Camera) => camera.name);
  const columns: TableColumn<Camera>[] = [{ key: 'name', header: 'Name', render: drawn }];
  const rowKey = (camera: Camera) => camera.id;
  const table = (rows: Camera[]) => (
    <Table
      label="Cameras"
      columns={columns}
      rows={rows}
      // New functions each time, as a screen passes them: they must not count as a change.
      rowKey={(camera) => rowKey(camera)}
      selection={{ columnKey: 'name', selectedKey: null, onSelect: () => undefined }}
    />
  );
  const { rerender } = render(table(CAMERAS));
  const gateRow = screen.getByRole('row', { name: 'Gate' });
  drawn.mockClear();

  const renamed = { ...(CAMERAS[1] as Camera), name: 'Back yard' };
  rerender(table([CAMERAS[0] as Camera, renamed, CAMERAS[2] as Camera]));

  expect(drawn.mock.calls.map(([camera]) => camera.id)).toEqual(['yard']);
  expect(screen.getByRole('row', { name: 'Gate' })).toBe(gateRow);
  expect(screen.getByRole('row', { name: 'Back yard' })).toBeInTheDocument();
});

test('a row is drawn again when it becomes selected, and the latest onSelect is called', async () => {
  const drawn = vi.fn((camera: Camera) => camera.name);
  const columns: TableColumn<Camera>[] = [{ key: 'name', header: 'Name', render: drawn }];
  const first = vi.fn();
  const latest = vi.fn();
  const table = (selectedKey: string | null, onSelect: (key: string) => void) => (
    <Table
      label="Cameras"
      columns={columns}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      selection={{ columnKey: 'name', selectedKey, onSelect }}
    />
  );
  const { rerender } = render(table(null, first));
  drawn.mockClear();

  rerender(table('hall', latest));

  expect(drawn.mock.calls.map(([camera]) => camera.id)).toEqual(['hall']);
  expect(screen.getByRole('button', { name: 'Hall' })).toHaveAttribute('aria-pressed', 'true');
  await userEvent.click(screen.getByRole('button', { name: 'Gate' }));
  expect(latest).toHaveBeenCalledWith('gate');
  expect(first).not.toHaveBeenCalled();
});

test('in development a table whose columns are new on every render says so, once', () => {
  const said = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const table = (columns: TableColumn<Camera>[]) => (
    <Table label="Cameras" columns={columns} rows={CAMERAS} rowKey={(camera) => camera.id} />
  );
  try {
    const { rerender } = render(table(COLUMNS));
    // Memoised columns: as many renders as it takes, nothing is said.
    for (let index = 0; index < 4; index++) rerender(table(COLUMNS));
    expect(said).not.toHaveBeenCalled();

    // New columns with the same keys each time, as a screen that forgot useMemo passes them.
    for (let index = 0; index < 5; index++) rerender(table([...COLUMNS]));
    expect(said).toHaveBeenCalledTimes(1);
    expect(String(said.mock.calls[0]?.[0])).toContain('Table "Cameras"');
  } finally {
    said.mockRestore();
  }
});

test('a short header keeps its full words for assistive technology, and only the sorted arrow shows', () => {
  render(
    <Table
      label="Cameras"
      columns={[
        ...COLUMNS,
        {
          key: 'resolution',
          header: 'Resolution',
          fullHeader: 'Recording resolution',
          sortable: true,
          render: () => '4K',
        },
      ]}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      sort={{ key: 'name', direction: 'ascending' }}
    />,
  );

  const header = screen.getByRole('columnheader', { name: 'Recording resolution' });
  expect(header).toHaveTextContent('Resolution');
  expect(within(header).getByRole('button', { name: 'Recording resolution' })).toBeInTheDocument();
  expect(screen.getByRole('columnheader', { name: 'Name' }).querySelector('button')).toHaveClass(
    cssClass(styles, 'sorted'),
  );
  expect(header.querySelector('button')).not.toHaveClass(cssClass(styles, 'sorted'));
});

function Openable({
  openKey,
  onToggle,
}: {
  openKey: string | null;
  onToggle?: (key: string) => void;
}) {
  return (
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      expansion={{
        openKey,
        onToggle: onToggle ?? (() => undefined),
        render: (camera) => <p>Flow of {camera.name}</p>,
      }}
    />
  );
}

test('an opened row is followed by its details row', () => {
  render(<Openable openKey="yard" />);

  const rows = screen.getAllByRole('row');
  // The header, then three cameras and the details of the second.
  expect(rows).toHaveLength(5);
  const details = rows[3];
  expect(details).toHaveTextContent('Flow of Yard');
  expect(within(details as HTMLElement).getAllByRole('cell')).toHaveLength(1);
  expect(within(details as HTMLElement).getByRole('cell')).toHaveAttribute('colspan', '3');
  expect(screen.queryByText('Flow of Gate')).not.toBeInTheDocument();
});

test('a row opens in place under its caret, a down chevron that turns, never a "›"', () => {
  render(<Openable openKey="yard" />);
  const open = screen.getByRole('button', { name: 'Show details for yard' });
  const closed = screen.getByRole('button', { name: 'Show details for gate' });
  expect(open.querySelector('.lucide-chevron-right')).toBeNull();
  expect(open.querySelector('.lucide-chevron-down')).not.toBeNull();
  expect(getComputedStyle(open).transform).toBe('rotate(180deg)');
  expect(getComputedStyle(closed).transform).not.toContain('rotate');
});

test('the chevron says whether the row is open', async () => {
  const onToggle = vi.fn();
  render(<Openable openKey="yard" onToggle={onToggle} />);

  const open = screen.getByRole('button', { name: 'Show details for yard' });
  expect(open).toHaveAttribute('aria-expanded', 'true');
  expect(document.getElementById(open.getAttribute('aria-controls') ?? '')).toHaveTextContent(
    'Flow of Yard',
  );
  const closed = screen.getByRole('button', { name: 'Show details for gate' });
  expect(closed).toHaveAttribute('aria-expanded', 'false');

  await userEvent.click(closed);
  expect(onToggle).toHaveBeenCalledWith('gate');
});

test("the chevron's name is the catalog's words, with the row's label in them", () => {
  render(
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      expansion={{
        openKey: null,
        onToggle: () => undefined,
        label: (camera) => camera.name,
        render: () => null,
      }}
    />,
  );
  expect(english.core.table.showDetails).toBe('Show details for {row}');
  expect(screen.getByRole('button', { name: 'Show details for Gate' })).toBeInTheDocument();
});

test('a table without expansion has no chevrons', () => {
  render(<Table label="Cameras" columns={COLUMNS} rows={CAMERAS} rowKey={(camera) => camera.id} />);
  expect(screen.queryByRole('button', { name: /Show details/ })).not.toBeInTheDocument();
});

test('a closed row has no aria-controls, and the chevron names the row by its first cell or a label', () => {
  const { rerender } = render(<Openable openKey={null} />);
  const closed = screen.getByRole('button', { name: 'Show details for gate' });
  expect(closed).toHaveAttribute('aria-expanded', 'false');
  expect(closed).not.toHaveAttribute('aria-controls');

  rerender(
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      expansion={{
        openKey: null,
        onToggle: () => undefined,
        render: () => null,
        label: (c) => c.model,
      }}
    />,
  );
  expect(screen.getByRole('button', { name: 'Show details for Bullet 4K' })).toBeInTheDocument();

  // A first column of text names the row by that text.
  rerender(
    <Table
      label="Cameras"
      columns={[COLUMNS[1] as TableColumn<Camera>]}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      expansion={{ openKey: null, onToggle: () => undefined, render: () => null }}
    />,
  );
  expect(screen.getByRole('button', { name: 'Show details for Gate' })).toBeInTheDocument();
});

test('a chevron click opens the row without selecting it', async () => {
  const onSelect = vi.fn();
  const onToggle = vi.fn();
  render(
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      selection={{ columnKey: 'name', selectedKey: null, onSelect }}
      expansion={{ openKey: null, onToggle, render: () => null }}
    />,
  );
  await userEvent.click(
    screen.getAllByRole('button', { name: /Show details for/ })[0] as HTMLElement,
  );
  expect(onToggle).toHaveBeenCalledWith('gate');
  expect(onSelect).not.toHaveBeenCalled();
});

test('neighbouring columns of one group share a group header above theirs', () => {
  const grouped: TableColumn<Camera>[] = [
    { key: 'name', header: 'Name', render: (camera) => camera.name },
    { key: 'id', header: 'Id', group: 'Facts', render: (camera) => camera.id },
    { key: 'model', header: 'Model', group: 'Facts', render: (camera) => camera.model },
  ];
  render(<Table label="Cameras" columns={grouped} rows={CAMERAS} rowKey={(c) => c.id} />);

  const facts = screen.getByRole('columnheader', { name: 'Facts' });
  expect(facts).toHaveAttribute('colspan', '2');
  expect(facts).toHaveAttribute('scope', 'colgroup');
  expect(screen.getAllByRole('row')[0]?.children).toHaveLength(2);
});

test('a table with no group has one header row', () => {
  render(<Table label="Cameras" columns={COLUMNS} rows={CAMERAS} rowKey={(c) => c.id} />);
  expect(screen.getAllByRole('row')).toHaveLength(CAMERAS.length + 1);
});

test('details that fit the visible box are asked for, never given by default', () => {
  const expansion = { openKey: 'yard', onToggle: () => undefined, render: () => 'Details' };
  const { container, rerender } = render(
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(c) => c.id}
      expansion={expansion}
    />,
  );
  expect(container.querySelector(`.${cssClass(styles, 'fitVisible')}`)).toBeNull();

  rerender(
    <Table
      label="Cameras"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(c) => c.id}
      expansion={{ ...expansion, fitVisible: true }}
    />,
  );
  expect(
    container.querySelector(
      `.${cssClass(styles, 'fitVisible')} .${cssClass(styles, 'detailsBox')}`,
    ),
  ).toHaveTextContent('Details');
});

test('stickyFirstColumn keeps the first column in view: its header and each row’s first cell, nothing else', () => {
  const { unmount } = render(
    <Table label="Plain" columns={COLUMNS} rows={CAMERAS} rowKey={(camera) => camera.id} />,
  );
  expect(document.querySelectorAll(`.${cssClass(styles, 'stickyCell')}`)).toHaveLength(0);
  unmount();

  render(
    <Table
      label="Sticky"
      columns={COLUMNS}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      stickyFirstColumn
    />,
  );
  const table = screen.getByRole('table', { name: 'Sticky' });
  const [header, ...rows] = within(table).getAllByRole('row');
  expect(header?.firstElementChild).toHaveClass(cssClass(styles, 'stickyCell'));
  expect(rows).toHaveLength(3);
  for (const body of rows) {
    const [first, ...rest] = Array.from(body.children);
    expect(first).toHaveClass(cssClass(styles, 'stickyCell'));
    for (const cell of rest) expect(cell).not.toHaveClass(cssClass(styles, 'stickyCell'));
  }
});
