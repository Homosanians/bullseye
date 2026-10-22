import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Cctv, History, LayoutGrid, ScanSearch, Settings, Workflow } from 'lucide-react';
import { expect, test } from 'vitest';
import { BottomNav } from './BottomNav';
import type { RailItem } from './IconRail';

const LIVE: RailItem = { id: 'live', label: 'Live', icon: LayoutGrid, href: '#/live' };
const RULES: RailItem = { id: 'rules', label: 'Rules', icon: Workflow, href: '#/rules' };
const SETTINGS: RailItem = {
  id: 'settings',
  label: 'Settings',
  icon: Settings,
  href: '#/settings',
};
const BAR: RailItem[] = [
  LIVE,
  { id: 'timeline', label: 'Recordings', icon: History, href: '#/timeline' },
  { id: 'search', label: 'Search', icon: ScanSearch, href: '#/search' },
  { id: 'devices', label: 'Devices', icon: Cctv, href: '#/devices' },
];
const MORE: RailItem[] = [RULES, SETTINGS];

function renderNav(props: Partial<Parameters<typeof BottomNav>[0]> = {}) {
  return render(
    <BottomNav
      items={BAR}
      moreItems={MORE}
      activeId="live"
      more={<button type="button">Sign out</button>}
      {...props}
    />,
  );
}

test('bottom bar: is the main navigation, four areas and More, each with its name', () => {
  renderNav();

  const nav = screen.getByRole('navigation', { name: 'Main' });
  expect(
    within(nav)
      .getAllByRole('link')
      .map((link) => link.getAttribute('aria-label')),
  ).toEqual(['Live', 'Recordings', 'Search', 'Devices']);
  expect(within(nav).getByRole('button', { name: 'More' })).toBeInTheDocument();
  // The names are under the icons, drawn: the labels of the bar are visible text.
  expect(within(nav).getByText('Recordings')).toBeInTheDocument();
});

test('bottom bar: marks the active area and only that one', () => {
  renderNav({ activeId: 'devices' });

  expect(screen.getByRole('link', { name: 'Devices' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('link', { name: 'Live' })).not.toHaveAttribute('aria-current');
  expect(screen.getByRole('button', { name: 'More' })).not.toHaveAttribute('data-active');
});

test('bottom bar: More is the active place while the area is one that More holds', () => {
  renderNav({ activeId: 'settings' });

  expect(screen.getByRole('button', { name: 'More' })).toHaveAttribute('data-active');
  for (const link of screen.getAllByRole('link')) {
    expect(link).not.toHaveAttribute('aria-current');
  }
});

test('bottom bar: More opens a sheet with the other areas and the account part', async () => {
  const user = userEvent.setup();
  renderNav({ activeId: 'settings' });

  await user.click(screen.getByRole('button', { name: 'More' }));

  const sheet = screen.getByRole('dialog', { name: 'More' });
  expect(
    within(sheet)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual(['Rules', 'Settings']);
  expect(within(sheet).getByRole('link', { name: 'Settings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  expect(within(sheet).getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
});

test('bottom bar: choosing an area in More closes the sheet, and Escape closes it too', async () => {
  const user = userEvent.setup();
  renderNav();

  await user.click(screen.getByRole('button', { name: 'More' }));
  await user.click(within(screen.getByRole('dialog')).getByRole('link', { name: 'Rules' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'More' }));
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'More' })).toHaveFocus();
});

test('bottom bar: an alert count is drawn over the icon and said in the name', () => {
  renderNav({ items: [{ ...LIVE, badge: 3 }, ...BAR.slice(1)] });

  expect(screen.getByRole('link', { name: 'Live, 3 alerts' })).toBeInTheDocument();
  expect(screen.getByTestId('nav-badge')).toHaveTextContent('3');
  // Nothing is drawn for the areas without a count.
  expect(screen.getAllByTestId('nav-badge')).toHaveLength(1);
});

test('bottom bar: a count on an area in More shows on More itself and on its entry', async () => {
  const user = userEvent.setup();
  renderNav({ moreItems: [{ ...RULES, badge: 120 }, SETTINGS] });

  expect(screen.getByRole('button', { name: 'More, 120 alerts' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'More, 120 alerts' }));
  expect(
    within(screen.getByRole('dialog'))
      .getAllByTestId('nav-badge')
      .map((badge) => badge.textContent),
  ).toEqual(['99+']);
});
