import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { CheckboxTree, type CheckboxTreeItem } from './CheckboxTree';

function Tree({
  items,
  start = [],
  onChange = vi.fn(),
}: {
  items: CheckboxTreeItem[];
  start?: string[];
  onChange?: (next: Set<string>) => void;
}) {
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set(start));
  return (
    <CheckboxTree
      label="Status"
      items={items}
      checked={checked}
      tickParents
      mixedTicksAll
      onChange={(next) => {
        setChecked(next);
        onChange(next);
      }}
    />
  );
}

test('a count stands at the right of its row and is said in the box name, "Online (8)"', async () => {
  const onChange = vi.fn();
  render(
    <Tree
      items={[
        { id: 'online', label: 'Online', count: 8 },
        { id: 'offline', label: 'Offline', count: 0 },
      ]}
      onChange={onChange}
    />,
  );
  const online = screen.getByRole('checkbox', { name: 'Online (8)' });
  expect(screen.getByText('8')).toHaveAttribute('aria-hidden', 'true');
  // No middle dots and no brackets drawn: the number alone, in its own column.
  expect(screen.queryByText('(8)')).toBeNull();
  await userEvent.click(online);
  expect(onChange).toHaveBeenLastCalledWith(new Set(['online']));
});

test('a trailing control sits at the row end, outside the label: pressing it does not tick the box', async () => {
  const press = vi.fn();
  render(
    <Tree
      items={[
        {
          id: 'gate',
          label: 'Gate',
          trailing: (
            <button type="button" onClick={press}>
              Whole picture
            </button>
          ),
          below: <p>Zones of Gate</p>,
        },
      ]}
      start={['gate']}
    />,
  );
  await userEvent.click(screen.getByRole('button', { name: 'Whole picture' }));
  expect(press).toHaveBeenCalledOnce();
  expect(screen.getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  // What goes under a row shows under it, in the row's list item.
  const row = screen.getByRole('checkbox', { name: 'Gate' }).closest('li');
  expect(within(row as HTMLElement).getByText('Zones of Gate')).toBeInTheDocument();
});

test('a parent is mixed while some of its children are ticked, ticked when all are', async () => {
  render(
    <Tree
      items={[
        {
          id: 'all',
          label: 'Camera alarms',
          fold: 'open',
          children: [
            { id: 'motion', label: 'Motion' },
            { id: 'tamper', label: 'Tamper' },
          ],
        },
      ]}
      start={['all', 'motion']}
    />,
  );
  const parent = screen.getByRole('checkbox', { name: 'Camera alarms' });
  expect((parent as HTMLInputElement).indeterminate).toBe(true);
  await userEvent.click(screen.getByRole('checkbox', { name: 'Tamper' }));
  expect((parent as HTMLInputElement).indeterminate).toBe(false);
  expect(parent).toBeChecked();
  // A group folds under its chevron.
  await userEvent.click(screen.getByRole('button', { name: 'Fold Camera alarms' }));
  expect(screen.queryByRole('checkbox', { name: 'Motion' })).toBeNull();
});

test('rows are compact: the dense list-row token, never a raw height', () => {
  const css = readFileSync(resolve(import.meta.dirname, 'CheckboxTree.module.css'), 'utf8');
  const row = /\n\.row \{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(row).toContain('min-height: var(--size-list-row-dense)');
  expect(row).not.toMatch(/\d+px/);
});
