import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Archive, HardDrive, Settings } from 'lucide-react';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { Button } from './Button';
import { ConfirmAction } from './ConfirmDialog';
import { SettingGroup, SettingRow, SettingSubheading } from './SettingRow';
import { SettingsLayout, SettingsMenu } from './SettingsLayout';
import { KeyValueList, SidePanel } from './SidePanel';
import { TabPanel, Tabs } from './Tabs';
import { UsageBar } from './UsageBar';

const MENU = [
  [
    { id: 'general', label: 'General', icon: Settings, href: '#/settings/general' },
    { id: 'storage', label: 'Storage & Retention', icon: HardDrive, href: '#/settings/storage' },
  ],
  [{ id: 'system', label: 'System', icon: Archive, href: '#/settings/system' }],
];

test('the settings menu is a named navigation of links, the current one marked', () => {
  render(
    <SettingsMenu
      label="Settings"
      groups={MENU}
      activeId="storage"
      footer={<span>Bullseye 0.1</span>}
    />,
  );
  const nav = screen.getByRole('navigation', { name: 'Settings' });
  expect(within(nav).getAllByRole('list')).toHaveLength(2);
  expect(within(nav).getByRole('link', { name: 'Storage & Retention' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  expect(within(nav).getByRole('link', { name: 'General' })).not.toHaveAttribute('aria-current');
  expect(within(nav).getByText('Bullseye 0.1')).toBeInTheDocument();
});

test('the layout shows the title, the tabs and a back link to the menu for the phone', () => {
  render(
    <SettingsLayout
      menu={<SettingsMenu label="Settings" groups={MENU} activeId="general" />}
      title="General"
      phoneView="content"
      backHref="#/settings"
    >
      <p>Rows</p>
    </SettingsLayout>,
  );
  expect(screen.getByRole('heading', { name: 'General' })).toBeInTheDocument();
  // Shown at phone width only (CSS); the link is in the page either way.
  expect(screen.getByText('All settings').closest('a')).toHaveAttribute('href', '#/settings');
});

test('a setting row labels its control and describes it with its note, its hidden description and its error', () => {
  const { rerender } = render(
    <SettingRow label="Total days" info="How long it is kept." description="Default value.">
      {(ids) => <input id={ids.controlId} aria-describedby={ids.describedBy} />}
    </SettingRow>,
  );
  const input = screen.getByRole('textbox', { name: 'Total days' });
  expect(input).toHaveAccessibleDescription('Default value.');
  // A description only is read out, not shown.
  expect(screen.getByText('Default value.').parentElement).toHaveClass('sr-only');

  rerender(
    <SettingRow
      label="Total days"
      info="How long it is kept."
      description="Set here."
      note={<button type="button">Reset to default (30 days)</button>}
      error="Too small."
      path="retention.total_days"
    >
      {(ids) => (
        <input id={ids.controlId} aria-describedby={ids.describedBy} aria-invalid={ids.invalid} />
      )}
    </SettingRow>,
  );
  expect(input).toHaveAccessibleDescription('Too small. Set here. Reset to default (30 days)');
  expect(input).toHaveAttribute('aria-invalid', 'true');
  expect(input.closest('[data-setting-path]')).toHaveAttribute(
    'data-setting-path',
    'retention.total_days',
  );
  expect(screen.getByRole('button', { name: 'More about Total days' })).toBeInTheDocument();
});

test('a group row names a group control with its label', () => {
  render(
    <SettingRow label="Slow disk" labelFor="group">
      {(ids) => <div role="radiogroup" aria-labelledby={ids.labelId} />}
    </SettingRow>,
  );
  expect(screen.getByRole('radiogroup', { name: 'Slow disk' })).toBeInTheDocument();
});

test('a setting group is a region named by its heading; a sub-heading is a heading', () => {
  render(
    <SettingGroup title="Retention" action={<Button variant="link">Manage</Button>}>
      <SettingSubheading>Advanced</SettingSubheading>
    </SettingGroup>,
  );
  expect(screen.getByRole('region', { name: 'Retention' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Advanced' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Manage' })).toBeInTheDocument();
});

test("a setting group's title carries its (i), then what follows the title, on its line", () => {
  render(
    <SettingGroup
      title="Event types"
      info="What the columns mean."
      titleAfter={<button type="button">Reset</button>}
    >
      <p>Rows</p>
    </SettingGroup>,
  );
  const heading = screen.getByRole('heading', { name: 'Event types' });
  const tip = screen.getByRole('button', { name: 'More about Event types' });
  const reset = screen.getByRole('button', { name: 'Reset' });
  expect(heading.parentElement).toContainElement(reset);
  // The heading, its (i), then the title's own marks: in that order.
  expect(heading.compareDocumentPosition(tip) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(tip.compareDocumentPosition(reset) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

test('capsule tabs: one tab stop, arrows, Home and End select and focus, panels are labelled', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [tab, setTab] = useState<'a' | 'b' | 'c'>('a');
    return (
      <>
        <Tabs
          label="Sections"
          idBase="t"
          tabs={[
            { value: 'a', label: 'Updates' },
            { value: 'b', label: 'Backups' },
            { value: 'c', label: 'Storage' },
          ]}
          value={tab}
          onChange={setTab}
        />
        <TabPanel idBase="t" value={tab}>
          Panel {tab}
        </TabPanel>
      </>
    );
  }
  render(<Harness />);

  const updates = screen.getByRole('tab', { name: 'Updates' });
  expect(updates).toHaveAttribute('aria-selected', 'true');
  expect(screen.getByRole('tab', { name: 'Backups' })).toHaveAttribute('tabindex', '-1');
  expect(screen.getByRole('tabpanel', { name: 'Updates' })).toHaveTextContent('Panel a');

  await user.tab();
  expect(updates).toHaveFocus();
  await user.keyboard('{ArrowRight}');
  expect(screen.getByRole('tab', { name: 'Backups' })).toHaveFocus();
  expect(screen.getByRole('tabpanel', { name: 'Backups' })).toBeInTheDocument();
  await user.keyboard('{End}');
  expect(screen.getByRole('tab', { name: 'Storage' })).toHaveAttribute('aria-selected', 'true');
  await user.keyboard('{ArrowRight}');
  expect(updates).toHaveFocus();
  await user.keyboard('{ArrowLeft}{Home}');
  expect(updates).toHaveAttribute('aria-selected', 'true');
});

test('icon tabs are named by their labels', () => {
  render(
    <Tabs
      label="Views"
      idBase="i"
      variant="icons"
      tabs={[
        { value: 'o', label: 'Overview', icon: Settings },
        { value: 's', label: 'Settings', icon: HardDrive },
      ]}
      value="o"
      onChange={vi.fn()}
    />,
  );
  expect(screen.getByRole('tab', { name: 'Overview' })).toHaveAttribute('aria-selected', 'true');
});

test('the usage bar is one stop named with the breakdown; the popover shows on hover and focus', async () => {
  const user = userEvent.setup();
  render(
    <UsageBar
      label="Recordings volume"
      format={(value) => `${value} GB`}
      segments={[
        { key: 'rec', label: 'Recordings', value: 30, color: 'red' },
        { key: 'free', label: 'Free', value: 60, color: 'grey' },
        { key: 'beyond', label: 'Kept free', value: 10, color: 'white', hatched: true },
      ]}
      marker={{ value: 90, label: 'Space limit' }}
    />,
  );
  const bar = screen.getByRole('button', {
    name: 'Recordings volume: Recordings 30 GB, Free 60 GB, Kept free 10 GB, Space limit 90 GB',
  });
  // The popover is made only while open, at the page's top level.
  const popover = () => document.getElementById(bar.getAttribute('aria-controls') ?? '');
  expect(popover()).toBeNull();

  await user.tab();
  expect(bar).toHaveFocus();
  expect(popover()).toHaveTextContent('Recordings30 GB');
  expect(popover()).toHaveAttribute('data-popover');
  await user.keyboard('{Escape}');
  expect(popover()).toBeNull();
  await user.hover(bar);
  expect(popover()).not.toBeNull();
  expect(screen.getByText('Space limit: 90 GB')).toBeInTheDocument();
});

test('the modal side panel traps the focus, closes on Escape, and gives the focus back', async () => {
  const user = userEvent.setup();
  function Harness() {
    const [open, setOpen] = useState(false);
    const [tab, setTab] = useState<'overview' | 'settings'>('overview');
    return (
      <>
        <button
          type="button"
          onClick={() => {
            setOpen(true);
          }}
        >
          Gate
        </button>
        {open && (
          <SidePanel
            title="Gate"
            mode="modal"
            onClose={() => {
              setOpen(false);
            }}
            tabs={[
              { value: 'overview', label: 'Overview', icon: Settings },
              { value: 'settings', label: 'Settings', icon: HardDrive },
            ]}
            tab={tab}
            onTabChange={setTab}
          >
            {tab === 'overview' ? (
              <KeyValueList items={[{ key: 'model', label: 'Model', value: 'Bullet 4K' }]} />
            ) : (
              <button type="button">Reset</button>
            )}
          </SidePanel>
        )}
      </>
    );
  }
  render(<Harness />);
  const opener = screen.getByRole('button', { name: 'Gate' });
  await user.click(opener);

  const dialog = screen.getByRole('dialog', { name: 'Gate' });
  expect(within(dialog).getByRole('heading', { name: 'Gate' })).toHaveFocus();
  expect(opener.closest('[inert]')).not.toBeNull();
  expect(within(dialog).getByRole('term')).toHaveTextContent('Model');
  expect(within(dialog).getByRole('definition')).toHaveTextContent('Bullet 4K');
  expect(within(dialog).getByRole('tabpanel', { name: 'Overview' })).toBeInTheDocument();

  await user.tab();
  expect(within(dialog).getByRole('button', { name: 'Close' })).toHaveFocus();
  await user.tab();
  expect(within(dialog).getByRole('tab', { name: 'Overview' })).toHaveFocus();
  await user.keyboard('{ArrowRight}');
  expect(within(dialog).getByRole('tabpanel', { name: 'Settings' })).toHaveTextContent('Reset');

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(opener).toHaveFocus();
});

test('a press beside the modal side panel closes it', async () => {
  const user = userEvent.setup();
  const onClose = vi.fn();
  render(
    <SidePanel title="Gate" mode="modal" onClose={onClose}>
      <p>Content</p>
    </SidePanel>,
  );
  await user.pointer({ keys: '[MouseLeft]', target: screen.getByTestId('side-panel-layer') });
  expect(onClose).toHaveBeenCalled();
});

test('a confirm action asks first; Cancel has the focus and Escape closes only the dialog over a panel', async () => {
  const user = userEvent.setup();
  const onConfirm = vi.fn(() => Promise.resolve());
  const onClose = vi.fn();
  render(
    <SidePanel title="Gate" onClose={onClose}>
      <ConfirmAction label="Remove camera" destructive confirmLabel="Remove" onConfirm={onConfirm}>
        The footage stays until retention removes it.
      </ConfirmAction>
    </SidePanel>,
  );
  const link = screen.getByRole('button', { name: 'Remove camera' });
  await user.click(link);
  const dialog = screen.getByRole('dialog', { name: 'Remove camera' });
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog', { name: 'Remove camera' })).not.toBeInTheDocument();
  expect(onClose).not.toHaveBeenCalled();
  expect(onConfirm).not.toHaveBeenCalled();
  expect(link).toHaveFocus();

  await user.click(link);
  await user.click(screen.getByRole('button', { name: 'Remove' }));
  expect(onConfirm).toHaveBeenCalledOnce();
});

test('the docked side panel is a named region beside a usable page; Escape inside it closes it', async () => {
  const user = userEvent.setup();
  const onClose = vi.fn();
  render(
    <>
      <button type="button">Row</button>
      <SidePanel title="Gate" onClose={onClose}>
        <button type="button">Inside</button>
      </SidePanel>
    </>,
  );
  const panel = screen.getByRole('complementary', { name: 'Gate' });
  expect(within(panel).getByRole('heading', { name: 'Gate' })).toHaveFocus();
  expect(screen.getByRole('button', { name: 'Row' }).closest('[inert]')).toBeNull();
  expect(screen.queryByTestId('side-panel-layer')).not.toBeInTheDocument();

  // Outside the panel, Escape is not the panel's.
  screen.getByRole('button', { name: 'Row' }).focus();
  await user.keyboard('{Escape}');
  expect(onClose).not.toHaveBeenCalled();

  await user.click(within(panel).getByRole('button', { name: 'Inside' }));
  await user.keyboard('{Escape}');
  expect(onClose).toHaveBeenCalledOnce();
});

test('a dirty side panel asks before closing; Cancel keeps it open', async () => {
  const user = userEvent.setup();
  const onClose = vi.fn();
  render(
    <SidePanel title="Gate" dirty onClose={onClose}>
      <p>Edits</p>
    </SidePanel>,
  );

  await user.click(screen.getByRole('button', { name: 'Close' }));
  const dialog = screen.getByRole('dialog', { name: 'Discard changes to Gate?' });
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(onClose).not.toHaveBeenCalled();

  await user.click(screen.getByRole('button', { name: 'Close' }));
  await user.click(screen.getByRole('button', { name: 'Discard changes' }));
  expect(onClose).toHaveBeenCalledOnce();
});
