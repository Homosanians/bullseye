import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { ListMenu } from './ListMenu';
import { Modal } from './Modal';
import { Select } from './Select';

const OPTIONS = [
  { value: 'outdoor', label: 'Outdoor' },
  { value: 'indoor', label: 'Indoor' },
];

function WithSelect({ onClose }: { onClose: () => void }) {
  return (
    <Modal title="Layers" onClose={onClose}>
      <Select label="Tag" options={OPTIONS} defaultValue="indoor" />
    </Modal>
  );
}

function WithMenu({ onClose }: { onClose: () => void }) {
  const [open, setOpen] = useState(false);
  return (
    <Modal title="Layers" onClose={onClose}>
      <div style={{ position: 'relative' }}>
        <button
          type="button"
          onClick={() => {
            setOpen(true);
          }}
        >
          Menu
        </button>
        {open && (
          <ListMenu
            label="Range"
            options={OPTIONS}
            value="indoor"
            takeFocus
            onChoose={() => undefined}
            onClose={() => {
              setOpen(false);
            }}
          />
        )}
      </div>
    </Modal>
  );
}

test('Escape in an open Select inside a Modal closes the list only, and the next one closes the Modal', async () => {
  const onClose = vi.fn();
  render(<WithSelect onClose={onClose} />);
  await userEvent.click(screen.getByRole('combobox'));
  expect(screen.getByRole('listbox')).toBeInTheDocument();

  await userEvent.keyboard('{Escape}');

  expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
  expect(onClose).not.toHaveBeenCalled();
  expect(screen.getByRole('dialog', { name: 'Layers' })).toBeInTheDocument();

  await userEvent.keyboard('{Escape}');

  expect(onClose).toHaveBeenCalledOnce();
});

test('Escape in an open ListMenu inside a Modal closes the menu only, and the next one closes the Modal', async () => {
  const onClose = vi.fn();
  render(<WithMenu onClose={onClose} />);
  await userEvent.click(screen.getByRole('button', { name: 'Menu' }));
  expect(screen.getByRole('menu', { name: 'Range' })).toBeInTheDocument();

  await userEvent.keyboard('{Escape}');

  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(onClose).not.toHaveBeenCalled();

  await userEvent.keyboard('{Escape}');

  expect(onClose).toHaveBeenCalledOnce();
});
