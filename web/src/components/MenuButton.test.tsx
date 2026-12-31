import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { stubViewportWidth } from '../test/viewport';
import { MenuButton } from './MenuButton';

const OPTIONS = [
  { value: 'why', label: 'Why is this here?' },
  { value: 'mute', label: 'Mute this rule for 1 h' },
];

test('a click opens the menu of commands and a pick closes it and says which', async () => {
  const onChoose = vi.fn();
  render(<MenuButton label="More" menuLabel="Alert" options={OPTIONS} onChoose={onChoose} />);
  const button = screen.getByRole('button', { name: 'More' });
  expect(button).toHaveAttribute('aria-haspopup', 'menu');
  await userEvent.click(button);
  expect(button).toHaveAttribute('aria-expanded', 'true');
  const menu = screen.getByRole('menu', { name: 'Alert' });
  // Plain commands: none of them checked.
  expect(screen.getAllByRole('menuitem').map((item) => item.textContent)).toEqual([
    'Why is this here?',
    'Mute this rule for 1 h',
  ]);
  expect(menu).toHaveAttribute('data-side', 'below');
  await userEvent.click(screen.getByRole('menuitem', { name: 'Mute this rule for 1 h' }));
  expect(onChoose).toHaveBeenCalledWith('mute');
  expect(screen.queryByRole('menu')).toBeNull();
});

test('a press outside closes the menu and escape gives the focus back to the button', async () => {
  render(
    <>
      <MenuButton label="More" menuLabel="Alert" options={OPTIONS} onChoose={vi.fn()} />
      <p>Outside</p>
    </>,
  );
  const button = screen.getByRole('button', { name: 'More' });
  await userEvent.click(button);
  await userEvent.click(screen.getByText('Outside'));
  expect(screen.queryByRole('menu')).toBeNull();
  // From the keyboard the menu takes the focus; Escape shuts it and the button has it again.
  button.focus();
  await userEvent.keyboard('{Enter}');
  expect(screen.getByRole('menuitem', { name: 'Why is this here?' })).toHaveFocus();
  await userEvent.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).toBeNull();
  expect(button).toHaveFocus();
});

test('a menu of long values never runs past the window on the side it opens toward', async () => {
  render(
    <MenuButton
      label="Saved filters"
      menuLabel="Saved filters"
      words="Filters"
      value="none"
      options={[
        { value: 'none', label: 'None' },
        { value: 'long', label: 'Front gate and the whole dune after dark on weekdays' },
      ]}
      onChoose={vi.fn()}
    />,
  );
  const button = screen.getByRole('button', { name: 'Saved filters' });
  // A side panel's button, its right edge 200 px from the window's left: the menu opens leftward.
  vi.spyOn(button, 'getBoundingClientRect').mockReturnValue(new DOMRect(100, 100, 100, 32));
  await userEvent.click(button);
  expect(screen.getByRole('menu', { name: 'Saved filters' }).style.maxWidth).toBe(
    'min(20rem, 192px)',
  );
});

test('a sheet on a phone keeps the rows a popover draws: a lead before the label and a divider between groups', async () => {
  stubViewportWidth(390);
  try {
    render(
      <MenuButton
        label="More"
        menuLabel="Presets"
        sheet
        options={[
          { value: 'one', label: 'Gate', lead: '1' },
          { value: 'two', label: 'Yard', lead: '2' },
          { value: 'edit', label: 'Edit presets', divider: true },
        ]}
        onChoose={vi.fn()}
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'More' }));
    const sheet = screen.getByRole('dialog', { name: 'Presets' });
    const menu = within(sheet).getByRole('menu', { name: 'Presets' });
    expect(
      within(menu)
        .getAllByRole('menuitem')
        .map((item) => item.textContent),
    ).toEqual(['1Gate', '2Yard', 'Edit presets']);
    // The lead is not read as part of the name; the divider is one separator.
    expect(within(menu).getByRole('menuitem', { name: 'Gate' })).toBeInTheDocument();
    expect(within(menu).getAllByRole('separator')).toHaveLength(1);
  } finally {
    vi.unstubAllGlobals();
  }
});

test('a sheet of values checks the one in force and names its groups; a command among them is never checked', async () => {
  stubViewportWidth(390);
  try {
    const onChoose = vi.fn();
    render(
      <MenuButton
        label="Saved filters"
        menuLabel="Saved filters"
        sheet
        value="gate"
        words="Gate"
        options={[
          { value: 'none', label: 'None' },
          { value: 'gate', label: 'Gate', divider: true, groupLabel: 'Mine' },
          { value: 'new', label: 'New filter', divider: true, command: true },
        ]}
        onChoose={onChoose}
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Saved filters' }));
    const menu = within(screen.getByRole('dialog', { name: 'Saved filters' })).getByRole('menu');
    expect(
      within(menu)
        .getAllByRole('menuitemradio')
        .map((item) => [item.textContent, item.getAttribute('aria-checked')]),
    ).toEqual([
      ['None', 'false'],
      ['Gate', 'true'],
    ]);
    expect(within(menu).getByText('Mine')).toBeInTheDocument();
    expect(within(menu).getByRole('separator', { name: 'Mine' })).toBeInTheDocument();
    await userEvent.click(within(menu).getByRole('menuitem', { name: 'New filter' }));
    expect(onChoose).toHaveBeenCalledWith('new');
  } finally {
    vi.unstubAllGlobals();
  }
});
