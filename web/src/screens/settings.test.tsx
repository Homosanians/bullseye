import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { PROBLEM_VALIDATION, type Health, type StorageHealth } from '../api/types';
import { getResetButton, resetButton } from '../test/settingReset';
import { applyThemeChoice } from '../theme';
import { Settings } from './Settings';
import { formatDuration } from './settings/fields';
import { cssClass } from '../test/cssClass';
import settingsStyles from './settings/settings.module.css';

const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ status, title: 'x', ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } });

const refusal = (path: string, message: string, cameraId: string | null = null) =>
  problem(422, {
    type: PROBLEM_VALIDATION,
    title: 'A setting cannot be saved',
    errors: [{ path, message, cameraId }],
  });

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/** The screen with the path the shell would give it, from the address. */
function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

afterEach(() => {
  applyThemeChoice('system');
});

/** The mock, except where `reply` answers a request itself. */
function renderSettings(
  reply?: (method: string, path: string) => Response | undefined,
  box: MockControlPlane = createMockControlPlane(Date.now(), { retentionStrategy: 'days' }),
) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    calls.push(`${method} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim());
    const answer = reply?.(method, input.replace(/^api\/v1\//, ''));
    return answer ? Promise.resolve(answer) : box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls, box };
}

const go = (hash: string) => {
  act(() => {
    window.location.hash = hash;
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
};

const patches = (calls: string[]) => calls.filter((call) => call.startsWith('PATCH'));

const retention = () => screen.findByRole('form', { name: 'Retention' });
const storage = () => screen.findByRole('form', { name: 'Storage' });
const recording = () => screen.findByRole('form', { name: 'Recording' });
const general = () => screen.findByRole('form', { name: 'General' });
/** A number of days with a default (`logs.event_days`, 90 days), on the System page. */
const DAYS = 'Keep events for';
/** A number a camera overrides (`audio.talk_volume`, 100 %), on its Recording rows. */
const VOLUME = 'Talk volume';
const system = () => screen.findByRole('form', { name: 'System' });
/** The field a load or a declined question gives the focus: the layer's first input, switch or select. */
const firstField = (form: HTMLElement) =>
  (form.closest('[data-scope]') ?? form).querySelector<HTMLElement>(
    'input, button[role="switch"], select',
  );
const PERCENT = 'Space limit (% of the disk)';

type User = ReturnType<typeof userEvent.setup>;

async function type(user: User, form: HTMLElement, label: string, text: string) {
  const field = within(form).getByRole('spinbutton', { name: label });
  await user.clear(field);
  if (text !== '') await user.type(field, text);
  return field;
}

/** The page's save bar Save (shown only while something is unsaved). */
const saveButton = () => screen.getByRole('button', { name: 'Save' });
const save = (user: User) => user.click(saveButton());
const alertRegion = () => screen.getByRole('alert');

// ---------- Menu and layout ----------

test('the menu lists the sections in two groups and marks the current one', async () => {
  renderSettings();
  const menu = screen.getByRole('navigation', { name: 'Settings' });
  expect(
    within(menu)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual([
    'General',
    'Recording',
    'Storage & Retention',
    'Cameras',
    'Intelligence',
    'Events',
    'Time',
    'Notifications',
    'Modes',
    'Users & Access',
    'API',
    'Network',
    'Modules',
    'System',
    'System health',
  ]);
  expect(within(menu).getByRole('link', { name: 'Storage & Retention' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  expect(screen.getByRole('heading', { name: 'Storage & Retention' })).toBeInTheDocument();
  await retention();
});

test('the bare settings address shows General, marked in the menu on a wide screen', async () => {
  window.location.hash = '#/settings';
  renderSettings();
  const menu = screen.getByRole('navigation', { name: 'Settings' });
  expect(within(menu).getByRole('link', { current: 'page' })).toHaveTextContent('General');
  expect(await general()).toBeInTheDocument();
});

test('on a phone the bare settings address is the menu page, where nothing is current', async () => {
  window.location.hash = '#/settings';
  vi.stubGlobal('matchMedia', (query: string) => ({
    // A phone is below 820 px too, where the settings' list is a page of its own.
    matches: query === '(max-width: 599px)' || query === '(max-width: 819px)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  try {
    renderSettings();
    const menu = screen.getByRole('navigation', { name: 'Settings' });
    expect(within(menu).queryByRole('link', { current: 'page' })).not.toBeInTheDocument();
    await general();
  } finally {
    vi.unstubAllGlobals();
  }
});

test('the notifications section is a page, not a promise of one', async () => {
  window.location.hash = '#/settings/notifications';
  renderSettings();
  expect(await screen.findByRole('heading', { name: 'Mail server' })).toBeInTheDocument();
  expect(screen.queryByText(/come in a later version of Bullseye/)).not.toBeInTheDocument();
});

test('the storage tabs are a tab list that moves between the two forms', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  renderSettings();
  const tabs = screen.getByRole('tablist', { name: 'Storage & Retention' });
  expect(within(tabs).getByRole('tab', { name: 'Storage' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  expect(await screen.findByRole('tabpanel', { name: 'Storage' })).toContainElement(
    await storage(),
  );

  within(tabs).getByRole('tab', { name: 'Storage' }).focus();
  await user.keyboard('{ArrowRight}');
  expect(window.location.hash).toBe('#/settings/storage/retention');
  expect(await retention()).toBeInTheDocument();
});

// ---------- Captions: where a value comes from ----------

test('a default shows no caption; it is read out with the control', async () => {
  window.location.hash = '#/settings/system';
  renderSettings();
  const form = await system();
  const days = within(form).getByRole('spinbutton', { name: DAYS });

  expect(days).toHaveValue(90);
  expect(days).toHaveAccessibleDescription(expect.stringContaining('Default value.'));
  expect(within(form).queryByText('Default')).not.toBeInTheDocument();
  expect(resetButton(form, DAYS)).toBeNull();
  // Nothing is unsaved, so Save is off (README rule 23).
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a value set here shows only the link back to the default, with the default in it', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '14');
  await save(user);
  await screen.findByText('Settings saved');

  const reset = getResetButton(form, DAYS, 'Reset Keep events for to default: 90 days');
  expect(reset).toHaveAccessibleName('Reset Keep events for to default: 90 days');
  expect(reset).toHaveAttribute('title', 'Reset to default: 90 days');
  expect(reset).toHaveTextContent('');
  expect(days).toHaveAccessibleDescription(expect.stringContaining('Set here.'));
  expect(within(form).queryByText('Set here')).not.toBeInTheDocument();
});

test('a value equal to the default shows no reset, edited or stored', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'logs.event_days': 90 },
  });
  renderSettings(undefined, box);
  const form = await system();
  const days = within(form).getByRole('spinbutton', { name: DAYS });

  // Stored, but equal to the default: nothing to reset.
  expect(days).toHaveValue(90);
  expect(resetButton(form, DAYS)).toBeNull();

  // A different value shows it; typing the default back hides it again.
  await type(user, form, DAYS, '14');
  expect(
    getResetButton(form, DAYS, 'Reset Keep events for to default: 90 days'),
  ).toBeInTheDocument();
  await type(user, form, DAYS, '90');
  expect(resetButton(form, DAYS)).toBeNull();
});

test('the reset sits right after the label and its info tip, and clicking it clears the value', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  await type(user, form, DAYS, '14');
  await save(user);
  await screen.findByText('Settings saved');

  const reset = getResetButton(form, DAYS);
  const labelLine = reset.parentElement as HTMLElement;
  const children = Array.from(labelLine.children);
  const tip = within(labelLine).getByRole('button', { name: `More about ${DAYS}` });
  expect(children.indexOf(reset)).toBe(children.indexOf(tip.parentElement as HTMLElement) + 1);
  expect(labelLine.querySelector('label')).toHaveTextContent(DAYS);
  // The reset is not part of the label text, so the search index and the label stay clean.
  expect(labelLine.querySelector('label')).not.toContainElement(reset);

  await user.click(reset);
  expect(within(form).getByRole('spinbutton', { name: DAYS })).toHaveValue(90);
  expect(resetButton(form, DAYS)).toBeNull();
});

test('a camera override equal to the global value still offers to use the global value', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'audio.talk_volume': 100 },
  });
  window.location.hash = '#/settings/cameras';
  renderSettings(undefined, box);
  const { form } = await openCamera(user, 'Gate');

  // The camera holds 100 and the global value is 100: the override still pins it.
  const reset = getResetButton(form, VOLUME, 'Use the global value for Talk volume: 100 %');
  expect(reset).toHaveAttribute('title', 'Use the global value: 100 %');
  expect(within(form).getByRole('spinbutton', { name: VOLUME })).toHaveValue(100);
});

// ---------- Structure: no loose text between cards ----------

test.each([
  'general',
  'recording',
  'events',
  'storage/storage',
  'storage/retention',
  'cameras',
  'system',
])('on settings/%s no bare text or paragraph sits among the cards', async (place) => {
  window.location.hash = `#/settings/${place}`;
  renderSettings();
  // Every page draws cards (sections); Recording's are untitled, so not all are regions.
  await waitFor(() => {
    expect(document.querySelector('section')).not.toBeNull();
  });
  await waitFor(() => {
    expect(screen.queryByText(/Loading/)).toBeNull();
  });

  const cards = Array.from(document.querySelectorAll('section')).filter(
    (card) => !card.parentElement?.closest('section'),
  );
  expect(cards.length).toBeGreaterThan(0);
  const stacks = new Set(cards.map((card) => card.parentElement as HTMLElement));
  for (const stack of Array.from(stacks)) {
    const loose = Array.from(stack.childNodes).filter(
      (node) =>
        (node.nodeType === Node.TEXT_NODE && (node.textContent ?? '').trim() !== '') ||
        (node instanceof HTMLParagraphElement && !node.hasAttribute('data-setting-note')),
    );
    expect(loose.map((node) => node.textContent)).toEqual([]);
  }
});

// ---------- Values, saving, refusals ----------

test('the numbers are shown with what the box really has', async () => {
  window.location.hash = '#/settings/system';
  window.location.hash = '#/settings/storage';
  renderSettings();

  const form = await storage();
  expect(within(form).getByRole('spinbutton', { name: PERCENT })).toHaveValue(90);
  expect(
    await screen.findByText(/1\.2 TB of 3\.6 TB used \(the space limit\)/),
  ).toBeInTheDocument();
  expect(screen.getByText('The space limit holds about 41 days of footage.')).toBeInTheDocument();
  expect(screen.getByText('Storage is within its limit')).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
  go('#/settings/system');
  expect(within(await system()).getByRole('spinbutton', { name: DAYS })).toHaveValue(90);
});

test('Save is on while something is unsaved; it sends only what changed, with the revision', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await system();
  await type(user, form, DAYS, '14');

  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
  await save(user);

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  expect(calls).toContain('PATCH api/v1/settings {"values":{"logs.event_days":14},"revision":1}');
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(calls.filter((call) => call === 'GET api/v1/health')).toHaveLength(2);
});

test('Enter in a field saves, on a page with several fields too', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await system();
  await type(user, form, DAYS, '14');

  await user.keyboard('{Enter}');

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  expect(patches(calls)).toEqual([
    'PATCH api/v1/settings {"values":{"logs.event_days":14},"revision":1}',
  ]);
});

test('edits in several sections are one save: the bar counts them all and sends them together', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  await type(user, await system(), DAYS, '21');
  go('#/settings/recording');
  await type(user, await recording(), 'Pre-roll', '8');

  expect(screen.getByText('2 unsaved changes')).toBeInTheDocument();
  await save(user);

  await screen.findByText('Settings saved');
  expect(patches(calls)).toEqual([
    'PATCH api/v1/settings {"values":{"logs.event_days":21,"events.pre_roll":8},"revision":1}',
  ]);
  go('#/settings/system');
  expect(within(await system()).getByRole('spinbutton', { name: DAYS })).toHaveValue(21);
});

test('the global audio retention is held to the total days and saves when it fits', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  go('#/settings/recording');
  const form = await recording();
  await user.click(
    within(form).getByRole('switch', { name: 'Remove audio sooner than the video' }),
  );
  const days = within(form).getByRole('spinbutton', { name: 'Audio retention in days' });
  await user.clear(days);
  await user.type(days, '45');

  expect(within(form).getByText("At most the video's retention, 30 days.")).toBeInTheDocument();

  await user.clear(days);
  await user.type(days, '14');
  expect(within(form).queryByText(/At most the video's retention/)).toBeNull();
  await save(user);

  await screen.findByText('Settings saved');
  expect(patches(calls)).toEqual([
    'PATCH api/v1/settings {"values":{"recording.audio_retention_days":14},"revision":1}',
  ]);
});

test('the longest event shows minutes and saves seconds', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  go('#/settings/recording');
  const form = await recording();
  const field = within(form).getByRole('spinbutton', { name: 'Longest event' });
  expect(field).toHaveValue(10);

  await type(user, form, 'Longest event', '30');
  await save(user);

  await screen.findByText('Settings saved');
  expect(patches(calls)).toEqual([
    'PATCH api/v1/settings {"values":{"events.max_duration":1800},"revision":1}',
  ]);
  expect(within(await recording()).getByRole('spinbutton', { name: 'Longest event' })).toHaveValue(
    30,
  );
});

test('the longest event takes seconds from its unit list, and shows them in their largest whole unit', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  go('#/settings/recording');
  const form = await recording();
  const unit = within(form).getByRole('combobox', { name: 'Longest event unit' });
  expect(unit).toHaveTextContent('min');

  await type(user, form, 'Longest event', '90');
  await user.click(unit);
  await user.click(screen.getByRole('option', { name: 'sec' }));
  await save(user);

  await screen.findByText('Settings saved');
  expect(patches(calls)).toEqual([
    'PATCH api/v1/settings {"values":{"events.max_duration":90},"revision":1}',
  ]);
  const after = await recording();
  expect(within(after).getByRole('spinbutton', { name: 'Longest event' })).toHaveValue(90);
  expect(within(after).getByRole('combobox', { name: 'Longest event unit' })).toHaveTextContent(
    'sec',
  );
});

test('a duration shows the largest unit that keeps it whole', () => {
  expect(formatDuration(600)).toBe('10 min');
  expect(formatDuration(90)).toBe('90 sec');
  expect(formatDuration(7200)).toBe('2 hours');
  expect(formatDuration(5400)).toBe('90 min');
});

test('Discard drops every unsaved change of the layer', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const days = await type(user, await system(), DAYS, '21');

  await user.click(screen.getByRole('button', { name: 'Discard' }));

  expect(days).toHaveValue(90);
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(patches(calls)).toEqual([]);
});

test('a total age the space cannot hold is warned about once saved', async () => {
  // The phone's sheet of a grid cell comes in with a transition that jsdom never ends.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  renderSettings();
  const form = await retention();
  // Under Fixed days the low quality cell holds the total days.
  await user.click(
    within(form).getByRole('button', { name: /^Continuous, low quality: Up to 30 days/ }),
  );
  const field = within(screen.getByRole('dialog')).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '60');
  await user.keyboard('{Escape}');
  await save(user);
  await screen.findByText('Settings saved');

  go('#/settings/storage');
  expect(await screen.findByText(/That is fewer than the 60 days asked for/)).toBeInTheDocument();
  expect(screen.getByText('The space limit holds fewer days than asked for')).toBeInTheDocument();
});

test('a value the server refuses is shown at its field, takes the focus, and nothing else changes', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '0');

  await save(user);

  const message = await within(form).findByText('Must be between 7 and 3650 days.');
  expect(days).toHaveAttribute('aria-invalid', 'true');
  expect(days).toHaveAccessibleDescription(expect.stringContaining(message.textContent));
  expect(days).toHaveFocus();
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
});

test('a refusal about a camera is listed with the camera, not at the field', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? refusal('logs.event_days', 'Shorter than the high quality days of this camera.', 'gate')
      : undefined,
  );
  const form = await system();
  await type(user, form, DAYS, '3');

  await save(user);

  expect(
    await within(alertRegion()).findByText(/Gate: Shorter than the high quality days/),
  ).toBeInTheDocument();
  expect(within(form).getByRole('spinbutton', { name: DAYS })).not.toHaveAttribute('aria-invalid');
});

test('a refusal of a field on another page is a link that goes there and focuses the field', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? refusal('events.pre_roll', 'Must be between 0 and 600 seconds.')
      : undefined,
  );
  go('#/settings/recording');
  await type(user, await recording(), 'Pre-roll', '8');
  go('#/settings/system');
  await type(user, await system(), DAYS, '21');

  await save(user);

  const link = await within(alertRegion()).findByRole('link', { name: 'Pre-roll, in Recording' });
  expect(link).toHaveFocus();
  expect(alertRegion()).toHaveTextContent('Must be between 0 and 600 seconds.');
  await user.click(link);

  const preRoll = within(await recording()).getByRole('spinbutton', { name: 'Pre-roll' });
  await waitFor(() => {
    expect(preRoll).toHaveFocus();
  });
  expect(preRoll).toHaveAttribute('aria-invalid', 'true');
  expect(preRoll).toHaveValue(8);
});

test('a reset is an edit like any other: saved with the rest, then the default shows again', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '14');
  await save(user);
  await screen.findByText('Settings saved');

  await user.click(getResetButton(form, DAYS));

  // Nothing is sent yet; the field shows what the setting returns to.
  expect(patches(calls)).toHaveLength(1);
  expect(days).toHaveValue(90);
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
  await save(user);

  expect(calls).toContain('PATCH api/v1/settings {"inherit":["logs.event_days"],"revision":2}');
  await waitFor(() => {
    expect(resetButton(form, DAYS)).toBeNull();
  });
  expect(days).toHaveValue(90);
});

test('an empty field cannot be saved', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();

  await type(user, form, DAYS, '');

  expect(saveButton()).toBeDisabled();
});

test('stored settings that cannot be read are shown, and discarding them is its own choice', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  const form = await system();
  await type(user, form, DAYS, '14');

  await save(user);

  await within(alertRegion()).findByText(/Some stored settings cannot be read/);
  expect(alertRegion()).not.toHaveTextContent('14');
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
  expect(patches(calls)).toHaveLength(1);

  await user.click(
    within(alertRegion()).getByRole('button', { name: 'Save and discard the unreadable parts' }),
  );

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"logs.event_days":14},"revision":1,"discardUnreadable":true}',
  );
  expect(
    screen.queryByRole('button', { name: 'Save and discard the unreadable parts' }),
  ).not.toBeInTheDocument();
});

test('the choice to discard can be declined: the edit stays and the focus goes to the first field', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  const form = await system();
  const days = await type(user, form, DAYS, '14');
  await save(user);

  await user.click(await within(alertRegion()).findByRole('button', { name: 'Keep them' }));

  expect(screen.queryByRole('button', { name: 'Keep them' })).not.toBeInTheDocument();
  expect(days).toHaveValue(14);
  // The first field of the page takes the focus.
  expect(firstField(await system())).toHaveFocus();
  expect(patches(calls)).toHaveLength(1);
});

test('a save made from old settings is refused whole, and the current ones can be loaded', async () => {
  window.location.hash = '#/settings/recording';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  renderSettings(undefined, box);
  await type(user, await recording(), 'Pre-roll', '14');
  // Someone else saves first.
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'events.pre_roll': 21 },
  });

  await save(user);

  await within(alertRegion()).findByText(/The settings were changed by someone else/);
  expect(alertRegion()).toHaveTextContent(/throws away every unsaved change/);
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();

  await user.click(
    within(alertRegion()).getByRole('button', { name: 'Load the current settings' }),
  );

  const preRoll = within(await recording()).getByRole('spinbutton', { name: 'Pre-roll' });
  expect(preRoll).toHaveValue(21);
  await waitFor(() => {
    // The first field of the page takes the focus.
    expect(firstField(screen.getByRole('form', { name: 'Recording' }))).toHaveFocus();
  });
  expect(alertRegion()).toBeEmptyDOMElement();
});

test('a warning is shown when the space limit holds fewer days than asked for', async () => {
  window.location.hash = '#/settings/storage';
  const health: Health = {
    status: 'warning',
    alerts: [],
    storage: {
      limitBytes: 1e12,
      usedBytes: 9e11,
      filesystemBytes: null,
      reachDays: 12.4,
      totalDays: 30,
      limitedByFreeSpace: false,
      strategy: 'days',
      streams: [],
      deletedCameras: [],
    },
  };
  renderSettings((method, path) =>
    method === 'GET' && path === 'health' ? json(health) : undefined,
  );

  expect(await screen.findByText(/That is fewer than the 30 days asked for/)).toBeInTheDocument();
  expect(screen.getByText(/The size of the disk could not be read/)).toBeInTheDocument();
  // Without the disk's size the bar has no part beyond the limit.
  expect(
    screen.getByRole('button', {
      name: 'Recordings volume: Recordings 900 GB, Free under the limit 100 GB, Space limit 1 TB',
    }),
  ).toBeInTheDocument();
});

test('storage says when expired audio frees no space on its disk', async () => {
  window.location.hash = '#/settings/storage';
  const storage: StorageHealth = {
    limitBytes: 1e12,
    usedBytes: 5e11,
    filesystemBytes: 2e12,
    reachDays: 40,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'days',
    streams: [],
    deletedCameras: [],
    audioSpaceFreed: false,
  };
  renderSettings((method, path) =>
    method === 'GET' && path === 'health'
      ? json({ status: 'ok', alerts: [], storage } satisfies Health)
      : undefined,
  );

  expect(await screen.findByText('Expired audio frees no space on this disk.')).toBeInTheDocument();
});

test('storage says nothing of expired audio where its space is freed', async () => {
  window.location.hash = '#/settings/storage';
  const storage: StorageHealth = {
    limitBytes: 1e12,
    usedBytes: 5e11,
    filesystemBytes: 2e12,
    reachDays: 40,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'days',
    streams: [],
    deletedCameras: [],
    audioSpaceFreed: true,
  };
  renderSettings((method, path) =>
    method === 'GET' && path === 'health'
      ? json({ status: 'ok', alerts: [], storage } satisfies Health)
      : undefined,
  );

  expect(await screen.findByText('Storage is within its limit')).toBeInTheDocument();
  expect(screen.queryByText(/Expired audio/)).toBeNull();
});

test('settings that cannot be loaded are said so, and loading can be tried again', async () => {
  const user = userEvent.setup();
  let failing = true;
  const { calls } = renderSettings((method, path) =>
    failing && method === 'GET' && path === 'settings'
      ? problem(503, { title: 'The control plane is starting' })
      : undefined,
  );

  expect(await screen.findByText('The control plane is starting')).toBeInTheDocument();
  failing = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));

  expect(await retention()).toBeInTheDocument();
  expect(calls.filter((call) => call === 'GET api/v1/settings')).toHaveLength(2);
});

test('a refusal is cleared from its field as soon as the field is edited', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/system';
  renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '0');
  await save(user);
  await within(form).findByText('Must be between 7 and 3650 days.');

  await user.type(days, '5');

  expect(days).not.toHaveAttribute('aria-invalid');
  expect(screen.queryByText('Must be between 7 and 3650 days.')).not.toBeInTheDocument();
});

test('resetting one setting keeps what was typed in another', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  const { calls } = renderSettings();
  const form = await recording();
  await type(user, form, 'Pre-roll', '8');
  await save(user);
  await screen.findByText('Settings saved');
  const post = await type(user, form, 'Post-roll', '20');

  await user.click(getResetButton(form, 'Pre-roll', 'Reset Pre-roll to default: 5 sec'));

  expect(within(form).getByRole('spinbutton', { name: 'Pre-roll' })).toHaveValue(5);
  expect(post).toHaveValue(20);
  await save(user);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"events.post_roll":20},"inherit":["events.pre_roll"],"revision":2}',
  );
});

const withHealth = (reachDays: number, totalDays: number) => (method: string, path: string) =>
  method === 'GET' && path === 'health'
    ? json({
        status: 'ok',
        alerts: [],
        storage: {
          limitBytes: 1e12,
          usedBytes: 5e11,
          filesystemBytes: 2e12,
          reachDays,
          totalDays,
          limitedByFreeSpace: false,
          strategy: 'days',
          streams: [],
          deletedCameras: [],
        },
      })
    : undefined;

const withCappedHealth = (alerts: unknown[]) => (method: string, path: string) =>
  method === 'GET' && path === 'health'
    ? json({
        status: alerts.length > 0 ? 'warning' : 'ok',
        alerts,
        storage: {
          limitBytes: 1e12,
          usedBytes: 5e11,
          filesystemBytes: 1e12,
          reachDays: 40,
          totalDays: 30,
          limitedByFreeSpace: true,
          strategy: 'days',
          streams: [],
          deletedCameras: [],
        },
      })
    : undefined;

const UNREACHABLE =
  'The space limit is 90% of the disk (1.80 TB), but this disk holds at most 1.00 TB of recordings, so 1.00 TB is used.';

test('a limit capped by free space is labelled so in the figures and on the bar', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(withCappedHealth([]));

  expect(
    await screen.findByText(/^500 GB of 1 TB used \(the space limit, limited by free space\);/),
  ).toBeInTheDocument();
  expect(
    screen.getByRole('button', { name: /Space limit \(limited by free space\) 1 TB/ }),
  ).toBeInTheDocument();
  // The warning is the media core's alert: without it, the label stands alone.
  expect(screen.queryByText(/holds at most/)).not.toBeInTheDocument();
});

async function healthWith(storage: Partial<StorageHealth>) {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const health = (await (await box.fetch('api/v1/health')).json()) as Health;
  if (health.storage) Object.assign(health.storage, storage);
  return { box, health };
}

test('the retention page says how much space cases hold and how much of it only cases keep', async () => {
  // The space cases hold, in total and the part only cases keep, is shown.
  window.location.hash = '#/settings/storage/retention';
  const { box, health } = await healthWith({ lockedBytes: 7.3e9, casesOnlyBytes: 4.2e9 });
  renderSettings(
    (method, path) =>
      method === 'GET' && path === 'health' ? new Response(JSON.stringify(health)) : undefined,
    box,
  );
  const form = await retention();

  expect(
    await within(form).findByText('Cases hold 7.30 GB; 4.20 GB of it only cases keep.'),
  ).toBeInTheDocument();
  expect(
    within(form).getByRole('button', { name: 'More about the space cases hold' }),
  ).toBeInTheDocument();
});

test('the cases line says the total alone while the part only cases keep is not known, and nothing with no case', async () => {
  window.location.hash = '#/settings/storage/retention';
  const known = await healthWith({ lockedBytes: 7.3e9, casesOnlyBytes: null });
  renderSettings(
    (method, path) =>
      method === 'GET' && path === 'health'
        ? new Response(JSON.stringify(known.health))
        : undefined,
    known.box,
  );
  expect(await within(await retention()).findByText('Cases hold 7.30 GB.')).toBeInTheDocument();
  cleanup();

  const none = await healthWith({ lockedBytes: 0, casesOnlyBytes: 0 });
  renderSettings(
    (method, path) =>
      method === 'GET' && path === 'health' ? new Response(JSON.stringify(none.health)) : undefined,
    none.box,
  );
  const form = await retention();
  await within(form).findByRole('button', { name: /^Recordings volume:/ });
  expect(within(form).queryByText(/Cases hold/)).toBeNull();
});

test('a space limit the disk cannot hold is a warning on the storage page, in the alerts words', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(
    withCappedHealth([
      {
        kind: 'retention-limit-unreachable',
        severity: 'warning',
        message: UNREACHABLE,
        cameraId: null,
        since: '2026-10-13T08:00:00.000Z',
      },
    ]),
  );

  const warning = await screen.findByText(
    `${UNREACHABLE} Make room on the disk, or set a smaller limit.`,
  );
  expect(warning).toHaveClass(cssClass(settingsStyles, 'warning'));
  expect(screen.getByText(/\(the space limit, limited by free space\)/)).toBeInTheDocument();
});

test('no warning is shown when the space limit holds exactly the days asked for', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(withHealth(30, 30));

  expect(await screen.findByText(/The space limit holds about 30 days/)).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
});

test('one day of reach is said in the singular', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(withHealth(1.2, 1));

  expect(
    await screen.findByText('The space limit holds about 1 day of footage.'),
  ).toBeInTheDocument();
  expect(screen.queryByText(/about 1 days/)).not.toBeInTheDocument();
});

test('a one-day limit that is not met is said in the singular', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(withHealth(0.4, 1));

  expect(await screen.findByText(/That is fewer than the 1 day asked for/)).toBeInTheDocument();
});

test('the space limit takes a fraction and the days have no invented ceiling', async () => {
  // The phone's sheet of a grid cell comes in with a transition that jsdom never ends.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  window.location.hash = '#/settings/storage';
  renderSettings();

  const percent = within(await storage()).getByRole('spinbutton', { name: PERCENT });
  expect(percent).toHaveAttribute('step', 'any');
  expect(percent).toHaveAttribute('inputmode', 'decimal');
  // Under Fixed days the low quality cell is the total days: past 3650, up to the 100000 the server takes.
  go('#/settings/storage/retention');
  const form = await retention();
  await user.click(
    within(form).getByRole('button', { name: /^Continuous, low quality: Up to 30 days/ }),
  );
  const field = within(screen.getByRole('dialog')).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '5000');
  await user.keyboard('{Escape}');
  expect(within(form).queryByText(/days at most/)).toBeNull();
  expect(saveButton()).toBeEnabled();
});

test('stored settings that cannot be read are warned about before any edit', async () => {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.corruptSettings();
  renderSettings(undefined, box);

  const form = await retention();
  expect(
    within(form).getByText(/Some stored settings cannot be read, so a value below/),
  ).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('no warning about unreadable settings when all can be read', async () => {
  renderSettings();
  await retention();

  expect(screen.queryByText(/cannot be read/)).not.toBeInTheDocument();
});

test('when the numbers cannot be read again after a save, the old ones are not left standing', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  let healthCalls = 0;
  renderSettings((method, path) => {
    if (method !== 'GET' || path !== 'health') return undefined;
    healthCalls += 1;
    return healthCalls > 1 ? new Response('no', { status: 502 }) : undefined;
  });
  await screen.findByText(/holds about 41 days/);
  const form = await storage();
  await type(user, form, PERCENT, '80');

  await save(user);
  await screen.findByText('Settings saved');

  await waitFor(() => {
    expect(screen.queryByText(/holds about 41 days/)).not.toBeInTheDocument();
  });
  expect(screen.getByText('The storage figures cannot be read right now.')).toBeInTheDocument();
});

test('the notice is announced as an alert, and the focus goes to its first button, not to it', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  box.corruptSettings();
  renderSettings(undefined, box);
  const form = await system();
  await type(user, form, DAYS, '14');

  await save(user);

  const button = await screen.findByRole('button', {
    name: 'Save and discard the unreadable parts',
  });
  expect(button).toHaveFocus();
  expect(alertRegion()).not.toHaveAttribute('tabindex');
});

// ---------- Refusals at every kind of control ----------

test('a refused switch is marked, described by the message and focused', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings' ? refusal('recording.audio', 'Not now.') : undefined,
  );
  const form = await recording();
  const audio = within(form).getByRole('switch', { name: 'Record audio' });
  await user.click(audio);
  await save(user);

  await within(form).findByText('Not now.');
  expect(audio).toHaveAttribute('aria-invalid', 'true');
  expect(audio).toHaveAccessibleDescription(expect.stringContaining('Not now.'));
  expect(audio).toHaveFocus();
});

test('a refused choice is marked, and its checked radio takes the focus', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? refusal('storage.slow_disk_priority', 'Not allowed here.')
      : undefined,
  );
  const form = await storage();
  const group = within(form).getByRole('radiogroup', { name: 'When the disk is too slow' });
  await user.click(within(group).getByRole('radio', { name: 'Equal' }));
  await save(user);

  await within(form).findByText('Not allowed here.');
  expect(group).toHaveAttribute('aria-invalid', 'true');
  expect(group).toHaveAccessibleDescription(expect.stringContaining('Not allowed here.'));
  expect(within(group).getByRole('radio', { name: 'Equal' })).toHaveFocus();
});

test('a refused choice and a refused switch are marked and the first takes the focus', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/general';
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? problem(422, {
          type: PROBLEM_VALIDATION,
          title: 'x',
          errors: [
            { path: 'privacy.jurisdiction', message: 'No such preset.', cameraId: null },
            { path: 'liveview.seamless_tiles', message: 'Not in this release.', cameraId: null },
          ],
        })
      : undefined,
  );
  const form = await general();
  const tiles = within(form).getByRole('switch', { name: 'Seamless tiles' });
  await user.click(tiles);
  await save(user);

  await within(form).findByText('Not in this release.');
  const select = within(form).getByRole('radiogroup', { name: 'Jurisdiction preset' });
  expect(select).toHaveAttribute('aria-invalid', 'true');
  expect(select).toHaveAccessibleDescription(expect.stringContaining('No such preset.'));
  expect(tiles).toHaveAttribute('aria-invalid', 'true');
  expect(tiles).toHaveAccessibleDescription(expect.stringContaining('Not in this release.'));
  // Live view comes before the privacy rows, so the switch is the first.
  expect(tiles).toHaveFocus();
});

test('a refused setting in a closed Advanced section opens it', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? refusal('streams.main.silence_timeout', 'Too long.')
      : undefined,
  );
  await type(user, await system(), DAYS, '21');
  await save(user);

  await user.click(
    await within(alertRegion()).findByRole('link', { name: 'Main stream silence, in Recording' }),
  );

  const field = await screen.findByRole('spinbutton', { name: 'Main stream silence' });
  await waitFor(() => {
    expect(field).toHaveFocus();
  });
});

// ---------- Storage & Retention ----------

test('under Fixed days high quality kept longer than low quality is refused at its cell, and Save stays off', async () => {
  // The phone's sheet of a grid cell comes in with a transition that jsdom never ends.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const { calls } = renderSettings();
  const form = await retention();

  await user.click(
    within(form).getByRole('button', { name: /^Continuous, high quality: Up to 30 days/ }),
  );
  const field = within(screen.getByRole('dialog')).getByRole('spinbutton', { name: 'Up to' });
  await user.clear(field);
  await user.type(field, '31');
  await user.keyboard('{Escape}');

  expect(
    within(form).getByText(
      'Continuous, high quality: In time mode, high quality cannot be kept longer than low quality',
    ),
  ).toBeVisible();
  expect(saveButton()).toBeDisabled();
  expect(patches(calls)).toEqual([]);
});

test('a fixed space limit is sent in bytes, and going back to a share inherits the size again', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const { calls } = renderSettings();
  const form = await storage();
  await screen.findByText(/holds about 41 days/);

  await user.click(within(form).getByRole('radio', { name: 'Fixed size' }));
  const size = await type(user, form, 'Space limit size', '2000');
  expect(size).toHaveAccessibleDescription(expect.stringContaining('GB'));
  await save(user);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.space_limit_bytes":2000000000000},"revision":1}',
  );
  await screen.findByText('Settings saved');
  expect(await screen.findByText(/1\.2 TB of 2 TB used/)).toBeInTheDocument();

  await user.click(within(form).getByRole('radio', { name: 'Share' }));
  await save(user);
  expect(calls).toContain(
    'PATCH api/v1/settings {"inherit":["storage.space_limit_bytes"],"revision":2}',
  );
});

test('a fixed size starts at the limit in use rounded down, so the disk holds what is filled in', async () => {
  // The server refuses a size over what the disk holds; 508.6 GB in use must not become 509.
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const health = (await (await box.fetch('api/v1/health')).json()) as {
    storage: { limitBytes: number; filesystemBytes: number | null };
  };
  health.storage.limitBytes = 508_600_000_000;
  health.storage.filesystemBytes = 508_700_000_000;
  renderSettings(
    (method, path) =>
      method === 'GET' && path === 'health' ? new Response(JSON.stringify(health)) : undefined,
    box,
  );
  const form = await storage();

  await user.click(within(form).getByRole('radio', { name: 'Fixed size' }));

  expect(within(form).getByRole('spinbutton', { name: 'Space limit size' })).toHaveValue(508);
});

/**
 * A box whose global layer keeps a fixed size (`bytes`, or none), and whose health says the disk
 * holds `holds` (null: not known), with 300 GB used: every figure differs, so none stands in for another.
 */
async function spaceBox(bytes: number | null, holds: number | null) {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  if (bytes !== null) {
    await box.fetch('api/v1/settings', {
      method: 'PATCH',
      body: JSON.stringify({ values: { 'storage.space_limit_bytes': bytes }, revision: 1 }),
    });
  }
  const health = (await (await box.fetch('api/v1/health')).json()) as {
    storage: { limitBytes: number; usedBytes: number; filesystemBytes: number | null };
  };
  health.storage.limitBytes = holds === null ? (bytes ?? 1e12) : Math.min(bytes ?? holds, holds);
  health.storage.usedBytes = 300e9;
  health.storage.filesystemBytes = holds;
  return { box, health };
}

const renderSpace = ({ box, health }: Awaited<ReturnType<typeof spaceBox>>) =>
  renderSettings(
    (method, path) =>
      method === 'GET' && path === 'health' ? new Response(JSON.stringify(health)) : undefined,
    box,
  );

test('"All the space" is a share of 100 % with no fixed size, and going back to a share starts at 90 %', async () => {
  // Finding 2 (#112): 100 % with no size is what the disk holds; the wire form is unchanged.
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const { calls } = renderSettings();
  const form = await storage();
  await screen.findByText(/holds about 41 days/);

  await user.click(within(form).getByRole('radio', { name: 'All the space' }));
  expect(within(form).queryByRole('spinbutton', { name: PERCENT })).not.toBeInTheDocument();
  await save(user);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.space_limit_percent":100},"revision":1}',
  );
  await screen.findByText('Settings saved');
  expect(within(form).getByRole('radio', { name: 'All the space' })).toBeChecked();

  await user.click(within(form).getByRole('radio', { name: 'Share' }));
  expect(within(form).getByRole('spinbutton', { name: PERCENT })).toHaveValue(90);
});

test('typing 100 into the share keeps the field: only the choice makes it "All the space"', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  renderSettings();
  const form = await storage();

  const field = await type(user, form, PERCENT, '100');

  expect(field).toHaveFocus();
  expect(within(form).getByRole('radio', { name: 'Share' })).toBeChecked();
});

test('a stored size over what the disk holds says the most, rounded down, and offers all the space', async () => {
  // The owner's case (2026-11-04): 512 GB set on a disk that holds 508.7 GB of recordings.
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const { calls } = renderSpace(await spaceBox(512e9, 508.7e9));
  const form = await storage();

  const size = await within(form).findByRole('spinbutton', { name: 'Space limit size' });
  expect(size).toHaveValue(512);
  expect(size).toHaveAccessibleDescription(
    expect.stringContaining('This disk holds at most 508 GB of recordings.'),
  );
  expect(size).toHaveAttribute('aria-invalid', 'true');

  await user.click(within(form).getByRole('button', { name: 'Use all the space' }));
  expect(within(form).getByRole('radio', { name: 'All the space' })).toBeChecked();
  expect(within(form).queryByText(/holds at most/)).not.toBeInTheDocument();
  await save(user);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.space_limit_percent":100},"inherit":["storage.space_limit_bytes"],"revision":2}',
  );
});

test('a size the disk holds exactly, or a disk whose size is not known, says nothing over the disk', async () => {
  // The server refuses only a size over the figure (`bytes > holds`), and accepts any when it has none.
  window.location.hash = '#/settings/storage';
  for (const [bytes, holds] of [
    [508e9, 508e9],
    [512e9, null],
  ] as const) {
    const view = renderSpace(await spaceBox(bytes, holds));
    const form = await storage();
    const size = await within(form).findByRole('spinbutton', { name: 'Space limit size' });
    expect(size).toHaveValue(bytes / 1e9);
    expect(within(form).queryByText(/holds at most/)).not.toBeInTheDocument();
    expect(within(form).queryByRole('button', { name: 'Use all the space' })).toBeNull();
    expect(view.calls.some((call) => call.startsWith('PATCH'))).toBe(false);
    cleanup();
  }
});

test('a size under a gigabyte over the disk is said in whole megabytes, as the server says it', async () => {
  window.location.hash = '#/settings/storage';
  renderSpace(await spaceBox(2e9, 750.9e6));
  const form = await storage();

  expect(
    await within(form).findByText('This disk holds at most 750 MB of recordings.'),
  ).toBeInTheDocument();
});

test('the slow-disk priority is one of three', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const { calls } = renderSettings();
  const form = await storage();
  const group = within(form).getByRole('radiogroup', { name: 'When the disk is too slow' });

  await user.click(within(group).getByRole('radio', { name: 'Equal' }));
  await save(user);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.slow_disk_priority":"equal"},"revision":1}',
  );
});

test('the write queue memory starts a fixed size at the stored value or the 64 MiB minimum', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  renderSettings();
  const form = await storage();
  await user.click(within(form).getByRole('button', { name: 'Advanced' }));

  await user.click(within(form).getByRole('radio', { name: 'Fixed' }));

  expect(within(form).getByRole('spinbutton', { name: 'Write queue memory size' })).toHaveValue(64);
});

test('a setting the server does not list has no row', async () => {
  window.location.hash = '#/settings/recording';
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  const listed = await createApiClient({ fetch: box.fetch }).getSettings();
  const without = {
    ...listed,
    values: listed.values.filter((value) => value.path !== 'recording.segment_length'),
  };
  renderSettings(
    (method, path) => (method === 'GET' && path === 'settings' ? json(without) : undefined),
    box,
  );
  const form = await recording();
  expect(within(form).queryByRole('spinbutton', { name: 'Segment length' })).toBeNull();
  expect(within(form).getByRole('spinbutton', { name: 'Pre-roll' })).toBeInTheDocument();
});

// ---------- Recording ----------

test('Events only is chosen globally with the hold window shown beside it, and saved', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  const { calls } = renderSettings();
  const form = await recording();
  const mode = within(form).getByRole('radiogroup', { name: 'Recording mode' });

  expect(within(mode).getByRole('radio', { name: 'Always' })).toBeChecked();
  expect(within(form).queryByRole('spinbutton', { name: 'Keep other footage for' })).toBeNull();
  expect(
    within(form).getByRole('button', { name: 'More about Recording mode' }),
  ).toHaveAccessibleDescription(
    /It applies to footage recorded from now on; earlier footage is kept as before\./,
  );

  await user.click(within(mode).getByRole('radio', { name: 'Events only' }));
  expect(within(form).getByRole('spinbutton', { name: 'Keep other footage for' })).toHaveValue(10);
  expect(
    within(form).getByRole('button', { name: 'More about Keep other footage for' }),
  ).toHaveAccessibleDescription(/At least 2 minutes/);
  await save(user);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"recording.mode":"events_only"},"revision":1}',
  );
});

test('the recording mode is saved as chosen', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  const { calls } = renderSettings();
  const mode = within(await recording()).getByRole('radiogroup', { name: 'Recording mode' });

  await user.click(within(mode).getByRole('radio', { name: 'Never' }));
  await save(user);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"recording.mode":"never"},"revision":1}',
  );
});

// ---------- General ----------

test('General holds only the server-wide rows: no theme (in Preferences), and no module setting', async () => {
  window.location.hash = '#/settings/general';
  renderSettings();

  const form = await general();
  expect(screen.queryByRole('radiogroup', { name: 'Theme' })).toBeNull();
  const presets = within(form).getByRole('radiogroup', { name: 'Jurisdiction preset' });
  expect(within(presets).getByRole('radio', { name: 'No preset' })).toBeChecked();
  // Face recognition is a module: the core draws none of its rows.
  expect(within(form).queryByText('Labs')).toBeNull();
  expect(within(form).queryByRole('radiogroup', { name: 'Faces of unknown people' })).toBeNull();
  expect(within(form).queryByRole('switch', { name: 'Face recognition' })).toBeNull();
});

test('a stored face recognition value is kept: saving General does not send it', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/general';
  const { calls } = renderSettings();
  const form = await general();
  await user.click(within(form).getByRole('switch', { name: 'Seamless tiles' }));
  await save(user);
  await waitFor(() => {
    expect(patches(calls)).toHaveLength(1);
  });
  expect(patches(calls)[0]).not.toContain('analysis.face_recognition');
});

// ---------- System ----------

test('System lists the alerts with their severity and has no log level row, which is set at start', async () => {
  window.location.hash = '#/settings/system';
  renderSettings((method, path) =>
    method === 'GET' && path === 'health'
      ? json({
          status: 'warning',
          alerts: [
            {
              kind: 'disk-too-slow',
              severity: 'warning',
              message: 'The disk is too slow for the main stream.',
              cameraId: 'gate',
              since: new Date(Date.now() - 5 * 60_000).toISOString(),
            },
          ],
          storage: null,
        })
      : undefined,
  );

  const table = await screen.findByRole('table', { name: 'Warnings' });
  expect(within(table).getByRole('columnheader', { name: 'Alert' })).toBeInTheDocument();
  expect(await within(table).findByText('The disk is too slow for the main stream.')).toBeVisible();
  expect(within(table).getByRole('img', { name: 'Severity: Warning, 3 of 4' })).toBeInTheDocument();
  expect(within(table).getByText('5 minutes ago')).toBeInTheDocument();
  expect(await within(table).findByText('Gate')).toBeInTheDocument();
  expect(screen.getByText('Something needs attention')).toBeInTheDocument();
  expect(screen.queryByText(/BULLSEYE_LOG_LEVEL/)).toBeNull();
});

// ---------- Leaving with unsaved changes ----------

test('leaving the settings with unsaved changes asks first; Cancel stays, Discard goes', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const days = await type(user, await system(), DAYS, '21');

  go('#/live');

  const dialog = await screen.findByRole('dialog', { name: 'Discard unsaved changes?' });
  expect(window.location.hash).toBe('#/settings/system');
  expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(days).toHaveValue(21);

  go('#/live');
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Discard changes' }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  expect(patches(calls)).toEqual([]);
});

test('moving between settings sections keeps the edits and does not ask', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  await type(user, await system(), DAYS, '21');

  go('#/settings/recording');
  await recording();

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
});

// ---------- Cameras ----------

async function openCamera(user: User, name: string) {
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name }));
  const panel = await screen.findByRole('complementary', { name });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  return { panel, form };
}

test('a camera that follows a global Events only shows the hold window it follows', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'recording.mode': 'events_only', 'events.hold_window': 900 },
  });
  window.location.hash = '#/settings/cameras';
  renderSettings(undefined, box);
  const { form } = await openCamera(user, 'Gate');

  expect(
    within(within(form).getByRole('radiogroup', { name: 'Recording mode' })).getByRole('radio', {
      name: 'Events only',
    }),
  ).toBeChecked();
  expect(within(form).getByRole('spinbutton', { name: 'Keep other footage for' })).toHaveValue(15);
});

test('one camera is set to Events only on its own, with its hold window shown', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings();
  const { panel, form } = await openCamera(user, 'Gate');
  const mode = within(form).getByRole('radiogroup', { name: 'Recording mode' });

  await user.click(within(mode).getByRole('radio', { name: 'Events only' }));
  expect(within(form).getByRole('spinbutton', { name: 'Keep other footage for' })).toHaveValue(10);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"recording.mode":"events_only"},"revision":1}',
  );
});

test('a camera row opens a docked panel on its facts; the page stays usable', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  expect((await within(table).findAllByText('Online')).length).toBeGreaterThan(0);
  expect(within(table).getByText('Unreachable')).toBeInTheDocument();

  await user.click(await within(table).findByRole('button', { name: 'Gate' }));

  expect(window.location.hash).toBe('#/settings/cameras/gate');
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  expect(within(panel).getByRole('heading', { name: 'Gate' })).toHaveFocus();
  expect(within(panel).getByRole('tab', { name: 'Overview' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  expect(within(panel).getByText('Bullet 4K')).toBeInTheDocument();
  expect(table.closest('[inert]')).toBeNull();
});

test('in the camera panel an inherited row says nothing; an override says so and links back', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings();
  const { panel, form } = await openCamera(user, 'Gate');

  expect(within(panel).getByText(/None set for this camera\./)).toBeVisible();
  expect(
    within(panel).getByRole('button', { name: 'More about Set for this camera' }),
  ).toHaveAccessibleDescription(
    'A dot marks a value set for this camera; the rest follow the global settings.',
  );
  const days = within(form).getByRole('spinbutton', { name: VOLUME });
  expect(days).toHaveAccessibleDescription(
    expect.stringContaining('Follows the global setting: 100 %.'),
  );
  expect(within(form).queryByText(/Inherits/)).not.toBeInTheDocument();
  expect(within(form).queryByText('Set for this camera')).not.toBeInTheDocument();
  expect(within(form).queryByRole('spinbutton', { name: 'Segment length' })).toBeNull();

  await type(user, form, VOLUME, '7');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"audio.talk_volume":7},"revision":1}',
  );
  expect(await within(form).findByText(/Set for this camera/)).toBeInTheDocument();
  expect(await within(panel).findByRole('status')).toHaveTextContent(/^Saved for this camera at /);
  expect(within(panel).getByText(/1 set for this camera/)).toBeInTheDocument();

  await user.click(getResetButton(form, VOLUME, 'Use the global value for Talk volume: 100 %'));
  expect(days).toHaveValue(100);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"inherit":["audio.talk_volume"],"revision":2}',
  );
  await waitFor(() => {
    expect(within(form).queryByText(/Set for this camera/)).not.toBeInTheDocument();
  });
});

test("a row of the camera's Notifications tab, pressed with a staged break, asks before it leaves", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { panel } = await openCamera(user, 'Gate');
  await user.click(within(panel).getByRole('tab', { name: 'Notifications' }));
  const form = await within(panel).findByRole('form', { name: 'Gate notifications' });
  await type(user, form, 'Break between pushes', '5');
  const before = window.location.hash;

  const box = await within(panel).findByRole('list', { name: 'Bullseye' });
  await user.click(within(box).getByRole('button', { name: /^Camera offline/ }));

  const dialog = await screen.findByRole('dialog', { name: 'Discard changes to Gate?' });
  expect(window.location.hash).toBe(before);
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(within(form).getByRole('spinbutton', { name: 'Break between pushes' })).toHaveValue(5);
});

test("the break row is on the camera's Notifications tab: it writes the override and reset returns to inherited", async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings();
  const { panel, form: settings } = await openCamera(user, 'Gate');
  // Not on Settings: one place for it.
  expect(
    within(settings).queryByRole('spinbutton', { name: 'Break between pushes' }),
  ).not.toBeInTheDocument();
  await user.click(within(panel).getByRole('tab', { name: 'Notifications' }));
  const form = await within(panel).findByRole('form', { name: 'Gate notifications' });
  const label = 'Break between pushes';
  const field = within(form).getByRole('spinbutton', { name: label });
  expect(field).toHaveAccessibleDescription(
    expect.stringContaining('Follows the global setting: 1 min.'),
  );

  await type(user, form, label, '5');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"notifications.break_time":300},"revision":1}',
  );
  // The rows' own announcer is a status too: the save bar's is the one that says it.
  await waitFor(() => {
    expect(
      within(panel)
        .getAllByRole('status')
        .some((one) => /^Saved for this camera at /.test(one.textContent)),
    ).toBe(true);
  });

  await user.click(
    getResetButton(form, label, 'Use the global value for Break between pushes: 1 min'),
  );
  expect(within(form).getByRole('spinbutton', { name: label })).toHaveValue(1);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"inherit":["notifications.break_time"],"revision":2}',
  );
  await waitFor(() => {
    expect(within(form).getByRole('spinbutton', { name: label })).toHaveAccessibleDescription(
      expect.stringContaining('Follows the global setting: 1 min.'),
    );
  });
});

test('the camera panel closes on Escape and gives the focus back to its row', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  const gate = await within(table).findByRole('button', { name: 'Gate' });
  await user.click(gate);
  await screen.findByRole('complementary', { name: 'Gate' });

  await user.keyboard('{Escape}');

  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: 'Gate' })).not.toBeInTheDocument();
  });
  expect(window.location.hash).toBe('#/settings/cameras');
  await waitFor(() => {
    expect(gate).toHaveFocus();
  });
});

test('another row swaps the panel; with unsaved edits it asks first', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { form } = await openCamera(user, 'Gate');
  await type(user, form, VOLUME, '7');
  const table = screen.getByRole('table', { name: 'Cameras' });

  await user.click(within(table).getByRole('button', { name: 'Yard' }));

  const dialog = await screen.findByRole('dialog', { name: 'Discard changes to Gate?' });
  expect(window.location.hash).toBe('#/settings/cameras/gate');
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(within(form).getByRole('spinbutton', { name: VOLUME })).toHaveValue(7);

  await user.click(within(table).getByRole('button', { name: 'Yard' }));
  await user.click(
    within(await screen.findByRole('dialog')).getByRole('button', { name: 'Discard changes' }),
  );
  expect(await screen.findByRole('complementary', { name: 'Yard' })).toBeInTheDocument();
  expect(window.location.hash).toBe('#/settings/cameras/yard');
});

test('closing the panel with unsaved edits asks first', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { panel, form } = await openCamera(user, 'Gate');
  await type(user, form, VOLUME, '7');

  await user.click(within(panel).getByRole('button', { name: 'Close' }));

  const dialog = await screen.findByRole('dialog', { name: 'Discard changes to Gate?' });
  await user.click(within(dialog).getByRole('button', { name: 'Discard changes' }));
  await waitFor(() => {
    expect(screen.queryByRole('complementary', { name: 'Gate' })).not.toBeInTheDocument();
  });
  // One question only: the page did not ask again.
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

// ---------- Announcements, on fake timers ----------

test('a save is only read out, in a hidden status region, each time; no toast shows it', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  await type(user, form, DAYS, '14');
  await save(user);

  const said = await screen.findByText('Settings saved');
  expect(said).toHaveAttribute('role', 'status');
  expect(said).toHaveClass('sr-only');
  expect(document.querySelector('[data-toasts]')).toBeNull();

  // A second save is said in the same region (emptied first, so that it is read out again).
  await type(user, form, DAYS, '15');
  await save(user);
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  });
  await waitFor(() => {
    expect(said).toHaveTextContent('Settings saved');
  });
});

// ---------- Fix round 2 ----------

test('after Save the focus goes to the first saved field, not to the body', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '14');

  await save(user);
  await screen.findByText('Settings saved');

  await waitFor(() => {
    expect(document.activeElement).not.toBe(document.body);
  });
  expect(days).toHaveFocus();
});

test('after Discard the focus goes to the first discarded field, and the notice goes too', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? refusal('logs.event_days', 'Shorter than the high quality days of this camera.', 'gate')
      : undefined,
  );
  const days = await type(user, await system(), DAYS, '3');
  await save(user);
  await within(alertRegion()).findByText(/Gate: Shorter/);

  await user.click(screen.getByRole('button', { name: 'Discard' }));

  expect(alertRegion()).toBeEmptyDOMElement();
  await waitFor(() => {
    expect(days).toHaveFocus();
  });
});

test('after Reset the focus goes to the field it reset', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  renderSettings();
  const form = await system();
  const days = await type(user, form, DAYS, '14');
  await save(user);
  await screen.findByText('Settings saved');

  await user.click(getResetButton(form, DAYS));

  await waitFor(() => {
    expect(days).toHaveFocus();
  });
  expect(days).toHaveValue(90);
});

test('after a save in the camera panel the focus stays in the panel', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { panel, form } = await openCamera(user, 'Gate');
  await type(user, form, VOLUME, '7');

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(form).findByText(/Set for this camera/);

  await waitFor(() => {
    expect(document.activeElement).not.toBe(document.body);
  });
  expect(panel).toContainElement(document.activeElement as HTMLElement);
});

test('the panel summary says none when nothing is set for the camera', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { panel } = await openCamera(user, 'Gate');
  expect(
    within(panel).getByText(
      'A dot marks a value set for this camera; the rest follow the global settings.',
    ),
  ).toBeInTheDocument();
  expect(within(panel).getByText(/None set for this camera\./)).toBeInTheDocument();
});

test('resetting a camera’s own longest event shows the global value in its own unit', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const { panel, form } = await openCamera(user, 'Gate');

  await type(user, form, 'Longest event', '2');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved/);
  await user.click(getResetButton(form, 'Longest event'));

  expect(within(form).getByRole('spinbutton', { name: 'Longest event' })).toHaveValue(10);
  expect(within(form).getByRole('combobox', { name: 'Longest event unit' })).toHaveTextContent(
    'min',
  );
});

test('the longest event steps from 1 min down to 59 sec and from 59 sec up to 1 min', async () => {
  const user = userEvent.setup();
  renderSettings();
  go('#/settings/recording');
  const form = await recording();
  await type(user, form, 'Longest event', '1');
  const down = within(form).getByRole('button', { name: 'Decrease Longest event' });
  expect(down).toBeEnabled();

  await user.click(down);
  expect(within(form).getByRole('spinbutton', { name: 'Longest event' })).toHaveValue(59);
  expect(within(form).getByRole('combobox', { name: 'Longest event unit' })).toHaveTextContent(
    'sec',
  );

  await user.click(within(form).getByRole('button', { name: 'Increase Longest event' }));
  expect(within(form).getByRole('spinbutton', { name: 'Longest event' })).toHaveValue(1);
  expect(within(form).getByRole('combobox', { name: 'Longest event unit' })).toHaveTextContent(
    'min',
  );
});
