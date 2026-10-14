import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { FilterColumn, FilterGroup } from './FilterColumn';

function Column({ onToggle = vi.fn() }: { onToggle?: (value: string) => void }) {
  const [open, setOpen] = useState(true);
  return (
    <FilterColumn
      label="Device filters"
      open={open}
      onOpenChange={setOpen}
      top={<input aria-label="Search" />}
    >
      <FilterGroup
        title="Status"
        options={[
          { value: 'online', label: 'Online', count: 8, checked: true },
          { value: 'offline', label: 'Offline', count: 0, checked: false },
        ]}
        onToggle={onToggle}
      />
      <FilterGroup title="Model" options={[]} onToggle={onToggle} empty="No models yet." />
    </FilterColumn>
  );
}

test('the column is a region named for its filters, with a heading per group', () => {
  render(<Column />);

  const region = screen.getByRole('region', { name: 'Device filters' });
  expect(region).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Status' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Model' })).toBeInTheDocument();
  expect(screen.getByText('No models yet.')).toBeInTheDocument();
});

test('an option is a checkbox named with its count, and toggling it says which', async () => {
  const onToggle = vi.fn();
  render(<Column onToggle={onToggle} />);

  const online = screen.getByRole('checkbox', { name: 'Online (8)' });
  expect(online).toBeChecked();
  expect(screen.getByRole('checkbox', { name: 'Offline (0)' })).not.toBeChecked();

  await userEvent.click(screen.getByRole('checkbox', { name: 'Offline (0)' }));
  expect(onToggle).toHaveBeenCalledWith('offline');
});

test('a group closes from its heading, and the column folds to its toggle', async () => {
  render(<Column />);

  await userEvent.click(screen.getByRole('button', { name: 'Status' }));
  expect(screen.queryByRole('checkbox', { name: 'Online (8)' })).toBeNull();

  const fold = screen.getByRole('button', { name: 'Hide filters' });
  expect(fold).toHaveAttribute('aria-expanded', 'true');
  await userEvent.click(fold);

  const unfold = screen.getByRole('button', { name: 'Show filters' });
  expect(unfold).toHaveAttribute('aria-expanded', 'false');
  expect(unfold).toHaveFocus();
  expect(screen.queryByRole('searchbox')).toBeNull();
  expect(screen.queryByRole('heading', { name: 'Status' })).toBeNull();
  // Still a named region, so it can be found to open it again.
  expect(screen.getByRole('region', { name: 'Device filters' })).toBeInTheDocument();
});
