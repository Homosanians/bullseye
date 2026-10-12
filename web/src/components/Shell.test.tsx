import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Cctv, File, LayoutGrid, Settings } from 'lucide-react';
import { expect, test } from 'vitest';
import { IconRail } from './IconRail';
import { Toast, ToastRow } from './Toast';
import { TopBar } from './TopBar';

const ITEMS = [
  { id: 'live', label: 'Live', icon: LayoutGrid, href: '#/live' },
  { id: 'devices', label: 'Devices', icon: Cctv, href: '#/devices' },
];
const FOOTER = [{ id: 'settings', label: 'Settings', icon: Settings, href: '#/settings' }];

test('rail: is a named navigation of icon links with names', () => {
  render(<IconRail items={ITEMS} footerItems={FOOTER} activeId="devices" />);

  const nav = screen.getByRole('navigation', { name: 'Main' });
  expect(
    within(nav)
      .getAllByRole('link')
      .map((link) => link.getAttribute('aria-label')),
  ).toEqual(['Live', 'Devices', 'Settings']);
  expect(screen.getByRole('link', { name: 'Live' })).toHaveAttribute('href', '#/live');
  expect(screen.getByRole('link', { name: 'Live' })).toHaveAttribute('title', 'Live');
});

test('rail: marks the active area and only that one', () => {
  render(<IconRail items={ITEMS} footerItems={FOOTER} activeId="devices" />);

  expect(screen.getByRole('link', { name: 'Devices' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('link', { name: 'Live' })).not.toHaveAttribute('aria-current');
  expect(screen.getByRole('link', { name: 'Settings' })).not.toHaveAttribute('aria-current');
});

test('rail: no area is marked when none is active', () => {
  render(<IconRail items={ITEMS} activeId={null} />);

  for (const link of screen.getAllByRole('link')) {
    expect(link).not.toHaveAttribute('aria-current');
  }
});

test('rail: keeps the settings group in a list of its own, after the main areas', () => {
  render(<IconRail items={ITEMS} footerItems={FOOTER} activeId="live" />);

  const lists = screen.getAllByRole('list');
  expect(lists).toHaveLength(2);
  expect(within(lists[1] as HTMLElement).getByRole('link', { name: 'Settings' })).toBeVisible();
});

test('rail: Tab walks the links in order', async () => {
  const user = userEvent.setup();
  render(<IconRail items={ITEMS} footerItems={FOOTER} activeId="live" />);

  await user.tab();
  expect(screen.getByRole('link', { name: 'Live' })).toHaveFocus();
  await user.tab();
  expect(screen.getByRole('link', { name: 'Devices' })).toHaveFocus();
  await user.tab();
  expect(screen.getByRole('link', { name: 'Settings' })).toHaveFocus();
});

test('top bar: is the page banner with the site and the signed-in user', () => {
  render(
    <TopBar siteName="Home" userName="Admin">
      <button>Theme</button>
    </TopBar>,
  );

  const bar = screen.getByRole('banner');
  expect(within(bar).getByText('Home')).toBeInTheDocument();
  expect(within(bar).getByText('Signed in as Admin')).toHaveClass('sr-only');
  expect(within(bar).getByRole('button', { name: 'Theme' })).toBeInTheDocument();
});

test('top bar: shows no avatar without a user', () => {
  render(<TopBar siteName="Home" />);

  expect(screen.queryByText(/Signed in/)).not.toBeInTheDocument();
});

test('toast: is a status message with a title and rows', () => {
  render(
    <Toast title="1 clip exported">
      <ToastRow icon={File} done>
        Yard_May-14.zip
      </ToastRow>
    </Toast>,
  );

  const toast = screen.getByRole('status');
  expect(toast).toHaveTextContent('1 clip exported');
  expect(toast).toHaveTextContent('Yard_May-14.zip');
  expect(within(toast).getByText('Done')).toHaveClass('sr-only');
});

test('toast: a row without the done mark, and no focusable content', () => {
  render(
    <Toast title="Exporting">
      <ToastRow>Yard_May-14.zip</ToastRow>
    </Toast>,
  );

  expect(screen.queryByText('Done')).not.toBeInTheDocument();
  expect(screen.getByRole('status').querySelector('button, a, input')).toBeNull();
});
