import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { Settings } from '../Settings';

/*
 * The audio settings rows (Phase 1e, Task 14): "Record audio" with its (i), and "Switch audio to AAC
 * automatically" beside it, a global value with a per-camera override.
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
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  const user = userEvent.setup();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name }));
  const panel = await screen.findByRole('complementary', { name });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = await within(panel).findByRole('form', { name: `${name} settings` });
  return { user, panel, form, calls };
}

test('record audio says in its tip that earlier footage has no sound', async () => {
  const { form } = await openCamera('Yard');
  expect(within(form).getByRole('checkbox', { name: 'Record audio' })).toBeInTheDocument();
  expect(
    within(form).getByRole('button', { name: 'More about Audio' }),
  ).toHaveAccessibleDescription('Footage recorded before this was switched on has no sound.');
});

test('the auto aac setting shows its layer and resets to inherited', async () => {
  const { user, panel, form, calls } = await openCamera('Yard');
  const auto = within(form).getByRole('switch', { name: 'Switch audio to AAC automatically' });
  expect(auto).not.toBeChecked();
  expect(
    within(form).getByRole('button', { name: 'More about Switch audio to AAC automatically' }),
  ).toHaveAccessibleDescription(
    "Changes the camera's own setting, which its other apps and recorders also get.",
  );
  // It follows the global value: no reset.
  expect(
    within(form).queryByRole('button', { name: /Use the global value for Switch audio/ }),
  ).toBeNull();

  await user.click(auto);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved for this camera/);
  expect(
    calls.find((call) => call.startsWith('PATCH') && call.includes('"audio.auto_aac":true')),
  ).toBeDefined();

  // The camera's own value is marked, and the reset goes back to the global value.
  const reset = within(form).getByRole('button', {
    name: /^Use the global value for Switch audio to AAC automatically/,
  });
  await user.click(reset);
  expect(auto).not.toBeChecked();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved for this camera/);
  expect(
    calls.filter((call) => call.startsWith('PATCH') && call.includes('audio.auto_aac')).at(-1),
  ).toContain('inherit');
});
