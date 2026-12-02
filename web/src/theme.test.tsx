import { act, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { ThemeToggle } from './components/ThemeToggle';
import {
  applyThemeChoice,
  chooseTheme,
  followAccountTheme,
  readThemeChoice,
  useThemeSaveFailure,
  watchThemeColor,
} from './theme';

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

/** The theme button's icon: the lucide glyph it draws. */
function glyphOf(button: HTMLElement): string | undefined {
  const svg = button.querySelector('svg');
  return [...(svg?.classList ?? [])].find((name) => name.startsWith('lucide-'));
}

test('the top bar theme button opens System, Light and Dark, the current one checked', async () => {
  const user = userEvent.setup();
  applyThemeChoice('light');
  render(<ThemeToggle />);
  const button = screen.getByRole('button', { name: 'Theme: Light' });
  expect(button).toHaveAttribute('aria-haspopup', 'menu');
  expect(glyphOf(button)).toBe('lucide-sun');

  await user.click(button);
  const menu = screen.getByRole('menu', { name: 'Theme' });
  const items = within(menu).getAllByRole('menuitemradio');
  expect(items.map((item) => item.textContent)).toEqual(['System', 'Light', 'Dark']);
  expect(within(menu).getByRole('menuitemradio', { name: 'Light' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  expect(within(menu).getByRole('menuitemradio', { name: 'System' })).toHaveAttribute(
    'aria-checked',
    'false',
  );

  await user.click(within(menu).getByRole('menuitemradio', { name: 'Dark' }));
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Theme: Dark' })).toBe(button);
  expect(glyphOf(button)).toBe('lucide-moon');
});

test('System can be chosen from the top bar, not only from Settings: one press never drops it', async () => {
  const user = userEvent.setup();
  applyThemeChoice('dark');
  render(<ThemeToggle />);

  await user.click(screen.getByRole('button', { name: 'Theme: Dark' }));
  await user.click(screen.getByRole('menuitemradio', { name: 'System' }));
  expect(document.documentElement).not.toHaveAttribute('data-theme');
  expect(readThemeChoice()).toBe('system');
  const button = screen.getByRole('button', { name: 'Theme: System' });
  expect(glyphOf(button)).toBe('lucide-monitor');
});

test('the theme menu works from the keyboard: the focus starts on the choice, Escape gives it back', async () => {
  const user = userEvent.setup();
  applyThemeChoice('light');
  render(<ThemeToggle />);
  const button = screen.getByRole('button', { name: 'Theme: Light' });

  await user.tab();
  expect(button).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(screen.getByRole('menuitemradio', { name: 'Light' })).toHaveFocus();
  await user.keyboard('{ArrowDown}{Enter}');
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
  expect(button).toHaveFocus();

  await user.keyboard('{Enter}');
  expect(screen.getByRole('menuitemradio', { name: 'Dark' })).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(button).toHaveFocus();
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');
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

// ---------- The account's theme (PR 569 re-review) ----------

test("the next person never sees the last one's theme while their account is read, or after it fails", async () => {
  const stopFirst = followAccountTheme(
    { read: () => Promise.resolve({ theme: 'dark' }), save: () => Promise.resolve() },
    { id: 'usera', theme: 'dark' },
  );
  expect(document.documentElement.getAttribute('data-theme')).toBe('dark');
  stopFirst();

  // No theme in the session and no copy here: System at once, not the dark left on screen.
  const pending = followAccountTheme(
    { read: () => new Promise(() => undefined), save: () => Promise.resolve() },
    { id: 'userb', theme: null },
  );
  expect(document.documentElement.getAttribute('data-theme')).toBeNull();
  pending();

  applyThemeChoice('dark', false);
  const failing = followAccountTheme(
    { read: () => Promise.reject(new Error('down')), save: () => Promise.resolve() },
    { id: 'userc', theme: null },
  );
  await Promise.resolve();
  expect(document.documentElement.getAttribute('data-theme')).toBeNull();
  failing();
});

test("signing out clears a not-saved mark, so the next person's Theme control is not marked", async () => {
  const stop = followAccountTheme(
    {
      read: () => Promise.resolve({ theme: 'light' }),
      save: () => Promise.reject(new Error('no')),
    },
    { id: 'usera', theme: 'light' },
  );
  const { result } = renderHook(() => useThemeSaveFailure());
  act(() => {
    chooseTheme('dark');
  });
  await waitFor(
    () => {
      expect(result.current).not.toBeNull();
    },
    { timeout: 4000 },
  );

  act(() => {
    stop();
  });

  expect(result.current).toBeNull();
});
