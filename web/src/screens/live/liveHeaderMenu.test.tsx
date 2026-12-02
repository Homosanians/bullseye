import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Maximize, SlidersHorizontal } from 'lucide-react';
import { expect, test, vi } from 'vitest';
import { LiveHeaderMenu, type LiveHeaderMenuItem } from './LiveHeaderMenu';
import { cssClass } from '../../test/cssClass';
import styles from './LiveHeaderMenu.module.css';

function items(overrides: Partial<Record<string, Partial<LiveHeaderMenuItem>>> = {}) {
  const list: LiveHeaderMenuItem[] = [
    { id: 'options', label: 'View options', icon: SlidersHorizontal, onSelect: vi.fn() },
    { id: 'fullscreen', label: 'Full screen', icon: Maximize, onSelect: vi.fn() },
  ];
  return list.map((item) => ({ ...item, ...overrides[item.id] }));
}

test('the menu lists its items as rows in a sheet and runs one on tap', async () => {
  const user = userEvent.setup();
  const list = items();
  render(<LiveHeaderMenu items={list} />);
  const button = screen.getByRole('button', { name: 'More Live options' });
  expect(button).toHaveAttribute('aria-expanded', 'false');

  await user.click(button);
  const sheet = screen.getByRole('dialog', { name: 'More Live options' });
  const rows = within(sheet).getAllByRole('listitem');
  expect(rows.map((row) => row.textContent)).toEqual(['View options', 'Full screen']);

  await user.click(within(sheet).getByRole('button', { name: 'Full screen' }));
  expect(list[1]?.onSelect).toHaveBeenCalledTimes(1);
  expect(list[0]?.onSelect).not.toHaveBeenCalled();
  // The sheet has gone, and the focus is on the button, before the item ran.
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(button).toHaveFocus();
});

test('escape closes it and the focus goes back to the button', async () => {
  const user = userEvent.setup();
  render(<LiveHeaderMenu items={items()} />);
  const button = screen.getByRole('button', { name: 'More Live options' });
  await user.click(button);
  expect(screen.getByRole('dialog', { name: 'More Live options' })).toBeInTheDocument();

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(button).toHaveFocus();

  // A tap on the scrim does the same.
  await user.click(button);
  await user.pointer({ keys: '[MouseLeft]', target: screen.getByTestId('sheet-scrim') });
  expect(screen.queryByRole('dialog')).toBeNull();
  await waitFor(() => {
    expect(button).toHaveFocus();
  });
});

test('a disabled item says why and does nothing', async () => {
  const user = userEvent.setup();
  const list = items({ fullscreen: { disabled: 'This browser cannot show full screen.' } });
  render(<LiveHeaderMenu items={list} />);
  await user.click(screen.getByRole('button', { name: 'More Live options' }));
  const sheet = screen.getByRole('dialog', { name: 'More Live options' });
  const row = within(sheet).getByRole('button', { name: /^Full screen/ });
  expect(row).toHaveAttribute('aria-disabled', 'true');
  expect(row).toHaveAccessibleDescription('This browser cannot show full screen.');

  await user.click(row);
  expect(list[1]?.onSelect).not.toHaveBeenCalled();
  // The sheet stays: nothing ran.
  expect(screen.getByRole('dialog', { name: 'More Live options' })).toBeInTheDocument();
});

test('the button and every row are at least 44 pixels', async () => {
  const user = userEvent.setup();
  render(<LiveHeaderMenu items={items()} />);
  const button = screen.getByRole('button', { name: 'More Live options' });
  expect(button).toHaveClass(cssClass(styles, 'button'));
  await user.click(button);
  for (const row of within(screen.getByRole('dialog')).getAllByRole('button', {
    name: /View options|Full screen/,
  })) {
    expect(row).toHaveClass(cssClass(styles, 'row'));
  }
  // jsdom lays nothing out: the style sheet gives both the touch size (48 px).
  const css = readFileSync(join(__dirname, 'LiveHeaderMenu.module.css'), 'utf8');
  expect(css).toMatch(
    /\.button \{[^}]*width: var\(--size-touch\);[^}]*height: var\(--size-touch\);/,
  );
  expect(css).toMatch(/\.row \{[^}]*min-height: var\(--size-touch\);/);
  const tokens = readFileSync(join(__dirname, '..', '..', 'styles', 'tokens.css'), 'utf8');
  const touch = /--size-touch:\s*(\d+)px/.exec(tokens)?.[1];
  expect(Number(touch)).toBeGreaterThanOrEqual(44);
});
