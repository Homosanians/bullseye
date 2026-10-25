import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { Table, type TableColumn } from './Table';

interface Camera {
  id: string;
  name: string;
}

const CAMERAS: Camera[] = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
];

function Cameras({ onSelect }: { onSelect: (key: string) => void }) {
  const columns: TableColumn<Camera>[] = [
    {
      key: 'name',
      header: 'Name',
      render: (camera) => camera.name,
      accessory: (camera) =>
        camera.id === 'yard' ? (
          <>
            <button type="button">Extra on Yard</button>
            <span role="tooltip">A tip about Yard</span>
          </>
        ) : null,
    },
    { key: 'model', header: 'Model', render: () => 'Dome' },
  ];
  return (
    <Table
      label="Cameras"
      columns={columns}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      selection={{ columnKey: 'name', selectedKey: null, onSelect }}
    />
  );
}

test('an accessory sits after the row button in the same cell, and the row button stays the name', () => {
  render(<Cameras onSelect={vi.fn()} />);

  const yard = screen.getByRole('row', { name: /Yard/ });
  const cell = within(yard).getAllByRole('cell')[0];
  const buttons = within(cell as HTMLElement).getAllByRole('button');
  expect(buttons.map((button) => button.textContent)).toEqual(['Yard', 'Extra on Yard']);
  expect(buttons[0]).toHaveAttribute('data-row-select');
  expect(buttons[1]).not.toHaveAttribute('data-row-select');
});

test('a click on the accessory or on its tip does not select the row; a click on the row does', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  render(<Cameras onSelect={onSelect} />);

  await user.click(screen.getByRole('button', { name: 'Extra on Yard' }));
  await user.click(screen.getByRole('tooltip', { hidden: true }));
  expect(onSelect).not.toHaveBeenCalled();

  await user.click(within(screen.getByRole('row', { name: /Yard/ })).getByText('Dome'));
  expect(onSelect).toHaveBeenCalledExactlyOnceWith('yard');
});

test('a selection column without an accessory has no wrapper around its button', () => {
  render(
    <Table
      label="Cameras"
      columns={[{ key: 'name', header: 'Name', render: (camera: Camera) => camera.name }]}
      rows={CAMERAS}
      rowKey={(camera) => camera.id}
      selection={{ columnKey: 'name', selectedKey: null, onSelect: vi.fn() }}
    />,
  );

  const gate = screen.getByRole('row', { name: /Gate/ });
  const button = within(gate).getByRole('button', { name: 'Gate' });
  expect(button.parentElement?.tagName).toBe('TD');
});
