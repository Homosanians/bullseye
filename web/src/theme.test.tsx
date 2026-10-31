import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ThemeToggle } from './components/ThemeToggle';
import { applyThemeChoice, readThemeChoice, watchThemeColor } from './theme';

afterEach(() => {
  applyThemeChoice('system');
  vi.restoreAllMocks();
});

test('a choice is set on the root element and remembered; system removes both', () => {
  applyThemeChoice('dark');
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(readThemeChoice()).toBe('dark');

  applyThemeChoice('system');
  expect(document.documentElement).not.toHaveAttribute('data-theme');
  expect(readThemeChoice()).toBe('system');
});

test('storage that refuses reads as system and does not stop the theme from applying', () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  expect(readThemeChoice()).toBe('system');
  applyThemeChoice('light');
  expect(document.documentElement).toHaveAttribute('data-theme', 'light');
});

test('the top bar toggle is a pressed-state button that flips the theme', async () => {
  const user = userEvent.setup();
  applyThemeChoice('light');
  render(<ThemeToggle />);
  const toggle = screen.getByRole('button', { name: 'Dark theme' });
  expect(toggle).toHaveAttribute('aria-pressed', 'false');

  await user.click(toggle);
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(toggle).toHaveAttribute('aria-pressed', 'true');
  await user.click(toggle);
  expect(document.documentElement).toHaveAttribute('data-theme', 'light');
});

test('the status bar takes the top bar colour of the theme chosen now', () => {
  const meta = document.createElement('meta');
  meta.name = 'theme-color';
  document.head.append(meta);
  const style = document.createElement('style');
  style.textContent =
    ":root { --color-surface-bar: #f3f5f8; } :root[data-theme='dark'] { --color-surface-bar: #1c1e21; }";
  document.head.append(style);

  watchThemeColor();
  expect(meta.content).toBe('#f3f5f8');
  applyThemeChoice('dark', false);
  expect(meta.content).toBe('#1c1e21');
  applyThemeChoice('light', false);
  expect(meta.content).toBe('#f3f5f8');

  meta.remove();
  style.remove();
});
