import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { PROBLEM_VALIDATION, type Health } from '../api/types';
import { Settings } from './Settings';

const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ status, title: 'x', ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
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
      <Settings />
    </ApiContext>,
  );
  return { calls, box };
}

const form = () => screen.findByRole('form', { name: 'Recording storage' });
const DAYS = 'Keep recordings for (days)';

async function type(user: ReturnType<typeof userEvent.setup>, label: string, text: string) {
  const field = within(await form()).getByLabelText(label);
  await user.clear(field);
  if (text !== '') await user.type(field, text);
  return field;
}

test('the two numbers are shown with where they come from and what the box really has', async () => {
  renderSettings();

  const recording = await form();
  expect(within(recording).getByLabelText(DAYS)).toHaveValue(30);
  expect(within(recording).getByLabelText('Space limit (% of the disk)')).toHaveValue(90);
  expect(within(recording).getAllByText('Built-in default')).toHaveLength(2);
  expect(await screen.findByText(/1200 GB of 3600 GB used/)).toBeInTheDocument();
  expect(screen.getByText('The space limit holds about 41 days of footage.')).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
  expect(within(recording).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a change is saved, only what changed is sent with its revision, and the source becomes the box', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  await type(user, DAYS, '14');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  expect(await screen.findByText('Settings saved')).toBeInTheDocument();
  expect(calls).toContain(
    'PATCH api/v1/settings {"values":{"retention.total_days":14},"revision":1}',
  );
  expect(within(await form()).getByText('Set for this box')).toBeInTheDocument();
  expect(within(await form()).getByRole('button', { name: 'Save' })).toBeDisabled();
  expect(calls.filter((call) => call === 'GET api/v1/health')).toHaveLength(2);
});

test('a total age the space cannot hold is warned about once saved', async () => {
  const user = userEvent.setup();
  renderSettings();
  await type(user, DAYS, '60');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  expect(await screen.findByText(/That is fewer than the 60 days asked for/)).toBeInTheDocument();
});

test('a value the server refuses is shown at its field, takes the focus, and nothing else changes', async () => {
  const user = userEvent.setup();
  renderSettings();
  const days = await type(user, DAYS, '0');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  const message = await within(await form()).findByText('retention.total_days must be at least 1.');
  expect(days).toHaveAttribute('aria-invalid', 'true');
  expect(days).toHaveAccessibleDescription(message.textContent);
  expect(days).toHaveFocus();
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
});

test('a refusal about a camera is listed with the camera, not at the box field', async () => {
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
  await type(user, DAYS, '3');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  const alert = screen.getByRole('alert');
  expect(
    await within(alert).findByText(/Gate: Shorter than the high quality days/),
  ).toBeInTheDocument();
  expect(within(await form()).getByLabelText(DAYS)).not.toHaveAttribute('aria-invalid');
});

test('resetting a setting returns it to inheriting and shows the default again', async () => {
  const user = userEvent.setup();
  const { calls } = renderSettings();
  const days = await type(user, DAYS, '14');
  await user.click(within(await form()).getByRole('button', { name: 'Save' }));
  await screen.findByText('Settings saved');

  await user.click(
    within(await form()).getByRole('button', {
      name: 'Reset “Keep recordings for (days)” to the default',
    }),
  );

  expect(calls).toContain(
    'PATCH api/v1/settings {"inherit":["retention.total_days"],"revision":2}',
  );
  expect(await within(await form()).findAllByText('Built-in default')).toHaveLength(2);
  expect(days).toHaveValue(30);
});

test('an empty field cannot be saved', async () => {
  const user = userEvent.setup();
  renderSettings();

  await type(user, 'Space limit (% of the disk)', '');

  expect(within(await form()).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('stored settings that cannot be read are shown, and discarding them is its own choice', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  await type(user, DAYS, '14');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  const alert = screen.getByRole('alert');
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

test('the choice to discard can be declined, and the edit stays', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  const { calls } = renderSettings(undefined, box);
  const days = await type(user, DAYS, '14');
  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  await user.click(await screen.findByRole('button', { name: 'Keep them' }));

  expect(screen.queryByRole('button', { name: 'Keep them' })).not.toBeInTheDocument();
  expect(days).toHaveValue(14);
  expect(calls.filter((call) => call.startsWith('PATCH'))).toHaveLength(1);
});

test('a save made from old settings is refused whole, and the current ones can be loaded', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  renderSettings(undefined, box);
  await type(user, DAYS, '14');
  // Someone else saves first.
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.total_days': 21 },
  });

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  const alert = screen.getByRole('alert');
  await within(alert).findByText(/The settings were changed by someone else/);
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();

  await user.click(within(alert).getByRole('button', { name: 'Load the current settings' }));

  expect(await within(await form()).findByLabelText(DAYS)).toHaveValue(21);
  expect(screen.getByRole('alert')).toBeEmptyDOMElement();
});

test('a warning is shown when the space limit holds fewer days than asked for', async () => {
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
    method === 'GET' && path === 'health'
      ? new Response(JSON.stringify(health), { headers: { 'Content-Type': 'application/json' } })
      : undefined,
  );

  expect(await screen.findByText(/That is fewer than the 30 days asked for/)).toBeInTheDocument();
  expect(screen.getByText(/The size of the disk could not be read/)).toBeInTheDocument();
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

  expect(await form()).toBeInTheDocument();
  expect(calls.filter((call) => call === 'GET api/v1/settings')).toHaveLength(2);
});

test('a refusal is cleared from its field as soon as the field is edited', async () => {
  const user = userEvent.setup();
  renderSettings();
  const days = await type(user, DAYS, '0');
  await user.click(within(await form()).getByRole('button', { name: 'Save' }));
  await within(await form()).findByText('retention.total_days must be at least 1.');

  await user.type(days, '5');

  expect(days).not.toHaveAttribute('aria-invalid');
  expect(screen.queryByText('retention.total_days must be at least 1.')).not.toBeInTheDocument();
});

test('resetting one setting keeps what was typed in the other', async () => {
  const user = userEvent.setup();
  renderSettings();
  await type(user, 'Space limit (% of the disk)', '80');
  await user.click(within(await form()).getByRole('button', { name: 'Save' }));
  await screen.findByText('Settings saved');
  const days = await type(user, DAYS, '14');

  await user.click(
    within(await form()).getByRole('button', {
      name: 'Reset “Space limit (% of the disk)” to the default',
    }),
  );

  expect(await within(await form()).findByLabelText('Space limit (% of the disk)')).toHaveValue(90);
  expect(days).toHaveValue(14);
  expect(within(await form()).getByRole('button', { name: 'Save' })).toBeEnabled();
});

const withHealth = (reachDays: number, totalDays: number) => (method: string, path: string) =>
  method === 'GET' && path === 'health'
    ? new Response(
        JSON.stringify({
          status: 'ok',
          alerts: [],
          storage: {
            limitBytes: 1e12,
            usedBytes: 5e11,
            filesystemBytes: 2e12,
            reachDays,
            totalDays,
          },
        }),
        { headers: { 'Content-Type': 'application/json' } },
      )
    : undefined;

test('no warning is shown when the space limit holds exactly the days asked for', async () => {
  renderSettings(withHealth(30, 30));

  expect(await screen.findByText(/The space limit holds about 30 days/)).toBeInTheDocument();
  expect(screen.queryByText(/fewer than/)).not.toBeInTheDocument();
});

test('the used space says that the limit is the limit', async () => {
  renderSettings();

  expect(
    await screen.findByText(/1200 GB of 3600 GB used \(the space limit\)/),
  ).toBeInTheDocument();
});

test('the space limit takes a fraction and the days have no invented ceiling', async () => {
  renderSettings();
  const recording = await form();

  const percent = within(recording).getByLabelText('Space limit (% of the disk)');
  expect(percent).toHaveAttribute('step', 'any');
  expect(percent).toHaveAttribute('inputmode', 'decimal');
  expect(within(recording).getByLabelText(DAYS)).not.toHaveAttribute('max');
});

test('stored settings that cannot be read are warned about before any edit', async () => {
  const box = createMockControlPlane();
  box.corruptSettings();
  renderSettings(undefined, box);

  expect(
    await screen.findByText(/Some stored settings cannot be read, so a value below/),
  ).toBeInTheDocument();
  expect(within(await form()).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('no warning about unreadable settings when all can be read', async () => {
  renderSettings();
  await form();

  expect(screen.queryByText(/cannot be read/)).not.toBeInTheDocument();
});

test('when the numbers cannot be read again after a save, the old ones are not left standing', async () => {
  const user = userEvent.setup();
  let healthCalls = 0;
  renderSettings((method, path) => {
    if (method !== 'GET' || path !== 'health') return undefined;
    healthCalls += 1;
    return healthCalls > 1 ? new Response('no', { status: 502 }) : undefined;
  });
  await screen.findByText(/holds about 41 days/);
  await type(user, DAYS, '14');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));
  await screen.findByText('Settings saved');

  await waitFor(() => {
    expect(screen.queryByText(/holds about 41 days/)).not.toBeInTheDocument();
  });
});

test('after keeping the unreadable parts the focus goes to the first field', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  renderSettings(undefined, box);
  await type(user, DAYS, '14');
  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  await user.click(await screen.findByRole('button', { name: 'Keep them' }));

  expect(within(await form()).getByLabelText(DAYS)).toHaveFocus();
});

test('the notice is announced as an alert, and the focus goes to its first button, not to it', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  box.corruptSettings();
  renderSettings(undefined, box);
  await type(user, DAYS, '14');

  await user.click(within(await form()).getByRole('button', { name: 'Save' }));

  const button = await screen.findByRole('button', {
    name: 'Save and discard the unreadable parts',
  });
  expect(button).toHaveFocus();
  expect(screen.getByRole('alert')).not.toHaveAttribute('tabindex');
});
