import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_VALIDATION,
  type PtzCapabilities,
  type PtzSelfTest,
} from '../api/types';
import { PtzCapabilityList } from './ptz/PtzSelfTest';
import { readCachedCaps } from './ptz/capsCache';
import { Settings } from './Settings';

/*
 * The PTZ section of a camera's Settings: the capability record, the self-test with its consent,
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

// A camera panel is a large render: under a loaded machine (CI beside other suites) a test of it can run past 15 s, so the budget is 30 s.
vi.setConfig({ testTimeout: 30_000 });

const AXES = ['Swap up/down with left/right', 'Invert left and right', 'Invert up and down'];

async function openCamera(
  name: string,
  /** An answer of its own for a request, instead of the mock box's. */
  answer?: (method: string, input: string) => Response | undefined,
  /** The mock box, shaped by the test first. */
  box = createMockControlPlane(),
) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    const own = answer?.(init?.method ?? 'GET', input);
    return own ? Promise.resolve(own) : box.fetch(input, init);
  };
  const client = createApiClient({ fetch });
  render(
    <ApiContext value={client}>
      <Routed />
    </ApiContext>,
  );
  // No pause between keystrokes: the panel's renders are what take the time.
  const user = userEvent.setup({ delay: null });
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
    .findByRole('group', { name: 'Live view' }, { timeout: 2_000 })
    .catch(() => undefined);
  await act(async () => {
    await Promise.resolve();
  });
  expect(within(form).queryByText('Run PTZ self-test…')).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'Return home after idle' })).toBeNull();
});

test('a camera without PTZ has no PTZ controls switch', async () => {
  const { form } = await openCamera('Gate');
  await within(form).findByRole('region', { name: 'Live view' });
  await act(async () => {
    await Promise.resolve();
  });
  expect(within(form).queryByRole('switch', { name: 'PTZ controls' })).toBeNull();
});

/** A mock box whose Yard has its PTZ controls switched off already. */
async function boxWithYardOff() {
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('yard', {
    values: { 'ptz.enabled': false },
  });
  return box;
}

test('PTZ controls switched off and saved leave one line for the PTZ and Autotrack cards, and Live is told at once', async () => {
  const { user, form, panel, calls } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  const toggle = within(section).getByRole('switch', { name: 'PTZ controls' });
  expect(toggle).toBeChecked();
  expect(within(section).getByRole('button', { name: 'Run PTZ self-test…' })).toBeInTheDocument();

  await user.click(toggle);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  const off = await within(form).findByText('PTZ is off for this camera', {}, { timeout: 5_000 });
  expect(
    calls.some(
      (call) =>
        call.startsWith('PATCH api/v1/devices/yard/settings') &&
        call.includes('"ptz.enabled":false'),
    ),
  ).toBe(true);
  expect(within(form).getByRole('switch', { name: 'PTZ controls' })).not.toBeChecked();
  expect(off).toBeInTheDocument();
  expect(within(form).queryByRole('button', { name: 'Run PTZ self-test…' })).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'Return home after idle' })).toBeNull();
  expect(within(form).queryByRole('region', { name: 'Autotrack' })).toBeNull();
  // The capabilities Live opens with in this tab are the box's answer now: fixed, reporting PTZ.
  await waitFor(() => {
    expect(readCachedCaps('yard')?.switchedOff).toBe(true);
  });
  expect(readCachedCaps('yard')?.hasPtz).toBe(false);
});

test('PTZ controls switched on again and saved bring the PTZ cards back', async () => {
  const { user, form, panel } = await openCamera('Yard', undefined, await boxWithYardOff());
  await within(form).findByText('PTZ is off for this camera');

  await user.click(within(form).getByRole('switch', { name: 'PTZ controls' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  expect(
    await within(form).findByRole('button', { name: 'Run PTZ self-test…' }, { timeout: 5_000 }),
  ).toBeInTheDocument();
  expect(within(form).queryByText('PTZ is off for this camera')).toBeNull();
});

test('PTZ controls switched on again beside a privacy mask are refused on the row, and stay off', async () => {
  const mask =
    'This camera has a privacy mask, and a camera with one does not turn. Remove the mask on its Zones tab first, then switch PTZ controls on.';
  const { user, form, panel } = await openCamera(
    'Yard',
    (method, input) =>
      method === 'PATCH' && input === 'api/v1/devices/yard/settings'
        ? new Response(
            JSON.stringify({
              status: 422,
              type: PROBLEM_VALIDATION,
              title: 'A setting cannot be saved',
              errors: [{ path: 'ptz.enabled', message: mask, cameraId: null }],
            }),
            { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
          )
        : undefined,
    await boxWithYardOff(),
  );
  await within(form).findByText('PTZ is off for this camera');
  const toggle = within(form).getByRole('switch', { name: 'PTZ controls' });

  await user.click(toggle);
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(toggle).toHaveAttribute('aria-invalid', 'true');
  });
  expect(within(form).getByText(mask)).toBeInTheDocument();
  expect(within(form).getByText('PTZ is off for this camera')).toBeInTheDocument();
});

test('Try steps again says how a click turns the camera now, busy on its button, and Live is told at once', async () => {
  const { user, form } = await openCamera('Gantry');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  expect(await within(section).findByText(/By short timed turns/)).toBeInTheDocument();
  expect(readCachedCaps('gantry')).toBeNull();

  await user.click(within(section).getByRole('button', { name: 'Try steps again' }));

  expect(await within(section).findByText('By its own steps.')).toBeInTheDocument();
  expect(within(section).queryByRole('button', { name: 'Try steps again' })).toBeNull();
  // The capabilities Live opens with in this tab are the answer's, not the ones from before.
  expect(readCachedCaps('gantry')?.offer.centerApproximate).toBe(false);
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
  const consent = await screen.findByRole('dialog', { name: 'Run PTZ self-test' });
  const run = within(consent).getByRole('button', { name: 'Run the test' });
  await user.click(run);
  // While it runs: the same dialog, Run waiting (busy past the delay), no "Testing…" line.
  fireEvent(run, new Event('webkitAnimationEnd', { bubbles: true }));
  expect(run).toHaveAttribute('aria-busy', 'true');
  expect(within(consent).getByRole('button', { name: 'Cancel' })).toBeDisabled();
  expect(screen.queryByText(/Testing the camera/)).toBeNull();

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

test('a camera’s PTZ settings hold the control, the speed of its buttons and, under a closed Advanced, the three axis switches, saved for the camera', async () => {
  const { user, form, panel, calls } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });

  expect(within(section).getByRole('radio', { name: 'Joystick' })).toBeChecked();
  expect(within(section).getByRole('spinbutton', { name: 'Button speed' })).toHaveValue(0.5);
  const advanced = within(section).getByRole('button', { name: 'Advanced' });
  expect(advanced).toHaveAttribute('aria-expanded', 'false');
  for (const name of AXES) {
    expect(within(section).queryByRole('switch', { name })).toBeNull();
  }
  await user.click(advanced);
  for (const name of AXES) {
    expect(within(section).getByRole('switch', { name })).not.toBeChecked();
  }

  await user.click(within(section).getByRole('radio', { name: 'Buttons' }));
  await user.click(within(section).getByRole('switch', { name: 'Swap up/down with left/right' }));
  const speed = within(section).getByRole('spinbutton', { name: 'Button speed' });
  await user.clear(speed);
  await user.type(speed, '0.8');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(panel).findByText(/Saved for this camera/);

  const patch = calls.find(
    (call) =>
      call.startsWith('PATCH api/v1/devices/yard/settings') && call.includes('"ptz.pad":"buttons"'),
  );
  expect(patch).toContain('"ptz.swap_axes":true');
  expect(patch).toContain('"ptz.button_speed":0.8');
});

test('a refused axis switch opens the closed Advanced group of the camera’s PTZ card, and not the panel’s own Advanced', async () => {
  const { user, form, panel } = await openCamera('Yard', (method, input) =>
    method === 'PATCH' && input === 'api/v1/devices/yard/settings'
      ? new Response(
          JSON.stringify({
            status: 422,
            type: PROBLEM_VALIDATION,
            title: 'A setting cannot be saved',
            errors: [{ path: 'ptz.invert_pan', message: 'Not now.', cameraId: null }],
          }),
          { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
        )
      : undefined,
  );
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  const advanced = within(section).getByRole('button', { name: 'Advanced' });
  await user.click(advanced);
  await user.click(within(section).getByRole('switch', { name: 'Invert left and right' }));
  await user.click(advanced);
  expect(advanced).toHaveAttribute('aria-expanded', 'false');

  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(advanced).toHaveAttribute('aria-expanded', 'true');
  });
  expect(within(section).getByRole('switch', { name: 'Invert left and right' })).toHaveAttribute(
    'aria-invalid',
    'true',
  );
  // The panel's own Advanced, outside the PTZ card, stays closed.
  // A plain query: a role query over the whole panel is slow.
  const others = Array.from(form.querySelectorAll('button[aria-expanded]')).filter(
    (button) => button.textContent === 'Advanced' && !section.contains(button),
  );
  expect(others.length).toBeGreaterThan(0);
  for (const other of others) expect(other).toHaveAttribute('aria-expanded', 'false');
});

test('a PTZ setting a camera has set can go back to the global value, with the reset beside its label', async () => {
  const { user, form, panel } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  await user.click(within(section).getByRole('radio', { name: 'Buttons' }));

  // The reset is there as soon as the camera has a value of its own, and says what it goes back to.
  const reset = within(section).getByRole('button', {
    name: 'Use the global value for PTZ control: Joystick',
  });
  await user.click(reset);

  expect(within(section).getByRole('radio', { name: 'Joystick' })).toBeChecked();
  expect(
    within(section).queryByRole('button', { name: /Use the global value for PTZ control/ }),
  ).toBeNull();
  // Nothing is left to save: the camera follows the global value again, as it did when the panel opened.
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('taking the global value back by hand on a camera leaves no override and nothing to save', async () => {
  const { user, form, panel } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  await user.click(within(section).getByRole('radio', { name: 'Buttons' }));
  expect(
    within(section).getByRole('button', { name: /Use the global value for PTZ control/ }),
  ).toBeInTheDocument();

  // The same value as the global one is no override: no mark, no reset, nothing to save.
  await user.click(within(section).getByRole('radio', { name: 'Joystick' }));
  expect(within(section).getByRole('radio', { name: 'Joystick' })).toBeChecked();
  expect(
    within(section).queryByRole('button', { name: /Use the global value for PTZ control/ }),
  ).toBeNull();
  expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a saved camera value taken back to the global one by hand follows the global value once saved', async () => {
  const { user, form, panel } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  await user.click(within(section).getByRole('radio', { name: 'Buttons' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  });

  await user.click(within(section).getByRole('radio', { name: 'Joystick' }));
  expect(
    within(section).getByText('Follows the global setting again when saved.'),
  ).toBeInTheDocument();
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(within(panel).getByRole('button', { name: 'Save' })).toBeDisabled();
  });
  expect(
    within(section).queryByRole('button', { name: /Use the global value for PTZ control/ }),
  ).toBeNull();
});

test('the global PTZ card holds the same rows, with a button speed between 0.1 and 1 that is refused outside it', async () => {
  window.location.hash = '#/settings/cameras';
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: box.fetch });
  render(
    <ApiContext value={client}>
      <Routed />
    </ApiContext>,
  );
  // No pause between keystrokes: the panel's renders are what take the time.
  const user = userEvent.setup({ delay: null });
  const card = await screen.findByRole('region', { name: 'PTZ' });

  expect(within(card).getByRole('radio', { name: 'Joystick' })).toBeChecked();
  await user.click(within(card).getByRole('button', { name: 'Advanced' }));
  await user.click(within(card).getByRole('switch', { name: 'Invert up and down' }));
  expect(within(card).getByRole('switch', { name: 'Invert up and down' })).toBeChecked();
  expect(
    within(card).getByRole('button', { name: 'Reset Invert up and down to default: off' }),
  ).toBeInTheDocument();

  const speed = within(card).getByRole('spinbutton', { name: 'Button speed' });
  await user.clear(speed);
  await user.type(speed, '3');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Must be a number between 0.1 and 1.')).toBeInTheDocument();
});

test('the global PTZ card keeps the three axis switches in a closed Advanced group, saved as before', async () => {
  window.location.hash = '#/settings/cameras';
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
  // No pause between keystrokes: the panel's renders are what take the time.
  const user = userEvent.setup({ delay: null });
  const card = await screen.findByRole('region', { name: 'PTZ' });

  const advanced = within(card).getByRole('button', { name: 'Advanced' });
  expect(advanced).toHaveAttribute('aria-expanded', 'false');
  for (const name of [
    'Swap up/down with left/right',
    'Invert left and right',
    'Invert up and down',
  ]) {
    expect(within(card).queryByRole('switch', { name })).toBeNull();
  }
  // The rows every setup needs stay in sight.
  expect(within(card).getByRole('spinbutton', { name: 'Button speed' })).toBeVisible();

  await user.click(advanced);
  expect(advanced).toHaveAttribute('aria-expanded', 'true');
  await user.click(within(card).getByRole('switch', { name: 'Invert left and right' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(calls.some((call) => call.includes('"ptz.invert_pan":true'))).toBe(true);
  });
  expect(calls).toContainEqual(expect.stringMatching(/^PATCH api\/v1\/settings /));
});

test('a refused axis switch opens the closed Advanced group of the global PTZ card', async () => {
  window.location.hash = '#/settings/cameras';
  const box = createMockControlPlane();
  const fetch: Fetch = (input, init) =>
    (init?.method ?? 'GET') === 'PATCH' && input === 'api/v1/settings'
      ? Promise.resolve(
          new Response(
            JSON.stringify({
              status: 422,
              type: PROBLEM_VALIDATION,
              title: 'A setting cannot be saved',
              errors: [{ path: 'ptz.invert_tilt', message: 'Not now.', cameraId: null }],
            }),
            { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
          ),
        )
      : box.fetch(input, init);
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  // No pause between keystrokes: the panel's renders are what take the time.
  const user = userEvent.setup({ delay: null });
  const card = await screen.findByRole('region', { name: 'PTZ' });
  const advanced = within(card).getByRole('button', { name: 'Advanced' });
  await user.click(advanced);
  await user.click(within(card).getByRole('switch', { name: 'Invert up and down' }));
  await user.click(advanced);
  expect(advanced).toHaveAttribute('aria-expanded', 'false');

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(advanced).toHaveAttribute('aria-expanded', 'true');
  });
  expect(within(card).getByRole('switch', { name: 'Invert up and down' })).toHaveAttribute(
    'aria-invalid',
    'true',
  );
});

test('a camera with the Absolute move mode shows its two measured shares, unset as the built-in ones, and offers the calibration', async () => {
  const { user, form } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });

  const pan = within(section).getByRole('spinbutton', { name: 'Picture width, share of pan' });
  const tilt = within(section).getByRole('spinbutton', { name: 'Picture height, share of tilt' });
  expect(pan).toHaveValue(null);
  expect(pan).toHaveAttribute('placeholder', '0.25, built in');
  expect(tilt).toHaveAttribute('placeholder', '0.15, built in');
  // Its words are behind the row's (i), not under the button.
  expect(
    within(section).getByRole('button', { name: 'More about Calibration' }),
  ).toHaveAccessibleDescription(/Calibrate at the tilt you usually watch at/);
  expect(
    within(section).queryByText(/Calibrate at the tilt you usually watch at/, {
      ignore: '[role="tooltip"]',
    }),
  ).toBeNull();

  // The calibration runs on the camera's large picture in Live, started by the address.
  await user.click(within(section).getByRole('button', { name: 'Calibrate click to move…' }));
  expect(window.location.hash).toBe('#/live/yard?calibrate=ptz');
});

test('the shares and the calibration show only for the modes that aim with them, Auto and Absolute', async () => {
  const { user, form } = await openCamera('Yard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  expect(
    within(section).getByRole('button', { name: 'Calibrate click to move…' }),
  ).toBeInTheDocument();

  await user.click(within(section).getByRole('radio', { name: 'FOV' }));
  expect(within(section).queryByRole('button', { name: 'Calibrate click to move…' })).toBeNull();
  expect(
    within(section).queryByRole('spinbutton', { name: 'Picture width, share of pan' }),
  ).toBeNull();

  await user.click(within(section).getByRole('radio', { name: 'Absolute' }));
  expect(
    within(section).getByRole('button', { name: 'Calibrate click to move…' }),
  ).toBeInTheDocument();
});

test('a camera without the Absolute move mode has no calibration, and the global PTZ card has no shares', async () => {
  const { form } = await openCamera('Orchard');
  const section = await within(form).findByRole('region', { name: 'PTZ' });
  expect(within(section).getByRole('radio', { name: 'Joystick' })).toBeInTheDocument();
  expect(within(section).queryByRole('button', { name: 'Calibrate click to move…' })).toBeNull();
  cleanup();

  window.location.hash = '#/settings/cameras';
  const box = createMockControlPlane();
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <Routed />
    </ApiContext>,
  );
  const card = await screen.findByRole('region', { name: 'PTZ' });
  expect(within(card).getByRole('radio', { name: 'Joystick' })).toBeInTheDocument();
  expect(
    within(card).queryByRole('spinbutton', { name: 'Picture width, share of pan' }),
  ).toBeNull();
});

test('a camera that moves one axis at a time says so in its test record, without calling it not offered', () => {
  const caps = {
    tested: true,
    testedAt: '2026-10-29T10:00:00Z',
    canMove: true,
    canReportPosition: true,
    canAbsolute: true,
    canSavePreset: true,
    canRemovePreset: true,
    canMoveDiagonally: false,
    homeWorks: true,
    reasons: { canMoveDiagonally: 'The camera moves on one axis at a time.' },
  } as unknown as PtzCapabilities;
  render(<PtzCapabilityList caps={caps} />);
  const diagonal = screen.getByText(/Moves diagonally/);
  expect(diagonal).toHaveTextContent('one axis at a time');
  expect(diagonal).not.toHaveTextContent('not offered');
});

test('a test record from an older box, with no diagonal check, counts diagonal as passed', () => {
  const caps = {
    tested: true,
    testedAt: '2026-10-29T10:00:00Z',
    canMove: true,
    canReportPosition: true,
    canAbsolute: true,
    canSavePreset: true,
    canRemovePreset: true,
    homeWorks: true,
    reasons: {},
  } as unknown as PtzCapabilities;
  render(<PtzCapabilityList caps={caps} />);
  expect(screen.getByText(/Moves diagonally/)).toHaveTextContent('passed');
});

test('a camera the test could not see move is not said to pass moving or moving diagonally', () => {
  // Took every move, tells no position, and its picture was not available: nothing confirmed it moved (2026-12-08).
  const caps = {
    tested: true,
    testedAt: '2026-12-08T10:00:00Z',
    canMove: false,
    moveUnchecked: true,
    notSeenToMove: true,
    canReportPosition: false,
    canAbsolute: false,
    canSavePreset: false,
    canRemovePreset: false,
    canMoveDiagonally: true,
    homeWorks: false,
    reasons: {
      canMove: 'Bullseye could not confirm that it moved.',
      canMoveDiagonally: 'Not checked, because the camera was not seen to move.',
    },
  } as unknown as PtzCapabilities;
  render(<PtzCapabilityList caps={caps} />);
  const moves = screen.getByText(/Moves when told to/);
  const diagonal = screen.getByText(/Moves diagonally/);
  expect(moves).not.toHaveTextContent('passed');
  expect(moves).toHaveTextContent('could not confirm');
  expect(diagonal).not.toHaveTextContent('passed');
  expect(diagonal).toHaveTextContent('not checked');
  expect(diagonal).toHaveTextContent('not seen to move');
});
