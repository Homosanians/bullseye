import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { PROBLEM_FORBIDDEN, type PtzSelfTest } from '../api/types';
import { Settings } from './Settings';

/*
 * The PTZ section of a camera's Settings (Task 66): the capability record, the self-test with its consent,
 * progress and results, and the camera's own return-home time.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/cameras';
});

afterEach(() => {
  window.location.hash = '';
});

vi.setConfig({ testTimeout: 15_000 });

async function openCamera(name: string) {
  const calls: string[] = [];
  const box = createMockControlPlane();
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  const client = createApiClient({ fetch });
  render(
    <ApiContext value={client}>
      <Routed />
    </ApiContext>,
  );
  const user = userEvent.setup();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name }));
  const panel = await screen.findByRole('complementary', { name });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  return { user, panel, form, client, calls };
}

test('a camera without PTZ has no PTZ section', async () => {
  const { form } = await openCamera('Gate');
  await within(form)
    .findByRole('group', { name: 'Live view' })
    .catch(() => undefined);
  await act(async () => {
    await Promise.resolve();
  });
  expect(within(form).queryByText('Run PTZ self-test…')).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'Return home after idle' })).toBeNull();
});

test('a PTZ camera shows what was tested, and an untested one says so', async () => {
  const { form } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  expect(within(section).getByText('Not tested yet.')).toBeInTheDocument();
  expect(within(section).getByRole('button', { name: 'Run PTZ self-test…' })).toBeInTheDocument();
});

test('the self-test states what it does before it runs anything, and Cancel runs nothing', async () => {
  const { user, form, client } = await openCamera('Yard');
  const test = vi.spyOn(client, 'testPtz');
  await user.click(await within(form).findByRole('button', { name: 'Run PTZ self-test…' }));
  const dialog = await screen.findByRole('dialog', { name: 'Run PTZ self-test' });
  expect(dialog).toHaveTextContent('moves the camera');
  expect(dialog).toHaveTextContent('saves a test preset');
  expect(dialog).toHaveTextContent(
    'If the camera cannot remove a preset, one test preset stays on it',
  );
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(test).not.toHaveBeenCalled();
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('the test shows progress, then what passed and what did not and why', async () => {
  const { user, form, client } = await openCamera('Orchard');
  const real = await client.testPtz('orchard', true);
  let finish: (result: PtzSelfTest) => void = () => undefined;
  vi.spyOn(client, 'testPtz').mockReturnValue(
    new Promise<PtzSelfTest>((resolve) => {
      finish = resolve;
    }),
  );
  await user.click(await within(form).findByRole('button', { name: 'Run PTZ self-test…' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Run PTZ self-test' })).getByRole('button', {
      name: 'Run the test',
    }),
  );
  const progress = await screen.findByRole('dialog', { name: 'Testing PTZ' });
  expect(within(progress).getByRole('status')).toHaveTextContent('Testing the camera');

  await act(async () => {
    finish(real);
    await Promise.resolve();
  });
  const result = await screen.findByRole('dialog', { name: 'PTZ self-test result' });
  expect(within(result).getByText(/Moves when told to/)).toHaveTextContent('passed');
  const removes = within(result).getByText(/Removes presets/);
  expect(removes).toHaveTextContent('not offered');
  expect(removes).toHaveTextContent("This camera doesn't allow removing presets.");
  expect(result).toHaveTextContent('The camera would not remove the test preset');

  await user.click(within(result).getByRole('button', { name: 'Done' }));
  // The section behind shows the record now.
  const section = within(form).getByRole('region', { name: 'PTZ' });
  expect(within(section).queryByText('Not tested yet.')).toBeNull();
  expect(within(section).getByText(/Goes home/)).toHaveTextContent('not offered');
});

test('a user who is not an admin is told so, and nothing else', async () => {
  const { user, form, client } = await openCamera('Yard');
  vi.spyOn(client, 'testPtz').mockRejectedValue(
    new ApiError({ type: PROBLEM_FORBIDDEN, title: 'Not allowed', status: 403 }),
  );
  await user.click(await within(form).findByRole('button', { name: 'Run PTZ self-test…' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Run PTZ self-test' })).getByRole('button', {
      name: 'Run the test',
    }),
  );
  expect(await within(await screen.findByRole('dialog')).findByRole('alert')).toHaveTextContent(
    'Only an admin can run the PTZ self-test.',
  );
});

test('the return-home time is the camera’s own setting, saved with its other settings', async () => {
  const { user, form, panel, calls } = await openCamera('Yard');
  const field = await within(form).findByRole('spinbutton', { name: 'Return home after idle' });
  await user.clear(field);
  await user.type(field, '90');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved for this camera/);
  expect(
    calls.some(
      (call) =>
        call.startsWith('PATCH api/v1/devices/yard/settings') &&
        call.includes('"ptz.return_home_after":90'),
    ),
  ).toBe(true);
});
