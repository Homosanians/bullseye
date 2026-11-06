import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { PERMISSIONS, type Me } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { AREAS } from '../areas';
import { Events } from '../events/Events';
import { ArmSwitch } from './ArmSwitch';
import { keepSeed } from './ruleDraft';
import { ruleWords } from './ruleWords';

vi.setConfig({ testTimeout: 20_000 });

const VIEWER: Me = {
  ...ADMIN_ME,
  id: 'ann',
  name: 'Ann',
  isAdmin: false,
  level: 'viewOnly',
  permissions: PERMISSIONS.filter((one) => one !== 'editDeviceSettings'),
};

const AREA = AREAS.find((area) => area.id === 'events');

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
});

afterEach(() => {
  window.location.hash = '';
});

function show(path: string, me: Me = ADMIN_ME) {
  const box = createMockControlPlane();
  const asked: { method: string; url: string; body: unknown }[] = [];
  const fetch: Fetch = (input, init) => {
    const body: unknown = JSON.parse(typeof init?.body === 'string' ? init.body : 'null');
    asked.push({ method: init?.method ?? 'GET', url: input, body });
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  if (!AREA) throw new Error('no Events area');
  const view = render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <LiveSocketContext value={fakeSockets().create}>
          <Events area={AREA} path={path} />
        </LiveSocketContext>
      </AsAdmin>
    </ApiContext>,
  );
  return { ...view, api, asked, user: userEvent.setup() };
}

test('a viewer sees the events and no rules tab', async () => {
  show('rules', VIEWER);
  // The Events tab alone: its list picker, whatever the address says.
  expect(await screen.findByRole('combobox', { name: 'Show' })).toBeInTheDocument();
  expect(screen.queryByRole('tab', { name: 'Rules' })).toBeNull();
  expect(screen.queryByRole('list', { name: 'Alert rules' })).toBeNull();
});

test('the rules list says each rule in words', async () => {
  show('rules');
  expect(screen.getByRole('tab', { name: 'Rules', selected: true })).toBeInTheDocument();
  const list = await screen.findByRole('list', { name: 'Alert rules' });
  const rows = await within(list).findAllByTestId('rule-row');
  expect(rows.length).toBeGreaterThanOrEqual(3);
  const gate = rows.find((row) => within(row).queryByRole('link', { name: 'Gate' }) !== null);
  expect(gate).toBeDefined();
  if (!gate) return;
  expect(within(gate).getByTestId('rule-summary')).toHaveTextContent(
    'Person enters Gate, on 1 camera',
  );
  expect(gate).toHaveTextContent(/Normal · Pushes · \d+ today/);
  expect(within(gate).getByRole('switch', { name: 'Gate on' })).toBeChecked();
  expect(within(gate).getByRole('link', { name: 'Gate' })).toHaveAttribute(
    'href',
    '#/events/rules/rule-gate',
  );
});

test('the built-in rule cannot be deleted and links to event types', async () => {
  const { user } = show('rules');
  const list = await screen.findByRole('list', { name: 'Alert rules' });
  await within(list).findAllByTestId('rule-row');
  const builtin = within(list)
    .getAllByTestId('rule-row')
    .find(
      (row) => within(row).queryByRole('link', { name: 'Camera events ticked Alert' }) !== null,
    );
  if (!builtin) throw new Error('no built-in rule');
  expect(within(builtin).getByRole('link', { name: 'Event types' })).toHaveAttribute(
    'href',
    '#/settings/events',
  );
  await user.click(
    within(builtin).getByRole('button', { name: 'More for Camera events ticked Alert' }),
  );
  const menu = await screen.findByRole('menu', { name: 'Camera events ticked Alert' });
  expect(within(menu).queryByRole('menuitem', { name: 'Delete' })).toBeNull();
  expect(within(menu).getByRole('menuitem', { name: 'Edit' })).toBeInTheDocument();
  await user.keyboard('{Escape}');

  // Any other rule may be deleted.
  await user.click(within(list).getByRole('button', { name: 'More for Gate' }));
  expect(
    within(await screen.findByRole('menu', { name: 'Gate' })).getByRole('menuitem', {
      name: 'Delete',
    }),
  ).toBeInTheDocument();
});

test('the editor previews before save', async () => {
  const { asked, user } = show('rules/new');
  const preview = await screen.findByTestId('rule-preview');
  await waitFor(() => {
    expect(preview).toHaveTextContent(
      /^This rule would have matched [\d,]+ times? in the last 24 h$/,
    );
  });
  // Nothing is saved yet: the preview asked, no rule was written.
  expect(asked.some((one) => one.url.includes('alert-rules/preview'))).toBe(true);
  expect(asked.some((one) => one.method === 'POST' && /alert-rules$/.test(one.url))).toBe(false);
  expect(screen.getByTestId('rule-words')).toHaveTextContent(
    'Any object seen anywhere, on every camera',
  );

  // A change asks again, with the change.
  const before = asked.filter((one) => one.url.includes('alert-rules/preview')).length;
  const labels = screen.getByRole('region', { name: 'Labels' });
  await user.click(within(labels).getByRole('checkbox', { name: 'Person' }));
  await waitFor(() => {
    expect(asked.filter((one) => one.url.includes('alert-rules/preview')).length).toBeGreaterThan(
      before,
    );
  });
  const last = asked.filter((one) => one.url.includes('alert-rules/preview')).at(-1);
  expect(last?.body).toMatchObject({ conditions: { labels: { include: ['person'] } } });
  expect(screen.getByTestId('rule-words')).toHaveTextContent('Person seen anywhere');

  // Saved with a name, it goes to the list.
  await user.type(screen.getByRole('textbox', { name: 'Name' }), 'Front door people');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events/rules');
  });
  const posted = asked.find((one) => one.method === 'POST' && /alert-rules$/.test(one.url));
  expect(posted?.body).toMatchObject({ name: 'Front door people', push: false });
});

test('stays reveals the seconds from 5 to 600', async () => {
  const { user } = show('rules/new');
  await screen.findByTestId('rule-preview');
  expect(screen.queryByRole('spinbutton', { name: 'For at least' })).toBeNull();
  await user.click(screen.getByRole('radio', { name: 'Stays' }));
  const seconds = screen.getByRole('spinbutton', { name: 'For at least' });
  expect(seconds).toHaveValue(30);
  expect(seconds).toHaveAttribute('min', '5');
  expect(seconds).toHaveAttribute('max', '600');
  await user.click(screen.getByRole('radio', { name: 'Enters' }));
  expect(screen.queryByRole('spinbutton', { name: 'For at least' })).toBeNull();
});

test('the away option shows only for a ptz camera', async () => {
  const { user } = show('rules/new');
  // Every camera, Yard among them, which has PTZ.
  const away = 'Alert on the whole picture while away from home';
  expect(await screen.findByRole('switch', { name: away })).not.toBeChecked();
  // Gate alone has none.
  const cameras = await screen.findByRole('region', { name: 'Cameras' });
  await user.click(within(cameras).getByRole('checkbox', { name: 'Gate' }));
  await waitFor(() => {
    expect(screen.queryByRole('switch', { name: away })).toBeNull();
  });
  await user.click(within(cameras).getByRole('checkbox', { name: 'Yard' }));
  expect(await screen.findByRole('switch', { name: away })).toBeInTheDocument();
});

test('make this an alert rule fills the editor from the view', async () => {
  const first = show('');
  const user = first.user;
  // Detections, a person filter: "Make this an alert rule" from the view menu.
  await user.click(await screen.findByRole('combobox', { name: 'Show' }));
  await user.click(await screen.findByRole('option', { name: 'Detections' }));
  await user.click(screen.getByRole('button', { name: 'Filter' }));
  const sheet = await screen.findByRole('dialog', { name: 'Filter' });
  await user.click(
    within(within(sheet).getByRole('region', { name: 'Labels' })).getByRole('checkbox', {
      name: 'Person',
    }),
  );
  await user.click(within(sheet).getByRole('button', { name: 'Done' }));
  await user.click(screen.getByRole('button', { name: 'View' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Make this an alert rule' }));
  expect(window.location.hash).toBe('#/events/rules/new');
  first.unmount();

  show('rules/new');
  const labels = await screen.findByRole('region', { name: 'Labels' });
  expect(within(labels).getByRole('checkbox', { name: 'Person' })).toBeChecked();
  expect(screen.getByTestId('rule-words')).toHaveTextContent('Person seen anywhere');
});

test('a seed names the rule after its view', async () => {
  keepSeed({ name: 'Street people', filter: { labels: { include: ['person'], leaveOut: [] } } });
  show('rules/new');
  expect(await screen.findByRole('textbox', { name: 'Name' })).toHaveValue('Street people');
});

test('the armed switch is in the top bar and on the phone and says armed only rules are quiet', async () => {
  // The top bar and More hold this one switch (App.layout.test).
  const box = createMockControlPlane();
  const api = createApiClient({ fetch: box.fetch });
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <ArmSwitch />
      </AsAdmin>
    </ApiContext>,
  );
  const armed = await screen.findByRole('switch', { name: 'Armed' });
  expect(armed).toBeChecked();
  expect(screen.getByRole('button', { name: 'More about Armed' })).toHaveAccessibleDescription(
    /armed are quiet/,
  );
  await user.click(armed);
  await waitFor(async () => {
    expect((await api.getArmed()).armed).toBe(false);
  });
  expect(screen.getByRole('switch', { name: 'Armed' })).not.toBeChecked();
});

test('a user without live sees the armed switch and cannot switch it', async () => {
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  render(
    <ApiContext value={api}>
      <AsAdmin me={{ ...VIEWER, permissions: [] }}>
        <ArmSwitch />
      </AsAdmin>
    </ApiContext>,
  );
  expect(await screen.findByRole('switch', { name: 'Armed' })).toBeDisabled();
});

test('the words of a rule are the server summary words', () => {
  const none = { include: [], leaveOut: [] };
  const conditions = { cameras: none, zones: none, labels: none, sources: none, kinds: none };
  // As `AlertRulesApi.SummaryOf` says them.
  expect(ruleWords({ conditions, trigger: { kind: 'enters', staysSeconds: null } })).toBe(
    'Any object seen anywhere, on every camera',
  );
  expect(
    ruleWords(
      {
        conditions: {
          ...conditions,
          cameras: { include: ['gate'], leaveOut: [] },
          zones: { include: [{ name: null, id: 'z1' }], leaveOut: [] },
          labels: { include: ['person', 'vehicle'], leaveOut: [] },
        },
        trigger: { kind: 'stays', staysSeconds: 10 },
      },
      (id) => (id === 'z1' ? 'Gate' : undefined),
    ),
  ).toBe('Person, Vehicle stays 10 s Gate, on 1 camera');
  expect(
    ruleWords({
      conditions: { ...conditions, cameras: { include: ['a', 'b'], leaveOut: [] } },
      trigger: { kind: 'stays', staysSeconds: 30 },
    }),
  ).toBe('Any object stays 30 s anywhere, on 2 cameras');
  expect(
    ruleWords({
      conditions,
      trigger: { kind: 'enters', staysSeconds: null },
      builtin: 'camera_events',
    }),
  ).toBe('Camera events ticked in the Alert column of Event types');
});
