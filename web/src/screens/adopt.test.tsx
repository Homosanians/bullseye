import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockControlPlane } from '../api/mock';
import type { StreamTest, StreamTestResult } from '../api/types';
import { AdoptModal } from './AdoptModal';

interface Call {
  method: string;
  path: string;
  body: string | null;
}

type User = ReturnType<typeof userEvent.setup>;

function renderModal(override: Partial<ApiClient> = {}, wrap?: (fetch: Fetch) => Fetch) {
  const box = createMockControlPlane();
  const calls: Call[] = [];
  const recording: Fetch = (input, init) => {
    calls.push({
      method: init?.method ?? 'GET',
      path: input.replace(/^api\/v1\//, ''),
      body: typeof init?.body === 'string' ? init.body : null,
    });
    return box.fetch(input, init);
  };
  const client = { ...createApiClient({ fetch: wrap ? wrap(recording) : recording }), ...override };
  const onAdopted = vi.fn();
  render(
    <ApiContext value={client}>
      <AdoptModal onClose={() => undefined} onAdopted={onAdopted} />
    </ApiContext>,
  );
  return { box, calls, onAdopted };
}

const problemResponse = (status: number, body: object) =>
  Promise.resolve(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    }),
  );

async function toTestStep(user: User) {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  const login = screen.getByRole('dialog', { name: 'New camera found' });
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Assign streams' })).getByRole('button', {
      name: 'Continue',
    }),
  );
  return screen.findByRole('dialog', { name: 'Test streams' });
}

const connected = (
  role: 'main' | 'sub',
  extra: Partial<StreamTestResult> = {},
): StreamTestResult => ({
  role,
  connected: true,
  codec: 'hvc1.1.6.L150.90',
  width: 3840,
  height: 2160,
  frameRate: 20,
  gopSeconds: 2,
  bitrateKbps: 6000,
  problem: null,
  ...extra,
});

const refusedSub: StreamTestResult = {
  role: 'sub',
  connected: false,
  codec: null,
  width: null,
  height: null,
  frameRate: null,
  gopSeconds: null,
  bitrateKbps: null,
  problem: 'The camera refused the login for this stream.',
};

const answer = (
  streams: StreamTestResult[],
  passed = true,
  perDay: number | null = 70.2e9,
): StreamTest => ({ passed, storageBytesPerDay: perDay, streams });

async function openManual(user: User) {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(within(find).getByRole('button', { name: 'Camera without ONVIF' }));
  return screen.getByRole('dialog', { name: 'Add by stream address' });
}

const rowsOf = (step: HTMLElement) =>
  within(step)
    .getAllByRole('row')
    .slice(1)
    .map((row) => row.textContent);

test('the test step measures both streams, estimates the storage and then lets recording start', async () => {
  const user = userEvent.setup();
  const { onAdopted } = renderModal();

  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  expect(rowsOf(step)).toEqual([
    'MainH.265, 3840×2160, 20 fpsKeyframe every 2 s6.0 Mbit/s',
    'SubH.264, 640×360, 15 fpsKeyframe every 2 s0.5 Mbit/s',
  ]);
  expect(
    within(step).getByText('About 70 GB a day for both streams, 2.1 TB for 30 days.'),
  ).toBeInTheDocument();
  expect(within(step).getByRole('figure')).toBeInTheDocument();
  expect(within(step).getByRole('status')).toHaveTextContent('Both streams work.');

  await user.click(within(step).getByRole('button', { name: 'Start recording' }));
  expect(onAdopted).toHaveBeenCalledWith(expect.objectContaining({ id: 'barn' }));
});

test('a stream that does not connect is named with the reason and recording cannot start', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(answer([connected('main'), refusedSub], false, null));
  renderModal({ testAdoption });

  const step = await toTestStep(user);

  expect(await within(step).findByRole('alert')).toHaveTextContent(
    'Sub: The camera refused the login for this stream.',
  );
  expect(rowsOf(step)).toEqual([
    'MainH.265, 3840×2160, 20 fpsKeyframe every 2 s6.0 Mbit/s',
    'SubNot connected',
  ]);
  expect(within(step).queryByText(/a day for/)).not.toBeInTheDocument();
  expect(within(step).getByRole('status')).toBeEmptyDOMElement();
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  expect(testAdoption).toHaveBeenCalledTimes(2);
});

test('a stream that did not connect and gave no reason still gets a sentence', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(answer([connected('main'), { ...refusedSub, problem: null }], false, null));
  renderModal({ testAdoption });

  const step = await toTestStep(user);

  expect(await within(step).findByRole('alert')).toHaveTextContent(
    'Sub: The stream did not connect.',
  );
});

test('while the test runs the step says so and neither button can be pressed', async () => {
  const user = userEvent.setup();
  renderModal({ testAdoption: () => new Promise(() => undefined) });

  const step = await toTestStep(user);

  expect(within(step).getByRole('status')).toHaveTextContent(
    'Connecting to both streams and measuring them. This takes up to twenty seconds.',
  );
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  expect(within(step).getByRole('button', { name: 'Test again' })).toBeDisabled();
  expect(within(step).queryByRole('figure')).not.toBeInTheDocument();
});

test('a test that cannot be run is said in words and can be run again', async () => {
  const user = userEvent.setup();
  let failing = true;
  renderModal({}, (fetch) => (input, init) => {
    if (failing && input.endsWith('/test')) {
      return problemResponse(503, {
        type: 'urn:bullseye:problem:media-core-unavailable',
        title: 'The recorder is not running',
      });
    }
    return fetch(input, init);
  });

  const step = await toTestStep(user);

  expect(await within(step).findByRole('alert')).toHaveTextContent('The recorder is not running');
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  expect(within(step).getByRole('button', { name: 'Test again' })).toBeEnabled();
  expect(within(step).queryByRole('table')).not.toBeInTheDocument();

  failing = false;
  await user.click(within(step).getByRole('button', { name: 'Test again' }));

  await waitFor(() => {
    expect(within(step).getByRole('button', { name: 'Start recording' })).toBeEnabled();
  });
  expect(within(step).queryByRole('alert')).not.toBeInTheDocument();
});

test('a failed start of recording is shown and the test result stays', async () => {
  const user = userEvent.setup();
  renderModal(
    {},
    (fetch) => (input, init) =>
      input.endsWith('/confirm')
        ? problemResponse(409, {
            type: 'urn:bullseye:problem:camera-exists',
            title: 'This camera is added already',
          })
        : fetch(input, init),
  );
  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  await user.click(within(step).getByRole('button', { name: 'Start recording' }));

  expect(await within(step).findByRole('alert')).toHaveTextContent('This camera is added already');
  expect(within(step).getByRole('table', { name: 'Measured streams' })).toBeInTheDocument();
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeEnabled();
});

test('a slow keyframe interval is explained, a short one is not', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValueOnce(answer([connected('main', { gopSeconds: 4 })]))
    .mockResolvedValueOnce(answer([connected('main', { gopSeconds: 4.5 })]));
  renderModal({ testAdoption });
  const step = await toTestStep(user);
  const note = /A keyframe every few seconds makes a tile start more slowly/;

  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(within(step).queryByText(note)).not.toBeInTheDocument();

  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  expect(await within(step).findByText(note)).toBeInTheDocument();
  expect(rowsOf(step)[0]).toContain('Keyframe every 4.5 s');
});

test('the estimate switches to terabytes from one terabyte, and one stream says so', async () => {
  const user = userEvent.setup();
  const testAdoption = vi.fn().mockResolvedValue(answer([connected('main')], true, 999e9));
  renderModal({ testAdoption });

  const step = await toTestStep(user);

  expect(
    await within(step).findByText('About 999 GB a day for the stream, 30.0 TB for 30 days.'),
  ).toBeInTheDocument();
});

test('the estimate in terabytes when a day alone is a terabyte', async () => {
  const user = userEvent.setup();
  const testAdoption = vi.fn().mockResolvedValue(answer([connected('main')], true, 1.5e12));
  renderModal({ testAdoption });

  const step = await toTestStep(user);

  expect(
    await within(step).findByText('About 1.5 TB a day for the stream, 45.0 TB for 30 days.'),
  ).toBeInTheDocument();
});

test('a codec string from the server is shown in words, an unknown one is not shown raw', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(
      answer([connected('main', { codec: 'avc1.64001E' }), connected('sub', { codec: 'mjpeg-x' })]),
    );
  renderModal({ testAdoption });

  const step = await toTestStep(user);

  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(rowsOf(step)[0]).toContain('H.264, 3840×2160, 20 fps');
  expect(rowsOf(step)[1]).toContain('Other codec, 3840×2160, 20 fps');
  expect(step).not.toHaveTextContent('mjpeg-x');
});

test('a camera without ONVIF is added by its stream addresses, with the server’s complaints at the fields', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);
  const complaint = 'Must be an rtsp:// or rtsps:// address without a login in it.';

  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  await user.type(
    within(manual).getByLabelText('Main stream address'),
    'rtsp://user:pw@192.0.2.80/main',
  );
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  expect(await within(manual).findByText(complaint)).toBeInTheDocument();
  const address = within(manual).getByLabelText('Main stream address');
  expect(address).toBeInvalid();
  expect(address).toHaveAccessibleDescription(complaint);
  expect(address).toHaveFocus();
  expect(within(manual).getByLabelText('Name')).toBeValid();
  // The address that was typed is not repeated anywhere in the page.
  expect(manual.querySelector('p')).not.toHaveTextContent('user:pw');
  expect(within(manual).queryByRole('alert')).not.toBeInTheDocument();

  // Editing the field takes its complaint away.
  await user.type(address, 'x');
  expect(address).toBeValid();
  expect(within(manual).queryByText(complaint)).not.toBeInTheDocument();

  await user.clear(address);
  await user.type(address, 'rtsp://192.0.2.80/main');
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  // One stream: there is nothing to assign, so the wizard goes straight to the test.
  expect(await screen.findByRole('dialog', { name: 'Test streams' })).toBeInTheDocument();
});

test('the manual form waits for a name and a main address and uses no browser bubbles', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);
  const next = within(manual).getByRole('button', { name: 'Continue' });

  expect(manual.querySelector('form')).toHaveAttribute('novalidate');
  expect(next).toBeDisabled();
  await user.type(within(manual).getByLabelText('Name'), '   ');
  await user.type(within(manual).getByLabelText('Main stream address'), 'rtsp://192.0.2.80/a');
  expect(next).toBeDisabled();
  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  expect(next).toBeEnabled();
  await user.clear(within(manual).getByLabelText('Main stream address'));
  expect(next).toBeDisabled();
});

test('the manual form sends the camera password once, empties its field and keeps it out of the address and the page', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal();
  const manual = await openManual(user);
  const password = within(manual).getByLabelText('Camera password (optional)');

  expect(password).toHaveAttribute('type', 'password');
  expect(password).toHaveAttribute('autocomplete', 'new-password');
  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  await user.type(within(manual).getByLabelText('Camera username (optional)'), 'viewer');
  await user.type(password, 'hunter2-hunter2');
  await user.type(
    within(manual).getByLabelText('Main stream address'),
    'rtsp://user:pw@192.0.2.80/main',
  );
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  await within(manual).findByText(/without a login in it/);
  const sent = calls.filter((call) => call.path === 'adoptions/manual');
  expect(sent).toHaveLength(1);
  expect(JSON.parse(sent[0]?.body ?? '{}')).toMatchObject({
    name: 'Old cam',
    username: 'viewer',
    password: 'hunter2-hunter2',
  });
  expect(calls.some((call) => call.path.includes('hunter2'))).toBe(false);
  // Gone from the field; the user types it again for the next attempt.
  expect(password).toHaveValue('');
  expect(document.body).not.toHaveTextContent('hunter2');
  expect(within(manual).getByLabelText('Camera username (optional)')).toHaveValue('viewer');
});

test('a refusal that belongs to no field is shown as a message, and the form can be sent again', async () => {
  const user = userEvent.setup();
  renderModal(
    {},
    (fetch) => (input, init) =>
      input.endsWith('adoptions/manual')
        ? problemResponse(409, {
            type: 'urn:bullseye:problem:camera-exists',
            title: 'This camera is added already',
            detail: 'It is the device Old cam.',
          })
        : fetch(input, init),
  );
  const manual = await openManual(user);
  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  await user.type(within(manual).getByLabelText('Main stream address'), 'rtsp://192.0.2.80/main');

  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  const alert = await within(manual).findByRole('alert');
  expect(alert).toHaveTextContent('This camera is added already');
  expect(alert).toHaveTextContent('It is the device Old cam.');
  expect(within(manual).getByRole('button', { name: 'Continue' })).toBeEnabled();
});

test('with a sub stream address the streams are assigned first', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);
  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  await user.type(within(manual).getByLabelText('Main stream address'), 'rtsp://192.0.2.80/main');
  await user.type(
    within(manual).getByLabelText('Sub stream address (optional)'),
    'rtsp://192.0.2.80/sub',
  );

  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  expect(await screen.findByRole('dialog', { name: 'Assign streams' })).toBeInTheDocument();
});

test('back from the test of a one-stream camera returns to the form, forgets the adoption and keeps what was typed but not the password', async () => {
  const user = userEvent.setup();
  const { box } = renderModal();
  const manual = await openManual(user);
  await user.type(within(manual).getByLabelText('Name'), 'Old cam');
  await user.type(within(manual).getByLabelText('Main stream address'), 'rtsp://192.0.2.80/main');
  await user.type(within(manual).getByLabelText('Camera username (optional)'), 'viewer');
  await user.type(within(manual).getByLabelText('Camera password (optional)'), 'secret-secret');
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));
  const step = await screen.findByRole('dialog', { name: 'Test streams' });
  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(rowsOf(step)).toHaveLength(1);
  expect(within(step).getByText(/a day for the stream, /)).toBeInTheDocument();
  expect(box.openAdoptions()).toHaveLength(1);

  await user.click(within(step).getByRole('button', { name: 'Back' }));

  const again = await screen.findByRole('dialog', { name: 'Add by stream address' });
  expect(within(again).getByLabelText('Name')).toHaveValue('Old cam');
  expect(within(again).getByLabelText('Main stream address')).toHaveValue('rtsp://192.0.2.80/main');
  expect(within(again).getByLabelText('Camera username (optional)')).toHaveValue('viewer');
  expect(within(again).getByLabelText('Camera password (optional)')).toHaveValue('');
  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('back from the manual form returns to the camera list', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);

  await user.click(within(manual).getByRole('button', { name: 'Back' }));

  expect(await screen.findByRole('dialog', { name: 'Add camera' })).toBeInTheDocument();
});

test('the ONVIF login is sent once and is not in the field or the page after a refusal', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  const login = screen.getByRole('dialog', { name: 'New camera found' });
  const proceed = within(login).getByRole('button', { name: 'Proceed' });
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  expect(proceed).toBeDisabled();
  await user.type(within(login).getByLabelText('Password'), 'not-the-password');
  expect(proceed).toBeEnabled();

  await user.click(proceed);

  await within(login).findByRole('alert');
  const sent = calls.filter((call) => call.path === 'adoptions');
  expect(sent).toHaveLength(1);
  expect(JSON.parse(sent[0]?.body ?? '{}')).toMatchObject({ password: 'not-the-password' });
  expect(within(login).getByLabelText('Password')).toHaveValue('');
  expect(proceed).toBeDisabled();
  expect(document.body).not.toHaveTextContent('not-the-password');
});
