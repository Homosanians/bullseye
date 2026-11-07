import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { getLivePrefs, setLivePrefs } from './live/livePrefs';
import type { ChangeResult, LiveSettings } from './liveQuality';
import { READ_ONLY_NOTE, ViewOptions } from './ViewOptions';

/*
 * View options' two groups (Task L7): "This browser" holds Columns, which anyone may change and
 * the browser keeps; "For everyone" holds the box's settings, read-only to a session that may not
 * change them. The settings themselves are tested on the live page in liveDisplay.test.tsx.
 */

function fakeSettings(result: ChangeResult = 'saved'): LiveSettings {
  return {
    seamless: false,
    labels: 'always',
    dim: false,
    follow: false,
    fit: 'stretch',
    qualityOf: () => 'auto',
    fitOf: () => 'stretch',
    overrides: { quality: 0, fit: 0 },
    quality: 'auto',
    change: vi.fn(() => Promise.resolve(result)),
    ready: true,
  };
}

async function open(props: Partial<Parameters<typeof ViewOptions>[0]> = {}, result?: ChangeResult) {
  const user = userEvent.setup();
  const settings = fakeSettings(result);
  const { unmount } = render(<ViewOptions settings={settings} {...props} />);
  await user.click(screen.getByRole('button', { name: 'View options' }));
  const dialog = await screen.findByRole('dialog', { name: 'View options' });
  return { user, dialog, settings, unmount };
}

beforeEach(() => {
  window.localStorage.clear();
  setLivePrefs({
    columns: 'auto',
    list: false,
    thumbs: 'left',
    events: 'detections',
    eventsHidden: [],
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

test('a viewer who may not change settings can still change this browsers columns', async () => {
  const { user, dialog, settings } = await open({}, 'forbidden');
  const everyone = within(dialog).getByRole('group', { name: 'For everyone' });
  const browser = within(dialog).getByRole('group', { name: 'This browser' });

  await user.click(within(everyone).getByRole('radio', { name: 'Off' }));
  expect(await within(everyone).findByText(READ_ONLY_NOTE)).toBeInTheDocument();
  expect(within(everyone).getByRole('switch', { name: 'Seamless tiles' })).toBeDisabled();
  // The note is about the box's settings only.
  expect(within(browser).queryByText(READ_ONLY_NOTE)).not.toBeInTheDocument();

  const columns = within(browser).getByRole('radiogroup', { name: 'Columns' });
  for (const radio of within(columns).getAllByRole('radio')) expect(radio).toBeEnabled();
  await user.click(within(columns).getByRole('radio', { name: '4 columns' }));
  expect(within(columns).getByRole('radio', { name: '4 columns' })).toBeChecked();
  expect(getLivePrefs().columns).toBe(4);
  expect(window.localStorage.getItem('bullseye.liveColumns')).toBe('4');
  // Nothing of it goes to the box.
  expect(settings.change).toHaveBeenCalledTimes(1);
  expect(within(browser).getByRole('switch', { name: /Keep sub streams/ })).toBeEnabled();
});

test('auto shows its current number', async () => {
  const { dialog } = await open({ autoColumns: 2 });
  const columns = within(dialog).getByRole('radiogroup', { name: 'Columns' });
  expect(within(columns).getByRole('radio', { name: 'Auto (2)' })).toBeChecked();
  expect(
    within(columns)
      .getAllByRole('radio')
      .map((radio) => radio.getAttribute('value')),
  ).toEqual(['auto', '1', '2', '3', '4', '5', '6']);
});

test('without the grid s number auto shows the number of the window s width class', async () => {
  vi.stubGlobal('innerWidth', 1920);
  const { dialog } = await open();
  expect(within(dialog).getByRole('radio', { name: 'Auto (4)' })).toBeChecked();
});

test('on a phone columns is a list in the sheet', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  vi.stubGlobal('innerWidth', 375);
  const { user, dialog } = await open();
  expect(screen.getByTestId('sheet-scrim')).toContainElement(dialog);
  const columns = within(dialog).getByRole('radiogroup', { name: 'Columns' });
  expect(within(columns).getByRole('radio', { name: 'Auto (1)' })).toBeChecked();
  await user.click(within(columns).getByRole('radio', { name: '2 columns' }));
  expect(getLivePrefs().columns).toBe(2);
});

test('on a phone the numbers it cannot show are off and a note says why', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  vi.stubGlobal('innerWidth', 375);
  const { dialog } = await open();
  const columns = within(dialog).getByRole('radiogroup', { name: 'Columns' });
  expect(within(columns).getByRole('radio', { name: '2 columns' })).toBeEnabled();
  for (const n of [3, 4, 5, 6]) {
    expect(within(columns).getByRole('radio', { name: `${String(n)} columns` })).toBeDisabled();
  }
  expect(columns).toHaveAccessibleDescription('A phone shows at most 2 columns.');
});

test('the page s own most columns decides what is off on a phone', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  const { dialog } = await open({ autoColumns: 1, mostColumns: 1 });
  expect(within(dialog).getByRole('radio', { name: '2 columns' })).toBeDisabled();
  expect(within(dialog).getByText('A phone shows at most 1 column.')).toBeInTheDocument();
});

test('a desktop popover never turns a number off', async () => {
  const { dialog } = await open({ mostColumns: 2 });
  for (const radio of within(dialog).getAllByRole('radio', { name: /column/ })) {
    expect(radio).toBeEnabled();
  }
});

test('a touch screen that gets the popover has finger-high columns choices', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(pointer: coarse)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  vi.stubGlobal('innerWidth', 844);
  const { dialog } = await open();
  expect(screen.queryByTestId('sheet-scrim')).not.toBeInTheDocument();
  const columns = within(dialog).getByRole('radiogroup', { name: 'Columns' });
  // The list form: words on every choice, nothing off away from a phone.
  expect(within(columns).getByRole('radio', { name: '6 columns' })).toBeEnabled();
  expect(within(columns).getByText('6 columns')).toBeInTheDocument();
});

test('the make a view link shows only with somewhere to go, and closes the options', async () => {
  const first = await open();
  expect(
    within(first.dialog).queryByRole('button', { name: 'Make a view' }),
  ).not.toBeInTheDocument();
  first.unmount();

  const onMakeView = vi.fn();
  const second = await open({ onMakeView });
  expect(within(second.dialog).getByText(/Need an exact wall\?/)).toBeInTheDocument();
  await second.user.click(within(second.dialog).getByRole('button', { name: 'Make a view' }));
  expect(onMakeView).toHaveBeenCalledTimes(1);
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('this browser places the other cameras on the left or the bottom, with help in an (i)', async () => {
  const { user, dialog, settings } = await open();
  const browser = within(dialog).getByRole('group', { name: 'This browser' });
  const place = within(browser).getByRole('radiogroup', { name: 'Other cameras' });
  expect(within(place).getByRole('radio', { name: 'Left' })).toBeChecked();
  await user.click(within(place).getByRole('radio', { name: 'Bottom' }));
  expect(getLivePrefs().thumbs).toBe('bottom');
  expect(window.localStorage.getItem('bullseye.liveThumbs')).toBe('bottom');
  expect(settings.change).not.toHaveBeenCalled();

  // The cost of keeping sub streams is behind an (i), not a paragraph in the panel.
  expect(
    within(browser).getByRole('button', {
      name: 'More about Keep sub streams of all cameras open',
    }),
  ).toBeInTheDocument();
  expect(
    within(browser).getByRole('switch', { name: /Keep sub streams/ }),
  ).toHaveAccessibleDescription(/Costs one low-quality stream/);
});

test('at 1300 px or less there is no choice of where the other cameras go: they are on the bottom', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(max-width: 1300px)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  const { dialog } = await open();
  expect(within(dialog).queryByRole('radiogroup', { name: 'Other cameras' })).toBeNull();
});

test('there is no "Fit whole tiles" switch: the grid always fills in whole rows', async () => {
  const { dialog } = await open();
  expect(within(dialog).queryByRole('switch', { name: /Fit whole tiles/ })).not.toBeInTheDocument();
});
const GRID = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'drive', name: 'Drive' },
];

test('the grid timeline marks detections by default, or all events, a filter or nothing, for this browser', async () => {
  const { user, dialog } = await open({ timelineCameras: GRID });
  const browser = within(dialog).getByRole('group', { name: 'This browser' });
  const show = within(browser).getByRole('combobox', { name: 'Timeline events' });
  expect(show).toHaveTextContent('Detections');
  // The cameras fold into one row under the choice.
  expect(within(browser).getByRole('button', { name: 'Cameras: All 3' })).toBeInTheDocument();
  expect(within(browser).queryByRole('checkbox', { name: 'All cameras' })).not.toBeInTheDocument();

  // The Events page's list: All events, Detections, then my filters (none here).
  await user.click(show);
  expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual([
    'Off',
    'All events',
    'Detections',
  ]);
  await user.click(screen.getByRole('option', { name: 'All events' }));
  expect(getLivePrefs().events).toBe('all');
  expect(window.localStorage.getItem('bullseye.liveTimelineEvents')).toBe('all');

  await user.click(show);
  await user.click(screen.getByRole('option', { name: 'Off' }));
  expect(getLivePrefs().events).toBe('off');
  expect(window.localStorage.getItem('bullseye.liveTimelineEvents')).toBe('off');
  // Off marks nothing: there are no cameras to pick.
  expect(within(browser).queryByRole('button', { name: /^Cameras:/ })).not.toBeInTheDocument();
});

test('the cameras row opens its picker in the panel, and Back and Done return to the options', async () => {
  const { user, dialog } = await open({ timelineCameras: GRID });
  const row = within(dialog).getByRole('button', { name: 'Cameras: All 3' });

  await user.click(row);
  // The picker stands in the options' place: the dialog holds it alone.
  const picker = dialog;
  // The picker stands in the options' place, with its search; Back takes the focus.
  expect(within(dialog).queryByRole('group', { name: 'This browser' })).not.toBeInTheDocument();
  expect(within(picker).getByRole('searchbox', { name: 'Search cameras' })).toBeInTheDocument();
  expect(within(picker).getByRole('button', { name: 'Back' })).toHaveFocus();

  await user.click(within(picker).getByRole('button', { name: 'Back' }));
  expect(within(dialog).getByRole('group', { name: 'This browser' })).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Cameras: All 3' })).toHaveFocus();

  await user.click(within(dialog).getByRole('button', { name: 'Cameras: All 3' }));
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(within(dialog).getByRole('button', { name: 'Cameras: All 3' })).toHaveFocus();
  // Opening and closing the picker changes nothing.
  expect(getLivePrefs().eventsHidden).toEqual([]);
});

test('the grid timeline marks the ticked cameras only, and remembers the ones left out', async () => {
  const { user, dialog } = await open({ timelineCameras: GRID });
  await user.click(within(dialog).getByRole('button', { name: 'Cameras: All 3' }));
  // The picker stands in the options' place: the dialog holds it alone.
  const picker = dialog;

  await user.click(within(picker).getByRole('checkbox', { name: 'Yard' }));
  expect(getLivePrefs().eventsHidden).toEqual(['yard']);
  expect(window.localStorage.getItem('bullseye.liveTimelineEventsHidden')).toBe('["yard"]');
  expect(within(picker).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(within(picker).getByRole('checkbox', { name: 'Yard' })).not.toBeChecked();

  await user.click(within(picker).getByRole('checkbox', { name: 'All cameras' }));
  expect(getLivePrefs().eventsHidden).toEqual([]);
  await user.click(within(picker).getByRole('checkbox', { name: 'All cameras' }));
  expect(getLivePrefs().eventsHidden).toEqual(['gate', 'yard', 'drive']);

  // Done: the row says what is kept.
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(within(dialog).getByRole('button', { name: 'Cameras: None' })).toBeInTheDocument();
});

test('the cameras row names the cameras the timeline marks, from what the browser keeps', async () => {
  setLivePrefs({ eventsHidden: ['yard'] });
  const { dialog } = await open({ timelineCameras: GRID });
  expect(
    within(dialog).getByRole('button', { name: 'Cameras: Gate and Drive' }),
  ).toBeInTheDocument();
});

test('the two groups are named by headings, apart from the labels', async () => {
  const { dialog } = await open();
  for (const name of ['This browser', 'For everyone']) {
    const heading = within(dialog).getByRole('heading', { level: 3, name });
    expect(within(dialog).getByRole('group', { name })).toContainElement(heading);
  }
});

test('view options without the grid timeline have no timeline events group', async () => {
  const { dialog } = await open();
  expect(
    within(dialog).queryByRole('radiogroup', { name: 'Timeline events' }),
  ).not.toBeInTheDocument();
});

test('every switch comes after its words, at the right end of its line', async () => {
  const { dialog } = await open();
  const switches = within(dialog).getAllByRole('switch');
  expect(switches.length).toBeGreaterThan(0);
  for (const control of switches) {
    // The label and its (i) come first, the switch last, in the DOM as on the screen.
    expect(control.parentElement?.lastElementChild).toBe(control);
  }
});
