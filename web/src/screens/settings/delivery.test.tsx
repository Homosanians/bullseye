import { readFileSync } from 'node:fs';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Me, PushDevice } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { setBoxFormat } from '../../time/boxTime';
import { noticeResultWords } from '../events/NotificationsTab';
import { DeliveryCards } from './DeliveryCards';
import type { PushState } from '../../push/pushSetup';
import { deviceFacts, PUSH_REASONS } from './deliveryText';
import { MyEmailRow, PushDevicesCard, PushUnavailable } from './NotificationsSection';

/*
 * How notices reach me: my devices (named in place), my address, the channels
 * each level uses, quiet hours and pause all, every control saving itself. A failed save puts the
 * kept value back and marks the control, with no error line.
 */

const push = vi.hoisted(() => ({ state: 'off', device: null as string | null }));

vi.mock('../../push/pushSetup', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../push/pushSetup')>();
  return {
    ...actual,
    pushState: () => Promise.resolve(push.state),
    thisDeviceId: () => push.device,
  };
});

const NOW = Date.parse('2026-11-07T17:00:00Z');

beforeEach(() => {
  push.state = 'off';
  push.device = null;
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' });
});

afterEach(() => {
  setBoxFormat(null);
});

/** The mocked box, with some routes answered by the test instead. */
function setup(
  options: {
    refuse?: RegExp;
    devices?: PushDevice[];
    me?: Me;
    /** Routes the test answers itself: the route, then the JSON body (200). */
    answers?: Record<string, unknown>;
  } = {},
) {
  const box = createMockControlPlane(NOW, {});
  const sent: string[] = [];
  const fetch: Fetch = (input, init) => {
    const route = `${init?.method ?? 'GET'} ${input.replace(/^api\/v1\//, '')}`;
    if (init?.method && init.method !== 'GET')
      sent.push(`${route} ${typeof init.body === 'string' ? init.body : ''}`);
    if (options.refuse?.test(route)) {
      return Promise.resolve(
        new Response(JSON.stringify({ status: 500, title: 'The server could not save it' }), {
          status: 500,
          headers: { 'content-type': 'application/problem+json' },
        }),
      );
    }
    const answer = options.answers?.[route];
    if (answer !== undefined) {
      return Promise.resolve(
        new Response(JSON.stringify(answer), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    if (options.devices && route === 'GET notifications/push/subscriptions') {
      return Promise.resolve(
        new Response(JSON.stringify({ items: options.devices }), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    return box.fetch(input, init);
  };
  return { api: createApiClient({ fetch }), sent, me: options.me ?? ADMIN_ME };
}

function show(ui: React.ReactNode, harness: ReturnType<typeof setup>) {
  return render(
    <ApiContext value={harness.api}>
      <AsAdmin me={harness.me}>{ui}</AsAdmin>
    </ApiContext>,
  );
}

const SAFARI: PushDevice = {
  id: 'd1',
  label: 'Safari on iPhone',
  createdAt: '2026-10-31T00:21:00Z',
  lastDeliveredAt: '2026-11-07T17:54:00Z',
  failing: true,
};
const REASONS = Object.entries(PUSH_REASONS).map(
  ([state, reason]) => [state as PushState, reason] as const,
);

test('every reason push can be unavailable has its words', () => {
  expect(REASONS.map(([state]) => state).sort()).toEqual(
    ['blocked', 'failed', 'insecure', 'iosNeedsInstall', 'plainHttp', 'unsupported'].sort(),
  );
});

test.each(REASONS)(
  'push unavailable for %s: a short line, then its details in an info callout',
  (state, reason) => {
    render(<PushUnavailable state={state} onRetry={() => undefined} docsUrl={DOCS} />);

    expect(screen.getByText(reason.line)).toBeVisible();
    expect(reason.line.length).toBeLessThan(45);
    expect(screen.getByText(reason.details.join(' '))).toBeVisible();
    expect(screen.queryByRole('link', { name: 'Read the docs: Push notifications' }) !== null).toBe(
      reason.docs,
    );
  },
);

const DOCS = 'https://docs.example.com/notifications#push-notifications';

test('while the docs address is a placeholder, no docs link is drawn at all', () => {
  render(
    <PushUnavailable
      state="insecure"
      onRetry={() => undefined}
      docsUrl="https://docs.invalid/notifications"
    />,
  );

  expect(screen.getByText("Push isn't available in this browser")).toBeVisible();
  expect(screen.queryByRole('link', { name: 'Read the docs: Push notifications' })).toBeNull();
});

test('the link leads to the Push notifications section of the published docs', () => {
  const config = readFileSync('../docs/astro.config.mjs', 'utf8');
  const part = (name: string) => new RegExp(`const ${name} = '([^']+)'`).exec(config)?.[1] ?? '';
  expect(part('site')).toMatch(/^https:/);
  expect(readFileSync('../docs/src/content/docs/notifications.md', 'utf8')).toMatch(
    /^## Push notifications$/m,
  );

  render(<PushUnavailable state="insecure" onRetry={() => undefined} />);
  expect(screen.getByRole('link', { name: 'Read the docs: Push notifications' })).toHaveAttribute(
    'href',
    `${part('site')}${part('base')}/notifications/#push-notifications`,
  );
});

test('a page opened over plain HTTP says push needs the https address and a trusted certificate', () => {
  render(<PushUnavailable state="plainHttp" onRetry={() => undefined} docsUrl={DOCS} />);

  expect(screen.getByText('Push needs the secure address')).toBeVisible();
  const details = screen.getByText(/plain HTTP/);
  expect(details).toHaveTextContent(/https:\/\//);
  expect(details).toHaveTextContent(/trust the server's certificate/);
});

test('an untrusted certificate says why, how to fix it, private windows, and links the docs', () => {
  render(<PushUnavailable state="insecure" onRetry={() => undefined} docsUrl={DOCS} />);

  expect(screen.getByText("Push isn't available in this browser")).toBeVisible();
  const details = screen.getByText(
    /certificate isn't trusted|doesn't trust the server's certificate/,
  );
  expect(details).toHaveTextContent(/Settings › Network/);
  expect(details).toHaveTextContent(/Private and incognito windows can't receive push/);
  expect(screen.getByRole('link', { name: 'Read the docs: Push notifications' })).toHaveAttribute(
    'href',
    DOCS,
  );
});

test('a failed set-up offers Try again, and nothing is drawn while push works', async () => {
  const retry = vi.fn();
  const { rerender } = render(<PushUnavailable state="failed" onRetry={retry} />);
  await userEvent.setup().click(screen.getByRole('button', { name: 'Try again' }));
  expect(retry).toHaveBeenCalledOnce();

  rerender(<PushUnavailable state="on" onRetry={retry} />);
  expect(screen.queryByText(/push/i)).toBeNull();
});

test("a device's second line is its dates with commas, never a middle dot", () => {
  expect(deviceFacts(SAFARI)).toBe('Added 31 Oct, last sent 7 Nov 17:54');
  expect(deviceFacts({ ...SAFARI, lastDeliveredAt: null })).toBe('Added 31 Oct, nothing sent yet');
});

test('a device row: its name, a warning badge while it is not getting through, the dates under it', async () => {
  show(
    <PushDevicesCard />,
    setup({ devices: [SAFARI, { ...SAFARI, id: 'd2', label: 'Chrome', failing: false }] }),
  );

  const [first, second] = await screen.findAllByRole('listitem');
  if (!first || !second) throw new Error('Two device rows were expected.');
  expect(within(first).getByText('Safari on iPhone')).toBeVisible();
  expect(within(first).getByText('Not getting through')).toBeVisible();
  expect(within(first).getByText('Added 31 Oct, last sent 7 Nov 17:54')).toBeVisible();
  expect(within(second).queryByText('Not getting through')).toBeNull();
  expect(first.textContent).not.toContain('·');
});

test('a device sends a test to itself: busy, then Sent on the button, and the warning goes when it gets through', async () => {
  const harness = setup({
    devices: [SAFARI],
    answers: {
      'POST notifications/push/subscriptions/d1/test': {
        sent: true,
        problem: null,
        device: { ...SAFARI, failing: false },
      },
    },
  });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  const row = await screen.findByRole('listitem');
  expect(within(row).getByText('Not getting through')).toBeVisible();
  // The answer is held until the busy button has been seen.
  let release: () => void = () => undefined;
  const send = harness.api.testPushDevice.bind(harness.api);
  vi.spyOn(harness.api, 'testPushDevice').mockImplementation(async (id) => {
    await new Promise<void>((resolve) => {
      release = resolve;
    });
    return send(id);
  });
  await user.click(within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }));
  expect(
    within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }),
  ).toHaveAttribute('aria-busy', 'true');
  release();

  expect(
    await within(row).findByRole('button', { name: 'Send a test to Safari on iPhone' }),
  ).toHaveTextContent('Sent');
  expect(within(row).queryByText('Not getting through')).toBeNull();
  expect(harness.sent).toContain('POST notifications/push/subscriptions/d1/test ');
  expect(screen.queryByRole('status', { name: /./ })).toBeNull();
});

test('a test that does not get through is marked on its button with the reason, never a line', async () => {
  const harness = setup({
    devices: [SAFARI],
    answers: {
      'POST notifications/push/subscriptions/d1/test': {
        sent: false,
        problem: 'The push service refused the test.',
        device: SAFARI,
      },
    },
  });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  const row = await screen.findByRole('listitem');
  await user.click(within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }));

  const button = within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' });
  await waitFor(() => {
    expect(button).toHaveAttribute('data-save-failed');
  });
  expect(button).toHaveAttribute('title', 'The push service refused the test.');
  expect(screen.queryByText('The push service refused the test.')).toBeNull();
});

test('a device the push service says is gone is removed, and the card says so in an alert that stays', async () => {
  const harness = setup({
    devices: [SAFARI],
    answers: {
      'POST notifications/push/subscriptions/d1/test': {
        sent: false,
        problem: 'The device is no longer set up for push, so it was removed.',
        device: null,
      },
    },
  });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  const row = await screen.findByRole('listitem');
  await user.click(within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }));

  await waitFor(() => {
    expect(screen.queryByRole('listitem')).toBeNull();
  });
  const alerts = screen.getAllByRole('alert');
  expect(
    alerts.some(
      (one) =>
        one.textContent === 'Safari on iPhone no longer takes notifications, so it was removed',
    ),
  ).toBe(true);
});

test('a refused test is marked on its button', async () => {
  const harness = setup({ devices: [SAFARI], refuse: /\/test$/ });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  const row = await screen.findByRole('listitem');
  await user.click(within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }));

  await waitFor(() => {
    expect(
      within(row).getByRole('button', { name: 'Send a test to Safari on iPhone' }),
    ).toHaveAttribute('data-save-failed');
  });
  expect(within(row).getByText('Not getting through')).toBeVisible();
});

test('a device is renamed in place and keeps the new name', async () => {
  const harness = setup();
  await harness.api.addPushDevice({
    endpoint: 'https://push.example/one',
    keys: { p256dh: 'a', auth: 'b' },
    label: 'Chrome on Android',
  });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  await user.click(await screen.findByRole('button', { name: 'Rename Chrome on Android' }));
  const field = screen.getByRole('textbox', { name: 'Name of Chrome on Android' });
  await user.clear(field);
  await user.type(field, 'Kitchen tablet{Enter}');

  expect(await screen.findByText('Kitchen tablet')).toBeVisible();
  expect(
    harness.sent.some((line) => line.startsWith('PATCH notifications/push/subscriptions/')),
  ).toBe(true);
  expect(screen.queryByRole('alert', { name: /./ })).toBeNull();
});

test('a refused rename puts the old name back and marks the field, with no error line', async () => {
  const harness = setup({ refuse: /^PATCH notifications\/push/ });
  await harness.api.addPushDevice({
    endpoint: 'https://push.example/one',
    keys: { p256dh: 'a', auth: 'b' },
    label: 'Chrome on Android',
  });
  const user = userEvent.setup();
  show(<PushDevicesCard />, harness);

  await user.click(await screen.findByRole('button', { name: 'Rename Chrome on Android' }));
  const field = screen.getByRole('textbox', { name: 'Name of Chrome on Android' });
  await user.clear(field);
  await user.type(field, 'Kitchen tablet{Enter}');

  await waitFor(() => {
    expect(field).toHaveValue('Chrome on Android');
  });
  expect(field).toHaveAttribute('aria-invalid', 'true');
  expect(screen.queryByText(/could not save/)).toBeNull();
});

test('my e-mail address saves itself when I leave the field', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<MyEmailRow />, harness);

  const field = screen.getByRole('textbox', { name: 'E-mail address' });
  await user.clear(field);
  await user.type(field, 'me@example.com');
  await user.tab();

  await waitFor(() => {
    expect(harness.sent).toContain('PUT notifications/email {"email":"me@example.com"}');
  });
  expect(field).toHaveValue('me@example.com');
  expect(field).not.toHaveAttribute('aria-invalid');
});

test('a refused address goes back to the kept one, marked', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<MyEmailRow />, harness);
  const field = screen.getByRole('textbox', { name: 'E-mail address' });
  const kept = (field as HTMLInputElement).value;

  await user.clear(field);
  await user.type(field, 'not an address{Enter}');

  await waitFor(() => {
    expect(field).toHaveAttribute('aria-invalid', 'true');
  });
  expect(field).toHaveValue(kept);
});

test('the level by channel grid shows every switch on by default and saves one flip', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  const grid = await screen.findByRole('table', { name: 'Channels' });
  expect(within(grid).getAllByRole('switch')).toHaveLength(6);
  within(grid)
    .getAllByRole('switch')
    .forEach((one) => {
      expect(one).toHaveAttribute('aria-checked', 'true');
    });

  await user.click(within(grid).getByRole('switch', { name: 'Normal by e-mail' }));

  await waitFor(() => {
    expect(
      harness.sent.some(
        (line) =>
          line.startsWith('PUT notifications/delivery') && line.includes('"normal":["push"]'),
      ),
    ).toBe(true);
  });
  expect(within(grid).getByRole('switch', { name: 'Normal by e-mail' })).toHaveAttribute(
    'aria-checked',
    'false',
  );
});

test('a failed save turns the switch back and marks it, with no error line', async () => {
  const harness = setup({ refuse: /^PUT notifications\/delivery/ });
  const user = userEvent.setup();
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  const flip = await screen.findByRole('switch', { name: 'Critical by push' });
  await user.click(flip);

  await waitFor(() => {
    expect(flip).toHaveAttribute('aria-checked', 'true');
  });
  await waitFor(() => {
    expect(flip).toHaveAttribute('data-save-failed');
  });
  // Said only to a screen reader (useSaveFailures), never as a visible line.
  expect(screen.getByText(/Critical by push was not changed/)).toHaveClass('sr-only');
});

test('quiet hours turn on as every night from 22:00 to 07:00 and show the week', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  await user.click(await screen.findByRole('switch', { name: 'Quiet hours' }));

  expect(await screen.findByRole('grid', { name: 'Hours of the week' })).toBeVisible();
  await waitFor(() => {
    expect(
      harness.sent.some((line) => line.includes('"quietHours":["111111100000000000000011"')),
    ).toBe(true);
  });
});

test('pause all takes a quick pick and then offers to resume', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  const pick = await screen.findByRole('combobox', { name: 'Pause until' });
  await user.click(pick);
  await user.click(await screen.findByRole('option', { name: 'For 1 hour' }));

  await waitFor(() => {
    expect(
      harness.sent.some((line) =>
        line.includes(`"pausedUntil":"${new Date(NOW + 3_600_000).toISOString()}"`),
      ),
    ).toBe(true);
  });
  expect(await screen.findByRole('combobox', { name: 'Pause until' })).toHaveTextContent(
    'Until 7 Nov 18:00',
  );
});

test('critical keeps its last channel: that switch cannot be turned off and says why', async () => {
  const harness = setup();
  const user = userEvent.setup();
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  const push = await screen.findByRole('switch', { name: 'Critical by push' });
  const email = screen.getByRole('switch', { name: 'Critical by e-mail' });
  expect(push).toBeEnabled();
  await user.click(email);

  await waitFor(() => {
    expect(push).toBeDisabled();
  });
  expect(push).toHaveAttribute('aria-checked', 'true');
  expect(push).toHaveAttribute('title', 'Critical notices keep at least one channel.');
  expect(harness.sent.some((line) => line.includes('"critical":[]'))).toBe(false);
});

test('the grid draws a column for every channel the box has, one added later included', async () => {
  const harness = setup();
  const original = harness.api.getDelivery.bind(harness.api);
  harness.api.getDelivery = async () => ({
    ...(await original()),
    available: ['push', 'email', 'app'],
    unreachable: [],
    channels: {
      normal: ['push', 'email', 'app'],
      important: ['push', 'email', 'app'],
      critical: ['push', 'email', 'app'],
    },
  });
  show(<DeliveryCards now={() => new Date(NOW)} />, harness);

  const grid = await screen.findByRole('table', { name: 'Channels' });
  expect(within(grid).getByRole('columnheader', { name: 'App' })).toBeVisible();
  expect(within(grid).getAllByRole('switch')).toHaveLength(9);
});

test('the notices sent say what the delivery settings did: held, paused, sent silently', () => {
  expect(noticeResultWords({ result: 'skipped', delivery: 'held' })).toBe('Held in quiet hours');
  expect(noticeResultWords({ result: 'skipped', delivery: 'paused' })).toBe('Paused');
  expect(noticeResultWords({ result: 'sent', delivery: 'silent' })).toBe('Sent silently');
  expect(noticeResultWords({ result: 'failed', delivery: 'silent' })).toBe('Failed');
  expect(noticeResultWords({ result: 'sent', delivery: 'sent' })).toBe('Sent');
});
