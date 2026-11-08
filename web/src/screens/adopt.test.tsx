import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { StrictMode } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockControlPlane } from '../api/mock';
import type { Health, StreamTest, StreamTestResult } from '../api/types';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { AdoptModal } from './AdoptModal';

interface Call {
  method: string;
  path: string;
  body: string | null;
}

type User = ReturnType<typeof userEvent.setup>;

interface RenderOptions {
  override?: Partial<ApiClient>;
  wrap?: (fetch: Fetch) => Fetch;
  strict?: boolean;
  /** Stand-ins for the socket and the media source, so that the preview tile plays. */
  live?: ReturnType<typeof fakeSockets>;
}

afterEach(() => {
  vi.unstubAllGlobals();
});

function renderModal({ override = {}, wrap, strict = false, live }: RenderOptions = {}) {
  if (live) vi.stubGlobal('MediaSource', fakeSourceClass().Source);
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
  // Closing the modal takes it off the page, as the screen that owns it does.
  const view = render(<div />);
  const modal = (
    <ApiContext value={client}>
      <LiveSocketContext value={live?.create}>
        <AdoptModal
          onClose={() => {
            view.unmount();
          }}
          onAdopted={onAdopted}
        />
      </LiveSocketContext>
    </ApiContext>
  );
  view.rerender(strict ? <StrictMode>{modal}</StrictMode> : modal);
  return { box, calls, onAdopted, unmount: view.unmount };
}

const problemResponse = (status: number, body: object) =>
  Promise.resolve(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': 'application/problem+json' },
    }),
  );

const VALIDATION = 'urn:bullseye:problem:validation';

/** Past the optional Tune step, the way most users go. */
async function skipTuning(user: User) {
  const tune = await screen.findByRole('dialog', { name: 'Tune streams' });
  await user.click(within(tune).getByRole('button', { name: 'Skip' }));
}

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
  await skipTuning(user);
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

const health = (totalDays: number): Health => ({
  status: 'ok',
  alerts: [],
  storage: {
    limitBytes: 1,
    usedBytes: 0,
    filesystemBytes: null,
    reachDays: null,
    totalDays,
    limitedByFreeSpace: false,
    strategy: 'days',
    streams: [],
    deletedCameras: [],
  },
});

async function openManual(user: User) {
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(within(find).getByRole('button', { name: 'Add without ONVIF' }));
  return screen.getByRole('dialog', { name: 'Add by stream address' });
}

/** Types a name and a main address (and a sub address when given) and sends the form. */
async function sendManual(
  user: User,
  manual: HTMLElement,
  addresses: { main: string; sub?: string },
  extra: { username?: string; password?: string } = {},
) {
  await user.type(within(manual).getByLabelText('Name', { exact: true }), 'Old cam');
  await user.type(within(manual).getByLabelText('Main stream address'), addresses.main);
  if (addresses.sub) {
    await user.type(within(manual).getByLabelText('Sub stream address (optional)'), addresses.sub);
  }
  if (extra.username) {
    await user.type(within(manual).getByLabelText('Camera username (optional)'), extra.username);
  }
  if (extra.password) {
    await user.type(within(manual).getByLabelText('Camera password (optional)'), extra.password);
  }
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));
}

const rowsOf = (step: HTMLElement) =>
  within(step)
    .getAllByRole('row')
    .slice(1)
    .map((row) => row.textContent);

/** The first live region: the progress and result line (the second one holds the estimate). */
const statusOf = (step: HTMLElement) => within(step).getAllByRole('status')[0];

/**
 * Everything the dialog shows or says apart from what sits in its inputs: text, and every
 * attribute (labels, titles, descriptions). A typed address or password must not be in it.
 */
function aroundTheInputs(dialog: HTMLElement): string {
  const copy = dialog.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('input, textarea, select').forEach((field) => {
    field.remove();
  });
  return copy.outerHTML;
}

// ---------- The test step ----------

test('the test step measures both streams, estimates the storage and then lets recording start', async () => {
  const user = userEvent.setup();
  const { onAdopted } = renderModal();

  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  expect(rowsOf(step)).toEqual([
    'MainH.265, 3840×2160, 20 fpsKeyframe every 2 s, 6.0 Mbit/s',
    'SubH.264, 640×360, 15 fpsKeyframe every 2 s, 0.5 Mbit/s',
  ]);
  expect(
    within(step).getByText('About 70 GB a day for both streams, 2.1 TB for 30 days.'),
  ).toBeInTheDocument();
  expect(statusOf(step)).toHaveTextContent('Both streams work.');
  expect(within(step).getByRole('figure', { name: 'Barn' })).toBeInTheDocument();

  await user.click(within(step).getByRole('button', { name: 'Start recording' }));
  expect(onAdopted).toHaveBeenCalledWith(expect.objectContaining({ id: 'barn' }));
});

test('a single adoption sends the name that was typed, and refuses one a device has', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal();

  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });
  const field = within(step).getByLabelText('Name');
  expect(field).toHaveValue('Barn');

  // The mock has a Gate: the name is refused at the field and recording cannot start.
  await user.clear(field);
  await user.type(field, 'gate');
  expect(within(step).getByText('Another camera already has this name.')).toBeVisible();
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();

  await user.clear(field);
  await user.type(field, '  Frontage ');
  await user.click(within(step).getByRole('button', { name: 'Start recording' }));
  await waitFor(() => {
    expect(calls.find((call) => call.path.endsWith('/confirm'))?.body).toBe(
      JSON.stringify({ name: 'Frontage' }),
    );
  });
});

// ---------- The preview ----------

const previewSocket = (live: ReturnType<typeof fakeSockets>, stream: string) =>
  waitFor(() => {
    const socket = live.opened.findLast((candidate) =>
      candidate.url.endsWith(`/adoptions/adoption-1/preview/${stream}`),
    );
    if (!socket) throw new Error(`no preview socket for ${stream}`);
    return socket;
  });

test('the preview plays the sub stream of the adoption by default, and the main stream when picked', async () => {
  const user = userEvent.setup();
  const live = fakeSockets();
  renderModal({ live });

  const step = await toTestStep(user);
  const sub = await previewSocket(live, 'sub');
  expect(live.opened.some((socket) => socket.url.endsWith('/preview/main'))).toBe(false);

  await user.click(within(step).getByRole('radio', { name: 'Main' }));

  const main = await previewSocket(live, 'main');
  expect(main).not.toBe(sub);
  await waitFor(() => {
    expect(sub.closed).toBe(true);
  });
});

test('the preview of a one-stream camera is its main stream', async () => {
  const user = userEvent.setup();
  const live = fakeSockets();
  renderModal({
    live,
    override: { testAdoption: () => Promise.resolve(answer([connected('main')])) },
  });

  const step = await toTestStep(user);

  await previewSocket(live, 'main');
  expect(live.opened.some((socket) => socket.url.endsWith('/preview/sub'))).toBe(false);
  // One stream: nothing to switch between.
  expect(within(step).queryByRole('radio')).not.toBeInTheDocument();
});

test('a browser that cannot play the camera does not stop the wizard', async () => {
  const user = userEvent.setup();
  const live = fakeSockets();
  const { onAdopted } = renderModal({ live });
  // No media source at all in this browser.
  vi.stubGlobal('MediaSource', undefined);

  const step = await toTestStep(user);

  const tile = await within(step).findByRole('figure', { name: 'Barn' });
  expect(tile).toHaveTextContent('Cannot play');
  expect(live.opened).toHaveLength(0);
  expect(within(step).queryByRole('alert')).not.toBeInTheDocument();
  await user.click(within(step).getByRole('button', { name: 'Start recording' }));
  expect(onAdopted).toHaveBeenCalled();
});

test('the preview socket is closed when the test runs again, on Back, on every way out and on unmount', async () => {
  const user = userEvent.setup();
  const live = fakeSockets();
  const { unmount } = renderModal({ live });
  const step = await toTestStep(user);
  const first = await previewSocket(live, 'sub');

  // Test again: the tile goes while the test runs.
  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  await waitFor(() => {
    expect(first.closed).toBe(true);
  });
  const second = await waitFor(() => {
    const socket = live.opened.findLast((candidate) => candidate.url.endsWith('/preview/sub'));
    if (!socket || socket === first) throw new Error('no new socket');
    return socket;
  });
  expect(second.closed).toBe(false);

  // Back to the roles.
  await user.click(within(step).getByRole('button', { name: 'Back' }));
  await waitFor(() => {
    expect(second.closed).toBe(true);
  });
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Assign streams' })).getByRole('button', {
      name: 'Continue',
    }),
  );
  await skipTuning(user);
  const third = await waitFor(() => {
    const socket = live.opened.findLast((candidate) => candidate.url.endsWith('/preview/sub'));
    if (!socket || socket === second) throw new Error('no new socket');
    return socket;
  });

  // The screen goes away.
  unmount();
  expect(third.closed).toBe(true);
});

test.each([
  ['Escape', (user: User) => user.keyboard('{Escape}')],
  ['the close button', (user: User) => user.click(screen.getByRole('button', { name: 'Close' }))],
])('the preview socket is closed when the wizard is closed with %s', async (_name, leave) => {
  const user = userEvent.setup();
  const live = fakeSockets();
  renderModal({ live });
  await toTestStep(user);
  const socket = await previewSocket(live, 'sub');

  await leave(user);

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(socket.closed).toBe(true);
});

test('a preview is not started for a test that failed', async () => {
  const user = userEvent.setup();
  const live = fakeSockets();
  renderModal({
    live,
    override: {
      testAdoption: () => Promise.resolve(answer([connected('main'), refusedSub], false, null)),
    },
  });

  const step = await toTestStep(user);
  await within(step).findByRole('alert');

  expect(live.opened).toHaveLength(0);
  expect(within(step).queryByRole('figure')).not.toBeInTheDocument();
});

test('a stream that does not connect is named with the reason, recording cannot start and there is no preview', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(answer([connected('main'), refusedSub], false, null));
  renderModal({ override: { testAdoption } });

  const step = await toTestStep(user);

  expect(await within(step).findByRole('alert')).toHaveTextContent(
    'Sub: The camera refused the login for this stream.',
  );
  expect(rowsOf(step)).toEqual([
    'MainH.265, 3840×2160, 20 fpsKeyframe every 2 s, 6.0 Mbit/s',
    'SubNot connected',
  ]);
  expect(within(step).queryByText(/a day for/)).not.toBeInTheDocument();
  expect(within(step).queryByRole('figure')).not.toBeInTheDocument();
  expect(statusOf(step)).toBeEmptyDOMElement();
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  expect(testAdoption).toHaveBeenCalledTimes(2);
});

test('a stream that did not connect and gave no reason still gets a sentence', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(answer([connected('main'), { ...refusedSub, problem: null }], false, null));
  renderModal({ override: { testAdoption } });

  const step = await toTestStep(user);

  expect(await within(step).findByRole('alert')).toHaveTextContent(
    'Sub: The stream did not connect.',
  );
});

test('a stream that connected but has a problem is named too', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(
      answer(
        [connected('main'), connected('sub', { problem: 'No picture arrived in time.' })],
        false,
        null,
      ),
    );
  renderModal({ override: { testAdoption } });

  const step = await toTestStep(user);

  const alert = await within(step).findByRole('alert');
  expect(alert).toHaveTextContent('Sub: No picture arrived in time.');
  expect(alert).not.toHaveTextContent('Main:');
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
});

test('a test that did not pass with no stream to blame says so', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValue(answer([connected('main'), connected('sub')], false, null));
  renderModal({ override: { testAdoption } });

  const step = await toTestStep(user);

  const alert = await within(step).findByRole('alert');
  expect(alert).toHaveTextContent('The test did not pass');
  expect(alert).toHaveTextContent('check the stream settings of the camera');
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  expect(within(step).queryByRole('figure')).not.toBeInTheDocument();
});

test('a test that passed shows no alert', async () => {
  const user = userEvent.setup();
  renderModal();

  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  expect(within(step).queryByRole('alert')).not.toBeInTheDocument();
});

test('while the test runs the step says so, nothing old is shown and neither button can be pressed', async () => {
  const user = userEvent.setup();
  renderModal({ override: { testAdoption: () => new Promise(() => undefined) } });

  const step = await toTestStep(user);

  expect(statusOf(step)).toHaveTextContent(
    'Connecting to both streams and measuring them. This takes up to twenty seconds.',
  );
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeDisabled();
  expect(within(step).getByRole('button', { name: 'Test again' })).toBeDisabled();
  expect(within(step).queryByRole('figure')).not.toBeInTheDocument();
  // The focus rests on the dialog, not on a button that leaves the step.
  expect(step).toHaveFocus();
});

test('Test again takes the old result away while it runs', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValueOnce(answer([connected('main'), refusedSub], false, null))
    .mockImplementation(() => new Promise(() => undefined));
  renderModal({ override: { testAdoption } });
  const step = await toTestStep(user);
  await within(step).findByRole('alert');

  await user.click(within(step).getByRole('button', { name: 'Test again' }));

  expect(within(step).queryByRole('alert')).not.toBeInTheDocument();
  expect(within(step).queryByRole('table')).not.toBeInTheDocument();
});

test('focus goes to Start recording after a pass and to the explanation after a failure', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValueOnce(answer([connected('main'), refusedSub], false, null))
    .mockResolvedValue(answer([connected('main'), connected('sub')]));
  renderModal({ override: { testAdoption } });
  const step = await toTestStep(user);

  const alert = await within(step).findByRole('alert');
  expect(alert).toHaveFocus();

  await user.click(within(step).getByRole('button', { name: 'Test again' }));

  await waitFor(() => {
    expect(within(step).getByRole('button', { name: 'Start recording' })).toHaveFocus();
  });
});

test('a test that cannot be run is said in words and can be run again', async () => {
  const user = userEvent.setup();
  let failing = true;
  renderModal({
    wrap: (fetch) => (input, init) => {
      if (failing && input.endsWith('/test')) {
        return problemResponse(503, {
          type: 'urn:bullseye:problem:media-core-unavailable',
          title: 'The recorder is not running',
        });
      }
      return fetch(input, init);
    },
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
  renderModal({
    wrap: (fetch) => (input, init) =>
      input.endsWith('/confirm')
        ? problemResponse(409, {
            type: 'urn:bullseye:problem:camera-exists',
            title: 'This camera is added already',
          })
        : fetch(input, init),
  });
  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  await user.click(within(step).getByRole('button', { name: 'Start recording' }));

  expect(await within(step).findByRole('alert')).toHaveTextContent('This camera is added already');
  expect(within(step).getByRole('table', { name: 'Measured streams' })).toBeInTheDocument();
  expect(within(step).getByRole('button', { name: 'Start recording' })).toBeEnabled();
});

test('while recording starts the button says so', async () => {
  const user = userEvent.setup();
  renderModal({
    wrap: (fetch) => (input, init) =>
      input.endsWith('/confirm') ? new Promise(() => undefined) : fetch(input, init),
  });
  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  await user.click(within(step).getByRole('button', { name: 'Start recording' }));

  // The button keeps its label and turns busy past the delay (README rule 24).
  expect(within(step).getByRole('button', { name: 'Start recording' })).not.toHaveTextContent('…');
  expect(within(step).getByRole('button', { name: 'Back' })).toBeDisabled();
});

test('React running the effect twice does not test the camera twice', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal({ strict: true });

  const step = await toTestStep(user);
  await within(step).findByRole('table', { name: 'Measured streams' });

  expect(calls.filter((call) => call.path.endsWith('/test'))).toHaveLength(1);
  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  await waitFor(() => {
    expect(calls.filter((call) => call.path.endsWith('/test'))).toHaveLength(2);
  });
});

test('a slow keyframe interval is explained, a short one is not', async () => {
  const user = userEvent.setup();
  const testAdoption = vi
    .fn()
    .mockResolvedValueOnce(answer([connected('main', { gopSeconds: 4 })]))
    .mockResolvedValueOnce(answer([connected('main', { gopSeconds: 4.5 })]));
  renderModal({ override: { testAdoption } });
  const step = await toTestStep(user);
  const note = /A keyframe every few seconds makes a tile start more slowly/;

  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(within(step).queryByText(note)).not.toBeInTheDocument();

  await user.click(within(step).getByRole('button', { name: 'Test again' }));
  expect(await within(step).findByText(note)).toBeInTheDocument();
  expect(rowsOf(step)[0]).toContain('Keyframe every 4.5 s');
});

test.each([
  [999e9, 'About 999 GB a day for the stream, 30.0 TB for 30 days.'],
  [1.5e12, 'About 1.5 TB a day for the stream, 45.0 TB for 30 days.'],
  [999.6e9, 'About 1.0 TB a day for the stream, 30.0 TB for 30 days.'],
  [2.5e9, 'About 2.5 GB a day for the stream, 75 GB for 30 days.'],
  [0.4e9, 'Less than 1 GB a day for the stream, 12 GB for 30 days.'],
  [0.01e9, 'Less than 1 GB a day for the stream, less than 1 GB for 30 days.'],
])('the estimate for %d bytes a day reads "%s"', async (perDay, sentence) => {
  const user = userEvent.setup();
  renderModal({
    override: { testAdoption: () => Promise.resolve(answer([connected('main')], true, perDay)) },
  });

  const step = await toTestStep(user);

  expect(await within(step).findByText(sentence)).toBeInTheDocument();
});

test('the estimate is for the days the box keeps footage, 30 when that cannot be read', async () => {
  const user = userEvent.setup();
  renderModal({ override: { getHealth: () => Promise.resolve(health(60)) } });

  const step = await toTestStep(user);

  expect(
    await within(step).findByText('About 70 GB a day for both streams, 4.2 TB for 60 days.'),
  ).toBeInTheDocument();
});

test('the estimate falls back to 30 days when the health cannot be read', async () => {
  const user = userEvent.setup();
  renderModal({ override: { getHealth: () => Promise.reject(new Error('no')) } });

  const step = await toTestStep(user);

  expect(
    await within(step).findByText('About 70 GB a day for both streams, 2.1 TB for 30 days.'),
  ).toBeInTheDocument();
});

test('a bitrate that was not measured is said in its row and in place of the estimate', async () => {
  const user = userEvent.setup();
  renderModal({
    override: {
      testAdoption: () =>
        Promise.resolve(answer([connected('main', { bitrateKbps: null })], true, null)),
    },
  });

  const step = await toTestStep(user);

  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(rowsOf(step)[0]).toContain('Bitrate not measured');
  expect(
    within(step).getByText('The storage cannot be estimated: a bitrate was not measured.'),
  ).toBeInTheDocument();
});

test('a codec string from the server is shown in words, an unknown one is not shown raw', async () => {
  const user = userEvent.setup();
  renderModal({
    override: {
      testAdoption: () =>
        Promise.resolve(
          answer([
            // The digits 265 are in the string; the prefix says what it is.
            connected('main', { codec: 'avc1.64002650' }),
            connected('sub', { codec: 'mjpeg-x' }),
          ]),
        ),
    },
  });

  const step = await toTestStep(user);

  await within(step).findByRole('table', { name: 'Measured streams' });
  expect(rowsOf(step)[0]).toContain('H.264, 3840×2160, 20 fps');
  expect(rowsOf(step)[1]).toContain('Other codec, 3840×2160, 20 fps');
  expect(step).not.toHaveTextContent('mjpeg-x');
});

// ---------- The manual form ----------

test('a camera without ONVIF is added by its stream addresses, with the server’s complaints at the fields', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);
  const complaint =
    'Must be an rtsp:// address, with no login in its path: put the login in the login fields, or before the host (rtsp://user:password@host/…).';

  await sendManual(user, manual, { main: 'rtsp://192.0.2.80/live;password=pw/main' });

  expect(await within(manual).findByText(complaint)).toBeInTheDocument();
  const address = within(manual).getByLabelText('Main stream address');
  expect(address).toBeInvalid();
  expect(address).toHaveAccessibleDescription(complaint);
  expect(address).toHaveFocus();
  expect(within(manual).getByLabelText('Name', { exact: true })).toBeValid();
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

test('the typed address and password are nowhere in the dialog but in their inputs', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);

  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/live;password=pw/main' },
    { username: 'viewer', password: 'hunter2-hunter2' },
  );
  await within(manual).findByText(/with no login in its path/);

  const around = aroundTheInputs(manual);
  expect(around).not.toContain('password=pw');
  expect(around).not.toContain('192.0.2.80');
  expect(around).not.toContain('hunter2');
  expect(document.body.textContent).not.toContain('hunter2');
  // The guard does look at the dialog: its own words are in it.
  expect(around).toContain('with no login in its path');
});

test('a refusal that belongs to no field shows its words and still leaves the address out', async () => {
  const user = userEvent.setup();
  renderModal({
    wrap: (fetch) => (input, init) =>
      input.endsWith('adoptions/manual')
        ? problemResponse(422, {
            type: VALIDATION,
            title: 'The camera cannot be added like this',
            errors: [
              { path: 'username', message: 'The user name is too long.' },
              { path: 'mainAddress', message: 'Must be an rtsp:// address.' },
            ],
          })
        : fetch(input, init),
  });
  const manual = await openManual(user);

  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/live;password=pw/main' },
    { password: 'hunter2-hunter2' },
  );

  const alert = await within(manual).findByRole('alert');
  expect(alert).toHaveTextContent('The camera cannot be added like this');
  expect(alert).toHaveTextContent('The user name is too long.');
  expect(within(manual).getByLabelText('Main stream address')).toHaveAccessibleDescription(
    'Must be an rtsp:// address.',
  );
  const around = aroundTheInputs(manual);
  expect(around).not.toContain('password=pw');
  expect(around).not.toContain('hunter2');
});

test('the manual form waits for a name and a main address and uses no browser bubbles', async () => {
  const user = userEvent.setup();
  renderModal();
  const manual = await openManual(user);
  const next = within(manual).getByRole('button', { name: 'Continue' });

  expect(manual.querySelector('form')).toHaveAttribute('novalidate');
  expect(next).toBeDisabled();
  await user.type(within(manual).getByLabelText('Name', { exact: true }), '   ');
  await user.type(within(manual).getByLabelText('Main stream address'), 'rtsp://192.0.2.80/a');
  expect(next).toBeDisabled();
  await user.type(within(manual).getByLabelText('Name', { exact: true }), 'Old cam');
  expect(next).toBeEnabled();
  await user.clear(within(manual).getByLabelText('Main stream address'));
  expect(next).toBeDisabled();
});

test('the manual form sends the password and the trimmed user name, and keeps the password out of the address and the page', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal();
  const manual = await openManual(user);
  const password = within(manual).getByLabelText('Camera password (optional)');

  expect(password).toHaveAttribute('type', 'password');
  expect(password).toHaveAttribute('autocomplete', 'new-password');
  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/main' },
    { username: ' viewer ', password: 'hunter2-hunter2' },
  );

  await screen.findByRole('dialog', { name: 'Test streams' });
  const sent = calls.filter((call) => call.path === 'adoptions/manual');
  expect(sent).toHaveLength(1);
  expect(JSON.parse(sent[0]?.body ?? '{}')).toMatchObject({
    name: 'Old cam',
    username: 'viewer',
    password: 'hunter2-hunter2',
  });
  expect(calls.some((call) => call.path.includes('hunter2'))).toBe(false);
  expect(document.body.textContent).not.toContain('hunter2');
});

test('when only the fields were refused the password stays and goes with the next send', async () => {
  const user = userEvent.setup();
  const { calls } = renderModal();
  const manual = await openManual(user);
  const password = within(manual).getByLabelText('Camera password (optional)');

  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/live;password=pw/main' },
    { password: 'hunter2-hunter2' },
  );
  await within(manual).findByText(/with no login in its path/);

  expect(password).toHaveValue('hunter2-hunter2');
  expect(within(manual).queryByText('The password is not kept. Type it again.')).toBeNull();
  const address = within(manual).getByLabelText('Main stream address');
  await user.clear(address);
  await user.type(address, 'rtsp://192.0.2.80/main');
  await user.click(within(manual).getByRole('button', { name: 'Continue' }));

  await screen.findByRole('dialog', { name: 'Test streams' });
  const sent = calls.filter((call) => call.path === 'adoptions/manual');
  expect(sent).toHaveLength(2);
  expect(JSON.parse(sent[1]?.body ?? '{}')).toMatchObject({ password: 'hunter2-hunter2' });
});

test('after any other refusal the password is emptied, and the form says so until it is typed again', async () => {
  const user = userEvent.setup();
  renderModal({
    wrap: (fetch) => (input, init) =>
      input.endsWith('adoptions/manual')
        ? problemResponse(409, {
            type: 'urn:bullseye:problem:camera-exists',
            title: 'This camera is added already',
            detail: 'It is the device Old cam.',
          })
        : fetch(input, init),
  });
  const manual = await openManual(user);
  const password = within(manual).getByLabelText('Camera password (optional)');

  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/main' },
    { password: 'hunter2-hunter2' },
  );

  const alert = await within(manual).findByRole('alert');
  expect(alert).toHaveTextContent('This camera is added already');
  expect(alert).toHaveTextContent('It is the device Old cam.');
  expect(alert).toHaveFocus();
  expect(password).toHaveValue('');
  expect(password).toHaveAccessibleDescription('The password is not kept. Type it again.');
  expect(within(manual).getByRole('button', { name: 'Continue' })).toBeEnabled();

  await user.type(password, 'x');
  expect(within(manual).queryByText('The password is not kept. Type it again.')).toBeNull();
});

test('with a sub stream address the streams are assigned first, and Back from there returns to the form', async () => {
  const user = userEvent.setup();
  const { box } = renderModal();
  const manual = await openManual(user);
  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/main', sub: 'rtsp://192.0.2.80/sub' },
    { username: 'viewer', password: 'secret-secret' },
  );

  const roles = await screen.findByRole('dialog', { name: 'Assign streams' });
  expect(box.openAdoptions()).toHaveLength(1);
  await user.click(within(roles).getByRole('button', { name: 'Back' }));

  const again = await screen.findByRole('dialog', { name: 'Add by stream address' });
  expect(within(again).getByLabelText('Name', { exact: true })).toHaveValue('Old cam');
  expect(within(again).getByLabelText('Sub stream address (optional)')).toHaveValue(
    'rtsp://192.0.2.80/sub',
  );
  expect(within(again).getByLabelText('Camera password (optional)')).toHaveValue('');
  expect(within(again).getByText('The password is not kept. Type it again.')).toBeInTheDocument();
  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('a two-stream camera whose test failed gets back to the form with what was typed', async () => {
  const user = userEvent.setup();
  const { box } = renderModal();
  const manual = await openManual(user);
  // 192.0.2.99 is the mock's camera that refuses the login for its sub stream.
  await sendManual(user, manual, {
    main: 'rtsp://192.0.2.80/main',
    sub: 'rtsp://192.0.2.99/sub',
  });
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Assign streams' })).getByRole('button', {
      name: 'Continue',
    }),
  );
  const step = await screen.findByRole('dialog', { name: 'Test streams' });
  expect(await within(step).findByRole('alert')).toHaveTextContent(
    'Sub: The camera refused the login for this stream.',
  );

  await user.click(within(step).getByRole('button', { name: 'Back' }));
  const roles = await screen.findByRole('dialog', { name: 'Assign streams' });
  await user.click(within(roles).getByRole('button', { name: 'Back' }));

  const again = await screen.findByRole('dialog', { name: 'Add by stream address' });
  expect(within(again).getByLabelText('Sub stream address (optional)')).toHaveValue(
    'rtsp://192.0.2.99/sub',
  );
  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('the roles of an ONVIF camera have no Back', async () => {
  const user = userEvent.setup();
  renderModal();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  const login = screen.getByRole('dialog', { name: 'New camera found' });
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(login).getByLabelText('Password'), MOCK_ONVIF_PASSWORD);
  await user.click(within(login).getByRole('button', { name: 'Proceed' }));

  const roles = await screen.findByRole('dialog', { name: 'Assign streams' });

  expect(within(roles).queryByRole('button', { name: 'Back' })).not.toBeInTheDocument();
});

test('back from the test of a one-stream camera returns to the form, forgets the adoption and keeps what was typed but not the password', async () => {
  const user = userEvent.setup();
  const { box } = renderModal();
  const manual = await openManual(user);
  await sendManual(
    user,
    manual,
    { main: 'rtsp://192.0.2.80/main' },
    { username: 'viewer', password: 'secret-secret' },
  );
  const step = await screen.findByRole('dialog', { name: 'Test streams' });
  await within(step).findByRole('table', { name: 'Measured streams' });
  // The size line and the open adoption follow the table, each a render or a request later: waited for, not read at once.
  await waitFor(() => {
    expect(rowsOf(step)).toHaveLength(1);
  });
  expect(await within(step).findByText(/a day for the stream, /)).toBeInTheDocument();
  await waitFor(() => {
    expect(box.openAdoptions()).toHaveLength(1);
  });

  await user.click(within(step).getByRole('button', { name: 'Back' }));

  const again = await screen.findByRole('dialog', { name: 'Add by stream address' });
  expect(within(again).getByLabelText('Name', { exact: true })).toHaveValue('Old cam');
  expect(within(again).getByLabelText('Main stream address')).toHaveValue('rtsp://192.0.2.80/main');
  expect(within(again).getByLabelText('Camera username (optional)')).toHaveValue('viewer');
  expect(within(again).getByLabelText('Camera password (optional)')).toHaveValue('');
  expect(within(again).getByText('The password is not kept. Type it again.')).toBeInTheDocument();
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

// ---------- Leaving with a manual adoption open ----------

test.each([
  ['Cancel', (user: User) => user.click(screen.getByRole('button', { name: 'Cancel' }))],
  ['Escape', (user: User) => user.keyboard('{Escape}')],
  ['the close button', (user: User) => user.click(screen.getByRole('button', { name: 'Close' }))],
  [
    'a press on the backdrop',
    (user: User) => user.pointer({ keys: '[MouseLeft]', target: screen.getByTestId('scrim') }),
  ],
])('leaving through %s deletes the adoption a manual form created', async (_name, leave) => {
  const user = userEvent.setup();
  const { box, calls } = renderModal();
  const manual = await openManual(user);
  await sendManual(user, manual, {
    main: 'rtsp://192.0.2.80/main',
    sub: 'rtsp://192.0.2.80/sub',
  });
  await screen.findByRole('dialog', { name: 'Assign streams' });
  expect(box.openAdoptions()).toHaveLength(1);

  await leave(user);

  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  await waitFor(() => {
    expect(calls.filter((call) => call.method === 'DELETE')).toHaveLength(1);
  });
  expect(box.openAdoptions()).toEqual([]);
});

test('the screen going away deletes a manual adoption that is at its test', async () => {
  const user = userEvent.setup();
  const { box, unmount } = renderModal();
  const manual = await openManual(user);
  await sendManual(user, manual, { main: 'rtsp://192.0.2.80/main' });
  await screen.findByRole('dialog', { name: 'Test streams' });
  expect(box.openAdoptions()).toHaveLength(1);

  unmount();

  await waitFor(() => {
    expect(box.openAdoptions()).toEqual([]);
  });
});

test('an adoption a manual form creates after the modal was closed is deleted at once', async () => {
  const user = userEvent.setup();
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  const { calls, box } = renderModal({
    wrap: (fetch) => (input, init) =>
      input.endsWith('adoptions/manual') ? held.then(() => fetch(input, init)) : fetch(input, init),
  });
  const manual = await openManual(user);
  await sendManual(user, manual, { main: 'rtsp://192.0.2.80/main' });

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(calls.some((call) => call.method === 'DELETE')).toBe(false);
  release();

  await waitFor(() => {
    expect(calls.some((call) => call.method === 'DELETE')).toBe(true);
  });
  expect(box.openAdoptions()).toEqual([]);
});

// ---------- The ONVIF login ----------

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
  expect(document.body.textContent).not.toContain('not-the-password');
});

test('after a refused login the focus is in the password field, said to be empty, also when the button was clicked', async () => {
  const user = userEvent.setup();
  renderModal();
  const find = await screen.findByRole('dialog', { name: 'Add camera' });
  await user.click(await within(find).findByRole('button', { name: /Barn/ }));
  const login = screen.getByRole('dialog', { name: 'New camera found' });
  const password = within(login).getByLabelText('Password');
  await user.type(within(login).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(password, 'not-the-password');

  await user.click(within(login).getByRole('button', { name: 'Proceed' }));

  await within(login).findByRole('alert');
  expect(password).toHaveFocus();
  expect(password).toHaveAccessibleDescription(/The password is not kept\. Type it again\./);

  await user.type(password, 'x');
  expect(within(login).queryByText('The password is not kept. Type it again.')).toBeNull();
});
