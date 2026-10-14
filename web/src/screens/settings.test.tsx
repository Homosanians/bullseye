import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { PROBLEM_VALIDATION, type Health } from '../api/types';
import { applyThemeChoice } from '../theme';
import { Settings } from './Settings';

const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ status, title: 'x', ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } });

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
  box: MockControlPlane = createMockControlPlane(),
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

const retention = () => screen.findByRole('form', { name: 'Retention' });
const storage = () => screen.findByRole('form', { name: 'Storage' });
const recording = () => screen.findByRole('form', { name: 'Recording' });
const DAYS = 'Total days';
const PERCENT = 'Space limit (% of the disk)';

async function type(
  user: ReturnType<typeof userEvent.setup>,
  form: HTMLElement,
  label: string,
  text: string,
) {
  const field = within(form).getByRole('spinbutton', { name: label });
  await user.clear(field);
  if (text !== '') await user.type(field, text);
  return field;
}

const save = (user: ReturnType<typeof userEvent.setup>, form: HTMLElement) =>
  user.click(within(form).getByRole('button', { name: 'Save' }));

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
    'Notifications',
    'Users & Access',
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

test('the bare settings address shows General, marked in the menu (the phone shows the menu page)', async () => {
  window.location.hash = '#/settings';
  renderSettings();
  const menu = screen.getByRole('navigation', { name: 'Settings' });
  expect(within(menu).getByRole('link', { current: 'page' })).toHaveTextContent('General');
  expect(await screen.findByRole('form', { name: 'General' })).toBeInTheDocument();
});

test('a section without a server part says so instead of a broken page', async () => {
  window.location.hash = '#/settings/notifications';
  renderSettings();
  expect(await screen.findByText(/come in a later version of Bullseye/)).toBeInTheDocument();
  go('#/settings/users');
  expect(screen.getByText(/More users, roles and API tokens come in a later/)).toBeInTheDocument();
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

// ---------- Ported from Task 35: values, sources, saving ----------

test('the numbers are shown with where they come from and what the box really has', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings();

  const form = await storage();
  expect(within(form).getByRole('spinbutton', { name: PERCENT })).toHaveValue(90);
  expect(within(form).getAllByText('Default').length).toBeGreaterThan(0);
  expect(
    await screen.findByText(/1\.2 TB of 3\.6 TB used \(the space limit\)/),
  ).toBeInTheDocument();
  expect(screen.getByText('The space limit holds about 41 days of footage.')).toBeInTheDocument();
  expect(screen.getByText('Storage is within its limit')).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
  go('#/settings/storage/retention');
  expect(within(await retention()).getByRole('spinbutton', { name: DAYS })).toHaveValue(30);
});

test('a change is saved, only what changed is sent with its revision, and the source becomes this layer', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  await type(user, form, DAYS, '14');

  await save(user, form);

  expect(await within(screen.getByRole('status', { name: '' })).findByText('Settings saved'));
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.total_days":14},"revision":1}',
  );
  expect(within(form).getByText('Set here')).toBeInTheDocument();
  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(calls.filter((call) => call === 'GET api/v1/health')).toHaveLength(2);
});

test('a total age the space cannot hold is warned about once saved', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();
  await type(user, form, DAYS, '60');
  await save(user, form);
  await screen.findByText('Settings saved');

  go('#/settings/storage');
  expect(await screen.findByText(/That is fewer than the 60 days asked for/)).toBeInTheDocument();
  expect(screen.getByText('The space limit holds fewer days than asked for')).toBeInTheDocument();
});

test('a value the server refuses is shown at its field, takes the focus, and nothing else changes', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();
  const days = await type(user, form, DAYS, '0');

  await save(user, form);

  const message = await within(form).findByText('Must be between 1 and 100000 days.');
  expect(days).toHaveAttribute('aria-invalid', 'true');
  expect(days).toHaveAccessibleDescription(expect.stringContaining(message.textContent));
  expect(days).toHaveFocus();
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
});

test('a refusal about a camera is listed with the camera, not at the field', async () => {
  const user = userEvent.setup();
  renderSettings((method, path) =>
    method === 'PATCH' && path === 'settings'
      ? problem(422, {
          type: PROBLEM_VALIDATION,
          title: 'A setting cannot be saved',
          errors: [
            {
              path: 'retention.total_days',
              message: 'Shorter than the high quality days of this camera.',
              cameraId: 'gate',
            },
          ],
        })
      : undefined,
  );
  const form = await retention();
  await type(user, form, DAYS, '3');

  await save(user, form);

  const alert = within(form).getByRole('alert');
  expect(
    await within(alert).findByText(/Gate: Shorter than the high quality days/),
  ).toBeInTheDocument();
  expect(within(form).getByRole('spinbutton', { name: DAYS })).not.toHaveAttribute('aria-invalid');
});

test('resetting a setting returns it to inheriting and shows the default again', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const days = await type(user, form, DAYS, '14');
  await save(user, form);
  await screen.findByText('Settings saved');

  await user.click(within(form).getByRole('button', { name: 'Reset “Total days” to the default' }));

  expect(calls).toContain(
    'PATCH api/v1/settings {"inherit":["retention.total_days"],"revision":2}',
  );
  await waitFor(() => {
    expect(days).toHaveValue(30);
  });
  expect(within(form).queryByText('Set here')).not.toBeInTheDocument();
});

test('an empty field cannot be saved', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await retention();

  await type(user, form, DAYS, '');

  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('stored settings that cannot be read are shown, and discarding them is its own choice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  const form = await retention();
  await type(user, form, DAYS, '14');

  await save(user, form);

  const alert = within(form).getByRole('alert');
  await within(alert).findByText(/Some stored settings cannot be read/);
  expect(alert).not.toHaveTextContent('14');
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
  expect(calls.filter((call) => call.startsWith('PATCH'))).toHaveLength(1);

  await user.click(
    within(alert).getByRole('button', { name: 'Save and discard the unreadable parts' }),
  );

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.total_days":14},"revision":1,"discardUnreadable":true}',
  );
  expect(
    screen.queryByRole('button', { name: 'Save and discard the unreadable parts' }),
  ).not.toBeInTheDocument();
});

test('the choice to discard can be declined: the edit stays and the focus goes to the first field', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  const form = await retention();
  const days = await type(user, form, DAYS, '14');
  await save(user, form);

  await user.click(await within(form).findByRole('button', { name: 'Keep them' }));

  expect(screen.queryByRole('button', { name: 'Keep them' })).not.toBeInTheDocument();
  expect(days).toHaveValue(14);
  expect(days).toHaveFocus();
  expect(calls.filter((call) => call.startsWith('PATCH'))).toHaveLength(1);
});

test('a save made from old settings is refused whole, and the current ones can be loaded', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderSettings(undefined, box);
  await type(user, await retention(), DAYS, '14');
  // Someone else saves first.
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.total_days': 21 },
  });

  await save(user, await retention());

  const alert = within(await retention()).getByRole('alert');
  await within(alert).findByText(/The settings were changed by someone else/);
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();

  await user.click(within(alert).getByRole('button', { name: 'Load the current settings' }));

  const days = within(await retention()).getByRole('spinbutton', { name: DAYS });
  expect(days).toHaveValue(21);
  expect(days).toHaveFocus();
  expect(within(await retention()).getByRole('alert')).toBeEmptyDOMElement();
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
  renderSettings();
  const form = await retention();
  const days = await type(user, form, DAYS, '0');
  await save(user, form);
  await within(form).findByText('Must be between 1 and 100000 days.');

  await user.type(days, '5');

  expect(days).not.toHaveAttribute('aria-invalid');
  expect(screen.queryByText('Must be between 1 and 100000 days.')).not.toBeInTheDocument();
});

test('resetting one setting keeps what was typed in another', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  renderSettings();
  const form = await recording();
  await type(user, form, 'Pre-roll', '8');
  await save(user, form);
  await screen.findByText('Settings saved');
  const post = await type(user, form, 'Post-roll', '20');

  await user.click(within(form).getByRole('button', { name: 'Reset “Pre-roll” to the default' }));

  await waitFor(() => {
    expect(within(form).getByRole('spinbutton', { name: 'Pre-roll' })).toHaveValue(5);
  });
  expect(post).toHaveValue(20);
  expect(within(form).getByRole('button', { name: 'Save' })).toBeEnabled();
});

const withHealth = (reachDays: number, totalDays: number) => (method: string, path: string) =>
  method === 'GET' && path === 'health'
    ? json({
        status: 'ok',
        alerts: [],
        storage: { limitBytes: 1e12, usedBytes: 5e11, filesystemBytes: 2e12, reachDays, totalDays },
      })
    : undefined;

test('no warning is shown when the space limit holds exactly the days asked for', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings(withHealth(30, 30));

  expect(await screen.findByText(/The space limit holds about 30 days/)).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
});

test('the space limit takes a fraction and the days have no invented ceiling', async () => {
  window.location.hash = '#/settings/storage';
  renderSettings();

  const percent = within(await storage()).getByRole('spinbutton', { name: PERCENT });
  expect(percent).toHaveAttribute('step', 'any');
  expect(percent).toHaveAttribute('inputmode', 'decimal');
  go('#/settings/storage/retention');
  expect(within(await retention()).getByRole('spinbutton', { name: DAYS })).not.toHaveAttribute(
    'max',
  );
});

test('stored settings that cannot be read are warned about before any edit', async () => {
  const box = createMockControlPlane();
  box.corruptSettings();
  renderSettings(undefined, box);

  const form = await retention();
  expect(
    within(form).getByText(/Some stored settings cannot be read, so a value below/),
  ).toBeInTheDocument();
  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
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

  await save(user, form);
  await screen.findByText('Settings saved');

  await waitFor(() => {
    expect(screen.queryByText(/holds about 41 days/)).not.toBeInTheDocument();
  });
  expect(screen.getByText('The storage figures cannot be read right now.')).toBeInTheDocument();
});

test('the notice is announced as an alert, and the focus goes to its first button, not to it', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  renderSettings(undefined, box);
  const form = await retention();
  await type(user, form, DAYS, '14');

  await save(user, form);

  const button = await screen.findByRole('button', {
    name: 'Save and discard the unreadable parts',
  });
  expect(button).toHaveFocus();
  expect(within(form).getByRole('alert')).not.toHaveAttribute('tabindex');
});

// ---------- Storage & Retention ----------

test('the high/low quality switch reveals the high-quality days, which the server holds to the total', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  expect(within(form).queryByRole('spinbutton', { name: 'High-quality days' })).toBeNull();

  await user.click(within(form).getByRole('switch', { name: 'High quality for fewer days' }));
  const high = await type(user, form, 'High-quality days', '31');
  expect(high).toHaveAttribute('max', '30');
  await save(user, form);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.tiered":true,"retention.high_quality_days":31},"revision":1}',
  );
  expect(
    await within(form).findByText('The high-quality days must not be more than the total days.'),
  ).toBeInTheDocument();
  expect(high).toHaveFocus();
});

test('event footage is the same as the total until it is given its own number', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const form = await retention();
  const pair = within(form).getByRole('radiogroup', { name: 'Event footage' });
  expect(within(pair).getByRole('radio', { name: 'Same as total days' })).toBeChecked();

  await user.click(within(pair).getByRole('radio', { name: 'Its own number of days' }));
  await type(user, form, 'Event days', '90');
  await save(user, form);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.event_days":90},"revision":1}',
  );
  await screen.findByText('Settings saved');

  await user.click(within(pair).getByRole('radio', { name: 'Same as total days' }));
  await save(user, form);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.event_days":null},"revision":2}',
  );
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
  await save(user, form);
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.space_limit_bytes":2000000000000},"revision":1}',
  );
  await screen.findByText('Settings saved');
  expect(await screen.findByText(/1\.2 TB of 2 TB used/)).toBeInTheDocument();

  await user.click(within(form).getByRole('radio', { name: 'Share of the disk' }));
  await save(user, form);
  expect(calls).toContain(
    'PATCH api/v1/settings {"inherit":["storage.space_limit_bytes"],"revision":2}',
  );
});

test('the slow-disk priority is one of three, with its source', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/storage';
  const { calls } = renderSettings();
  const form = await storage();
  const group = within(form).getByRole('radiogroup', { name: 'When the disk is too slow' });

  await user.click(within(group).getByRole('radio', { name: 'Equal' }));
  await save(user, form);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"storage.slow_disk_priority":"equal"},"revision":1}',
  );
});

test('only the settings the server lists are shown', async () => {
  window.location.hash = '#/settings/recording';
  const box = createMockControlPlane();
  renderSettings((method, path) => {
    if (method !== 'GET' || path !== 'settings') return undefined;
    return undefined;
  }, box);
  const full = await recording();
  expect(within(full).getByRole('spinbutton', { name: 'Segment length' })).toBeInTheDocument();
});

test('a setting the server does not list has no row', async () => {
  window.location.hash = '#/settings/recording';
  const box = createMockControlPlane();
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

test('the recording mode is a segmented choice; Events only reveals the hold window', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  const { calls } = renderSettings();
  const form = await recording();
  const mode = within(form).getByRole('radiogroup', { name: 'Recording mode' });
  expect(within(mode).getByRole('radio', { name: 'Always' })).toBeChecked();
  expect(within(form).queryByRole('spinbutton', { name: 'Hold unprotected footage' })).toBeNull();

  await user.click(within(mode).getByRole('radio', { name: 'Events only' }));
  expect(within(form).getByRole('spinbutton', { name: 'Hold unprotected footage' })).toHaveValue(
    600,
  );
  await save(user, form);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"recording.mode":"events_only"},"revision":1}',
  );
});

test('counted events: a source with only some kinds sends one entry per kind', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/recording';
  const { calls } = renderSettings();
  const form = await recording();
  const events = within(form).getByRole('group', { name: 'Events that count' });
  expect(within(events).getByRole('checkbox', { name: 'Server detections' })).toBeChecked();
  expect(within(events).getByRole('checkbox', { name: 'Server motion' })).not.toBeChecked();

  const kinds = within(events).getByRole('radiogroup', { name: 'Kinds of Server detections' });
  await user.click(within(kinds).getByRole('radio', { name: 'Only these kinds' }));
  expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
  await user.type(
    within(events).getByRole('textbox', { name: 'Kinds counted for Server detections' }),
    'person{Enter}vehicle{Enter}',
  );
  await save(user, form);

  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"events.counted":[{"source":"onvif_profile_m"},{"source":"server_analytics","kind":"person"},{"source":"server_analytics","kind":"vehicle"}]},"revision":1}',
  );
});

// ---------- General ----------

test('General follows the long list: the theme is kept in this browser, Advanced holds the Labs settings', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/general';
  renderSettings();
  const theme = await screen.findByRole('radiogroup', { name: 'Theme' });

  await user.click(within(theme).getByRole('radio', { name: 'Dark' }));
  expect(document.documentElement).toHaveAttribute('data-theme', 'dark');

  const form = await screen.findByRole('form', { name: 'General' });
  expect(within(form).getByRole('heading', { name: 'Advanced' })).toBeInTheDocument();
  expect(within(form).getAllByText('Labs')).toHaveLength(2);
  expect(within(form).getByRole('combobox', { name: 'Jurisdiction preset' })).toHaveValue('none');
  expect(within(form).getByRole('checkbox', { name: 'Recognize faces' })).not.toBeChecked();
});

// ---------- System ----------

test('System lists the alerts with their severity and says log rules are set at start', async () => {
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

  const table = await screen.findByRole('table', { name: 'Alerts' });
  expect(await within(table).findByText('The disk is too slow for the main stream.')).toBeVisible();
  expect(within(table).getByRole('img', { name: 'Severity: Warning, 3 of 4' })).toBeInTheDocument();
  expect(within(table).getByText('5 minutes ago')).toBeInTheDocument();
  expect(await within(table).findByText('Gate')).toBeInTheDocument();
  expect(screen.getByText('Something needs attention')).toBeInTheDocument();
  expect(screen.getByText('Set when Bullseye starts (BULLSEYE_LOG_LEVEL).')).toBeInTheDocument();
});

// ---------- Cameras ----------

test('a camera row opens its panel with what it inherits; an override is saved to the camera', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  const { calls } = renderSettings();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  const gate = await within(table).findByRole('button', { name: 'Gate' });
  expect(within(table).getAllByText('Online').length).toBeGreaterThan(0);
  expect(within(table).getByText('Offline')).toBeInTheDocument();

  await user.click(gate);

  expect(window.location.hash).toBe('#/settings/cameras/gate');
  const panel = await screen.findByRole('dialog', { name: 'Gate' });
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });
  expect(within(form).getByText('Inherits: 30 days')).toBeInTheDocument();
  expect(within(form).queryByRole('spinbutton', { name: 'Segment length' })).toBeNull();

  await type(user, form, DAYS, '7');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.total_days":7},"revision":1}',
  );
  expect(await within(form).findByText('Set for this camera')).toBeInTheDocument();
  // The panel announces the save in a status region of its own; the page behind is inert.
  expect(await within(panel).findByRole('status')).toHaveTextContent(/^Saved for this camera at /);
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();

  await user.click(within(form).getByRole('button', { name: 'Reset “Total days” to inherit' }));
  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"inherit":["retention.total_days"],"revision":2}',
  );
  expect(await within(form).findByText('Inherits: 30 days')).toBeInTheDocument();
});

test('the camera panel closes on Escape and gives the focus back to its row', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/cameras';
  renderSettings();
  const gate = await within(await screen.findByRole('table', { name: 'Cameras' })).findByRole(
    'button',
    { name: 'Gate' },
  );
  await user.click(gate);
  const panel = await screen.findByRole('dialog', { name: 'Gate' });
  expect(within(panel).getByRole('tab', { name: 'Settings' })).toHaveFocus();
  await user.click(within(panel).getByRole('tab', { name: 'Overview' }));
  expect(within(panel).getByText('Bullet 4K')).toBeInTheDocument();

  await user.keyboard('{Escape}');

  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(window.location.hash).toBe('#/settings/cameras');
  expect(gate).toHaveFocus();
});

test('event days on a camera: "same as total" is unset for the camera, reset is inherit', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.event_days': 60 },
  });
  window.location.hash = '#/settings/cameras/gate';
  const { calls } = renderSettings(undefined, box);
  const panel = await screen.findByRole('dialog', { name: 'Gate' });
  const form = await within(panel).findByRole('form', { name: 'Gate settings' });
  expect(within(form).getByText('Inherits: 60 days')).toBeInTheDocument();
  const pair = within(form).getByRole('radiogroup', { name: 'Event footage' });

  await user.click(within(pair).getByRole('radio', { name: 'Same as total days' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"values":{"retention.event_days":null},"revision":1}',
  );
  await user.click(
    await within(form).findByRole('button', { name: 'Reset “Event footage” to inherit' }),
  );
  expect(calls).toContain(
    'PATCH api/v1/devices/gate/settings {"inherit":["retention.event_days"],"revision":2}',
  );
});

// ---------- Announcements, on fake timers ----------

test('the saved toast is announced in the status region and goes after four seconds', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
    renderSettings();
    const form = await retention();
    await type(user, form, DAYS, '14');
    await save(user, form);

    const region = (await screen.findByText('Settings saved')).closest('[role="status"]');
    expect(region).toHaveAttribute('data-toasts');
    act(() => {
      vi.advanceTimersByTime(4100);
    });
    expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
  } finally {
    vi.useRealTimers();
  }
});
