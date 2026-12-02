import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Cctv, LayoutGrid, Settings } from 'lucide-react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { IconRail } from './IconRail';
import { TopBar } from './TopBar';
import { cssClass } from '../test/cssClass';
import topBarStyles from './TopBar.module.css';
import { TopBarSlot, TopBarSlotsProvider, useTopBarSlotTargets } from './TopBarSlots';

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

test('top bar: the account is its far right end, after the screen’s end slot', () => {
  function Screen() {
    return (
      <TopBarSlot at="end">
        <button type="button">View options</button>
        <button type="button">Full screen</button>
      </TopBarSlot>
    );
  }
  function Bar() {
    const slots = useTopBarSlotTargets();
    return (
      <>
        <TopBar
          siteName="Home"
          account={<button type="button">Signed in as Admin</button>}
          {...slots}
        >
          <button type="button">Theme</button>
        </TopBar>
        <Screen />
      </>
    );
  }
  render(
    <TopBarSlotsProvider>
      <Bar />
    </TopBarSlotsProvider>,
  );

  const names = within(screen.getByRole('banner'))
    .getAllByRole('button')
    .map((button) => button.textContent);
  expect(names).toEqual(['Theme', 'View options', 'Full screen', 'Signed in as Admin']);
});

test('top bar: the built-in avatar is last too, after the end slot', () => {
  function Bar() {
    const slots = useTopBarSlotTargets();
    return (
      <>
        <TopBar siteName="Home" userName="Admin" {...slots} />
        <TopBarSlot at="end">
          <button type="button">Full screen</button>
        </TopBarSlot>
      </>
    );
  }
  render(
    <TopBarSlotsProvider>
      <Bar />
    </TopBarSlotsProvider>,
  );

  const bar = screen.getByRole('banner');
  const fullScreen = within(bar).getByRole('button', { name: 'Full screen' });
  const avatar = within(bar).getByText('Signed in as Admin');
  expect(
    fullScreen.compareDocumentPosition(avatar) & Node.DOCUMENT_POSITION_FOLLOWING,
  ).toBeTruthy();
});

test('top bar: shows no avatar without a user', () => {
  render(<TopBar siteName="Home" />);

  expect(screen.queryByText(/Signed in/)).not.toBeInTheDocument();
});

function SlotsShell({ screen: content }: { screen: ReactNode }) {
  const slots = useTopBarSlotTargets();
  return (
    <>
      <TopBar siteName="Home" {...slots}>
        <span>health</span>
      </TopBar>
      <main>
        <h1 className="sr-only">Live</h1>
        {content}
      </main>
    </>
  );
}

test('a screen can fill the top bars start and end slots and they empty when it unmounts', () => {
  function Screen() {
    return (
      <>
        <TopBarSlot at="start">
          <button type="button">All cameras</button>
        </TopBarSlot>
        <TopBarSlot at="end">
          <button type="button">View options</button>
        </TopBarSlot>
      </>
    );
  }
  const { rerender } = render(
    <TopBarSlotsProvider>
      <SlotsShell screen={<Screen />} />
    </TopBarSlotsProvider>,
  );

  const bar = screen.getByRole('banner');
  expect(within(bar).getByRole('button', { name: 'All cameras' })).toBeInTheDocument();
  expect(within(bar).getByRole('button', { name: 'View options' })).toBeInTheDocument();
  // The start slot is after the site name; the end slot is after the bar's own children.
  const text = bar.textContent;
  expect(text.indexOf('Home')).toBeLessThan(text.indexOf('All cameras'));
  expect(text.indexOf('health')).toBeLessThan(text.indexOf('View options'));

  rerender(
    <TopBarSlotsProvider>
      <SlotsShell screen={null} />
    </TopBarSlotsProvider>,
  );

  expect(within(bar).queryByRole('button', { name: 'All cameras' })).not.toBeInTheDocument();
  expect(within(bar).queryByRole('button', { name: 'View options' })).not.toBeInTheDocument();
  for (const slot of bar.querySelectorAll('[class*="Slot"]')) expect(slot).toBeEmptyDOMElement();
});

test('on a phone a start slot with replace title takes the titles place and the h1 stays for screen readers', () => {
  function Screen({ replace }: { replace: boolean }) {
    return (
      <TopBarSlot at="start" replaceTitle={replace}>
        <button type="button">All cameras</button>
      </TopBarSlot>
    );
  }
  const { rerender } = render(
    <TopBarSlotsProvider>
      <SlotsShell screen={<Screen replace />} />
    </TopBarSlotsProvider>,
  );

  // The bar is marked, and its style sheet hides the site cell under 600 px.
  expect(screen.getByRole('banner')).toHaveClass(cssClass(topBarStyles, 'replaceTitle'));
  expect(screen.getByRole('heading', { level: 1, name: 'Live' })).toHaveClass('sr-only');

  rerender(
    <TopBarSlotsProvider>
      <SlotsShell screen={<Screen replace={false} />} />
    </TopBarSlotsProvider>,
  );

  expect(screen.getByRole('banner')).not.toHaveClass(cssClass(topBarStyles, 'replaceTitle'));
});
