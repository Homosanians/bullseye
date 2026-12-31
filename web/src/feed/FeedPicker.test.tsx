import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import type { SavedFilter } from '../api/types';
import { CORE_GROUPS } from '../filters/filterGroups';
import { filterLists } from '../filters/useFilters';
import type { FeedChoice } from './feedChoice';
import { FeedPicker } from './FeedPicker';

/*
 * The feed's picker, on a phone and in a panel alike (the outlined pill row looked old-fashioned): All |
 * Detections in a segmented control, the saved filters behind one menu button that names the
 * chosen one. The choice is still one value (`feedChoice`): a segment or a filter, never both.
 */

function filter(id: string, extra: Partial<SavedFilter> = {}): SavedFilter {
  return {
    id,
    name: id,
    visibility: 'private',
    builtIn: null,
    ownerUserId: 'me',
    createdBy: 'me',
    conditions: { version: 1, all: [] },
    revision: 1,
    created: '',
    updated: '',
    hiddenCameras: 0,
    ...extra,
  };
}

const SYSTEM = [
  filter('all', {
    name: 'All events',
    builtIn: 'all_events',
    visibility: 'public',
    group: 'system',
  }),
  filter('det', {
    name: 'Detections',
    builtIn: 'detections',
    visibility: 'public',
    group: 'system',
  }),
];
const LONG = 'Front gate and the whole dune after dark on weekdays';
const SAVED = [
  filter('dune', { name: 'Dune', group: 'mine' }),
  filter('long', { name: LONG, group: 'mine' }),
  filter('loitering', {
    name: 'Loitering',
    visibility: 'public',
    ownerUserId: null,
    group: 'shared',
  }),
];

const listsOf = (saved: SavedFilter[]) =>
  filterLists({
    loaded: true,
    failed: false,
    filters: [...SYSTEM, ...saved],
    others: [],
    places: [],
  });

function renderPicker(choice: FeedChoice, saved: SavedFilter[] = SAVED) {
  const onChoose = vi.fn();
  const user = userEvent.setup();
  render(<FeedPicker choice={choice} onChoose={onChoose} lists={listsOf(saved)} />);
  return { onChoose, user };
}

const segments = () => screen.getByRole('radiogroup', { name: 'Show' });
const filtersButton = () => screen.getByRole('button', { name: /^Saved filter/ });

test('All and Detections are two segments, the chosen one checked, and a tap chooses', async () => {
  const { onChoose, user } = renderPicker('detections');
  const radios = within(segments()).getAllByRole('radio');
  expect(radios.map((radio) => radio.closest('label')?.textContent)).toEqual(['All', 'Detections']);
  expect(within(segments()).getByRole('radio', { name: 'Detections' })).toBeChecked();
  // No outlined pills any more.
  expect(screen.queryAllByRole('button', { pressed: true })).toHaveLength(0);
  expect(screen.queryAllByRole('button', { pressed: false })).toHaveLength(0);
  await user.click(within(segments()).getByRole('radio', { name: 'All' }));
  expect(onChoose).toHaveBeenCalledWith('all');
});

test('with no saved filter chosen the button reads Filters, quiet, and None is checked', async () => {
  const { user } = renderPicker('all');
  const button = filtersButton();
  expect(button).toHaveTextContent(/^Filters$/);
  expect(button).toHaveAccessibleName('Saved filters');
  expect(button).not.toHaveAttribute('data-chosen');
  await user.click(button);
  const menu = screen.getByRole('menu', { name: 'Saved filters' });
  expect(
    within(menu)
      .getAllByRole('menuitemradio')
      .map((item) => item.textContent),
  ).toEqual(['None', 'Dune', LONG, 'Loitering']);
  expect(within(menu).getByRole('menuitemradio', { name: 'None' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
});

test('None picked again while All is chosen keeps All and only closes the menu', async () => {
  const { onChoose, user } = renderPicker('all');
  await user.click(filtersButton());
  await user.click(screen.getByRole('menuitemradio', { name: 'None' }));
  expect(onChoose).not.toHaveBeenCalled();
  expect(screen.queryByRole('menu')).toBeNull();
  expect(within(segments()).getByRole('radio', { name: 'All' })).toBeChecked();
});

test('a remembered filter this feed does not list shows Detections, as the feed does', () => {
  // A one-camera feed whose cameras the filter leaves out (useFeedState).
  render(<FeedPicker choice="filter:elsewhere" onChoose={vi.fn()} lists={listsOf(SAVED)} />);
  expect(within(segments()).getByRole('radio', { name: 'Detections' })).toBeChecked();
  expect(filtersButton()).toHaveTextContent(/^Filters$/);
});

test('choosing a saved filter from the menu chooses filter:<id> and closes the menu', async () => {
  const { onChoose, user } = renderPicker('detections');
  await user.click(filtersButton());
  await user.click(screen.getByRole('menuitemradio', { name: 'Loitering' }));
  expect(onChoose).toHaveBeenCalledWith('filter:loitering');
  expect(screen.queryByRole('menu')).toBeNull();
});

test('a chosen filter names the button in the accent, checks its row, and no segment is checked', async () => {
  const { onChoose, user } = renderPicker('filter:dune');
  const button = filtersButton();
  expect(button).toHaveTextContent(/^Dune$/);
  expect(button).toHaveAccessibleName('Saved filter: Dune');
  expect(button).toHaveAttribute('data-chosen');
  for (const radio of within(segments()).getAllByRole('radio')) expect(radio).not.toBeChecked();
  await user.click(button);
  expect(screen.getByRole('menuitemradio', { name: 'Dune' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  expect(screen.getByRole('menuitemradio', { name: 'None' })).toHaveAttribute(
    'aria-checked',
    'false',
  );
  // None clears the filter: the feed goes back to its default list.
  await user.click(screen.getByRole('menuitemradio', { name: 'None' }));
  expect(onChoose).toHaveBeenCalledWith('detections');
});

test('a segment tapped while a filter is chosen replaces the filter', async () => {
  const { onChoose, user } = renderPicker('filter:dune');
  await user.click(within(segments()).getByRole('radio', { name: 'Detections' }));
  expect(onChoose).toHaveBeenCalledWith('detections');
});

test('a long name keeps one line: its words truncate, the whole name is the tooltip', () => {
  renderPicker(`filter:long`);
  const button = filtersButton();
  expect(button).toHaveAccessibleName(`Saved filter: ${LONG}`);
  expect(button).toHaveAttribute('title', LONG);
  const words = within(button).getByText(LONG);
  expect(words.className).toContain('menuButtonWords');
});

test('the groups keep their hairline in the menu', async () => {
  const { user } = renderPicker('detections');
  await user.click(filtersButton());
  const menu = screen.getByRole('menu', { name: 'Saved filters' });
  // None, then Mine, then Shared: a hairline before each group.
  expect(within(menu).getAllByRole('separator')).toHaveLength(2);
});

test("each group stands under its own name, so a module's filters are not taken for shared ones", async () => {
  const lists = filterLists({
    loaded: true,
    failed: false,
    filters: [
      ...SYSTEM,
      ...SAVED,
      filter('staff', {
        name: 'Staff',
        visibility: 'public',
        ownerUserId: null,
        group: 'faces',
        module: 'faces',
      }),
    ],
    others: [],
    places: [],
    groups: [...CORE_GROUPS, { id: 'faces', label: 'Face lists', order: 210 }],
  });
  const user = userEvent.setup();
  render(<FeedPicker choice="all" onChoose={vi.fn()} lists={lists} />);
  await user.click(filtersButton());
  const menu = screen.getByRole('menu', { name: 'Saved filters' });
  expect(Array.from(menu.children, (row) => row.textContent)).toEqual([
    'None',
    '',
    'Mine',
    'Dune',
    LONG,
    '',
    'Shared',
    'Loitering',
    '',
    'Face lists',
    'Staff',
  ]);
  // The names are no rows to pick, and the separator over a group says its name to a screen reader.
  expect(within(menu).getAllByRole('menuitemradio')).toHaveLength(5);
  expect(within(menu).getByRole('separator', { name: 'Face lists' })).toBeInTheDocument();
});

test('with no saved filters the menu says so and offers nothing to pick', async () => {
  const { onChoose, user } = renderPicker('detections', []);
  expect(filtersButton()).toHaveTextContent(/^Filters$/);
  await user.click(filtersButton());
  const empty = screen.getByRole('menuitemradio', { name: 'No saved filters' });
  expect(empty).toHaveAttribute('aria-disabled', 'true');
  await user.click(empty);
  expect(onChoose).not.toHaveBeenCalled();
});

test('the keyboard: arrows move the segments, Enter opens the menu, arrows and Enter pick', async () => {
  const { onChoose, user } = renderPicker('detections');
  await user.tab();
  expect(within(segments()).getByRole('radio', { name: 'Detections' })).toHaveFocus();
  await user.keyboard('{ArrowLeft}');
  expect(onChoose).toHaveBeenLastCalledWith('all');
  await user.tab();
  expect(filtersButton()).toHaveFocus();
  await user.keyboard('{Enter}');
  // Opened from the keyboard, the checked row takes the focus.
  expect(screen.getByRole('menuitemradio', { name: 'None' })).toHaveFocus();
  await user.keyboard('{ArrowDown}{Enter}');
  expect(onChoose).toHaveBeenLastCalledWith('filter:dune');
  expect(screen.queryByRole('menu')).toBeNull();
  expect(filtersButton()).toHaveFocus();
  await user.keyboard('{Enter}');
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).toBeNull();
  expect(filtersButton()).toHaveFocus();
});

test("the Events page's conditions are the menu's last row, not a second Filters button", async () => {
  const onChoose = vi.fn();
  const onOpen = vi.fn();
  const user = userEvent.setup();
  render(
    <FeedPicker
      choice="detections"
      onChoose={onChoose}
      lists={listsOf(SAVED)}
      conditions={{ count: 2, onOpen }}
    />,
  );
  await user.click(filtersButton());
  const menu = screen.getByRole('menu', { name: 'Saved filters' });
  const edit = within(menu).getByRole('menuitem', { name: 'Edit conditions, 2 set' });
  expect(edit).not.toHaveAttribute('aria-checked');
  // None, Mine, Shared, then the command apart.
  expect(within(menu).getAllByRole('separator')).toHaveLength(3);
  await user.click(edit);
  expect(onOpen).toHaveBeenCalledOnce();
  expect(onChoose).not.toHaveBeenCalled();
  expect(screen.queryByRole('menu')).toBeNull();
});

test("New filter stands with the page's own commands under the filters, none saved yet too", async () => {
  const onNew = vi.fn();
  const user = userEvent.setup();
  render(
    <FeedPicker
      choice="detections"
      onChoose={vi.fn()}
      lists={listsOf([])}
      onNew={onNew}
      conditions={{ count: 0, onOpen: vi.fn() }}
    />,
  );
  await user.click(filtersButton());
  const menu = screen.getByRole('menu', { name: 'Saved filters' });
  expect(
    within(menu)
      .getAllByRole('menuitem')
      .map((item) => item.textContent),
  ).toEqual(['New filter', 'Edit conditions']);
  await user.click(within(menu).getByRole('menuitem', { name: 'New filter' }));
  expect(onNew).toHaveBeenCalledOnce();
});

test('a feed that makes no filters offers none', async () => {
  const { user } = renderPicker('all');
  await user.click(filtersButton());
  expect(screen.queryByRole('menuitem', { name: 'New filter' })).toBeNull();
});
