import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { StillLoader, StillLoaderContext } from '../../search/stills';
import { CameraPicker } from './CameraPicker';

const CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'drive', name: 'Dune' },
  { id: 'yard', name: 'Back yard' },
];

function Providers({ children }: { children: ReactNode }) {
  // The stills never answer here: each tile keeps its waiting slot.
  const stills = new StillLoader({ fetch: () => new Promise(() => undefined) });
  return (
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <StillLoaderContext value={stills}>{children}</StillLoaderContext>
    </ApiContext>
  );
}

function renderPicker(onPick = vi.fn()) {
  render(
    <Providers>
      <CameraPicker cameras={CAMERAS} currentId="drive" onPick={onPick} />
    </Providers>,
  );
  return onPick;
}

test('the button names the camera and what it does', () => {
  renderPicker();
  const button = screen.getByRole('button', { name: 'Dune. Choose a camera' });
  expect(button).toHaveTextContent('Dune');
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('a press opens the cameras, the current one marked', async () => {
  renderPicker();
  await userEvent.click(screen.getByRole('button', { name: 'Dune. Choose a camera' }));
  const sheet = screen.getByRole('dialog', { name: 'Cameras' });
  const tiles = within(sheet).getAllByRole('button', { name: /^(Gate|Dune|Back yard)$/ });
  expect(tiles.map((tile) => tile.textContent)).toEqual(['Gate', 'Dune', 'Back yard']);
  expect(tiles[1]).toHaveAttribute('aria-current', 'true');
  expect(tiles.filter((tile) => tile.hasAttribute('aria-current'))).toHaveLength(1);
});

test('another camera is picked and the sheet closes', async () => {
  const onPick = renderPicker();
  await userEvent.click(screen.getByRole('button', { name: 'Dune. Choose a camera' }));
  await userEvent.click(
    within(screen.getByRole('dialog', { name: 'Cameras' })).getByRole('button', {
      name: 'Back yard',
    }),
  );
  expect(onPick).toHaveBeenCalledWith('yard');
  expect(onPick).toHaveBeenCalledTimes(1);
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('the current camera only closes the sheet', async () => {
  const onPick = renderPicker();
  await userEvent.click(screen.getByRole('button', { name: 'Dune. Choose a camera' }));
  await userEvent.click(
    within(screen.getByRole('dialog', { name: 'Cameras' })).getByRole('button', {
      name: 'Dune',
    }),
  );
  expect(onPick).not.toHaveBeenCalled();
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('an offline camera is marked as the grid marks it', async () => {
  render(
    <Providers>
      <CameraPicker
        cameras={[...CAMERAS, { id: 'shed', name: 'Shed', status: 'unreachable' }]}
        currentId="drive"
        onPick={vi.fn()}
      />
    </Providers>,
  );
  await userEvent.click(screen.getByRole('button', { name: 'Dune. Choose a camera' }));
  const sheet = screen.getByRole('dialog', { name: 'Cameras' });
  const shed = within(sheet).getByRole('button', { name: 'Shed, offline' });
  expect(shed).toHaveAttribute('data-offline');
  expect(shed).toHaveTextContent('Offline');
  expect(within(sheet).getByRole('button', { name: 'Gate' })).not.toHaveAttribute('data-offline');
});

test('no switching while a panel is open: the button is disabled', () => {
  render(
    <Providers>
      <CameraPicker cameras={CAMERAS} currentId="drive" onPick={vi.fn()} disabled />
    </Providers>,
  );
  expect(screen.getByRole('button', { name: 'Dune. Choose a camera' })).toBeDisabled();
});

test('Escape closes the sheet and gives the focus back to the button', async () => {
  renderPicker();
  const button = screen.getByRole('button', { name: 'Dune. Choose a camera' });
  await userEvent.click(button);
  expect(screen.getByRole('dialog', { name: 'Cameras' })).toBeInTheDocument();
  await userEvent.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(button).toHaveFocus();
});
