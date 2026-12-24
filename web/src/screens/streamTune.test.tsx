import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME } from '../api/mock';
import type { Device } from '../api/types';
import { chooseOption } from '../test/chooseOption';
import { fakeSourceClass } from '../video/fakes';
import { createMockEncoders } from '../api/mockEncoders';
import { problemsOf, StreamTunePanel, StreamTuneStep, switchCodec, toDraft } from './StreamTune';

/*
 * Stream tuning: the cards of a camera's streams, read from the camera over ONVIF, and the
 * wizard's Tune step. The mock's cameras hold a frame rate above 20 fps down to 20 without a word, and
 * refuse 2560×1440 though they list it.
 */

afterEach(() => {
  vi.unstubAllGlobals();
});

interface Call {
  method: string;
  path: string;
  body: string | null;
}

function setUp() {
  const box = createMockControlPlane();
  const calls: Call[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push({
      method: init?.method ?? 'GET',
      path: input.replace(/^api\/v1\//, ''),
      body: typeof init?.body === 'string' ? init.body : null,
    });
    return box.fetch(input, init);
  };
  return { box, calls, client: createApiClient({ fetch }) };
}

async function renderPanel(measured?: Device['streams']) {
  const { client, calls } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} measured={measured} />
    </ApiContext>,
  );
  await screen.findByRole('combobox', { name: 'Main stream codec' });
  return { calls, device };
}

/** The Apply button of the first card: the main stream's. */
function mainApply(): HTMLElement {
  const button = screen.getAllByRole('button', { name: 'Apply' })[0];
  if (!button) throw new Error('The main stream card has no Apply button');
  return button;
}

/** The busy delay is a CSS animation; jsdom knows its end by the prefixed name. */
function pastTheBusyDelay(button: HTMLElement) {
  fireEvent(button, new Event('webkitAnimationEnd', { bubbles: true }));
}

const puts = (calls: Call[]) => calls.filter((call) => call.method === 'PUT');

test('a card per stream shows what the camera offers: codec, resolution, frame rate, keyframe interval and bitrate', async () => {
  await renderPanel();

  expect(screen.getByRole('combobox', { name: 'Main stream codec' })).toHaveTextContent('H.264');
  expect(screen.getByRole('combobox', { name: 'Main stream resolution' })).toHaveTextContent(
    '1920×1080',
  );
  expect(screen.getByRole('combobox', { name: 'Main stream frame rate' })).toHaveTextContent(
    '20 fps',
  );
  expect(screen.getByRole('spinbutton', { name: 'Main stream keyframe interval' })).toHaveValue(50);
  expect(screen.getByRole('spinbutton', { name: 'Main stream bitrate' })).toHaveValue(4096);
  expect(screen.getAllByRole('radio', { name: 'CBR' })).toHaveLength(2);
  expect(await screen.findByRole('combobox', { name: 'Sub stream codec' })).toBeInTheDocument();
  expect(screen.getByRole('combobox', { name: 'Sub stream resolution' })).toHaveTextContent(
    '640×360',
  );
  // What ONVIF does not carry is said, not hidden.
  expect(screen.getAllByText(/Not adjustable over ONVIF/)).toHaveLength(2);
  expect(screen.getAllByText('B-frames are not offered by ONVIF.')).toHaveLength(2);
});

test('the media core measured values are shown beside the settings', async () => {
  await renderPanel([
    {
      role: 'main',
      state: 'receiving',
      codec: 'avc1.64001E',
      width: 1920,
      height: 1080,
      frameRate: 19.9,
      gopSeconds: 2,
      bitrateKbps: 3980,
    },
  ]);

  expect(
    screen.getByText(/Measured now: 1920×1080, 19.9 fps, 3980 kbit\/s, a keyframe every 2 s/),
  ).toBeVisible();
});

test('Apply is disabled until something changes, and Revert puts the camera values back', async () => {
  const user = userEvent.setup();
  const { calls } = await renderPanel();
  const apply = screen.getAllByRole('button', { name: 'Apply' })[0];
  const revert = screen.getAllByRole('button', { name: 'Revert' })[0];
  if (!apply || !revert) throw new Error('A card has no buttons');
  const bitrate = screen.getByRole('spinbutton', { name: 'Main stream bitrate' });
  expect(apply).toBeDisabled();
  expect(revert).toBeDisabled();

  await user.clear(bitrate);
  await user.type(bitrate, '2000');
  expect(apply).toBeEnabled();
  await user.click(revert);

  expect(bitrate).toHaveValue(4096);
  expect(apply).toBeDisabled();
  expect(puts(calls)).toHaveLength(0);
});

test('only the members that changed are sent, and the camera values read back are shown', async () => {
  const user = userEvent.setup();
  const { calls } = await renderPanel();
  const bitrate = screen.getByRole('spinbutton', { name: 'Main stream bitrate' });

  await user.clear(bitrate);
  await user.type(bitrate, '2000');
  await user.click(mainApply());

  await waitFor(() => {
    expect(screen.getByText(/Applied\. The camera holds the new settings\./)).toBeVisible();
  });
  const put = puts(calls)[0];
  expect(put?.path).toMatch(/^devices\/[^/]+\/streams\/main\/encoder$/);
  expect(JSON.parse(put?.body ?? '{}')).toEqual({ bitrateKbps: 2000 });
  expect(bitrate).toHaveValue(2000);
  // A change of bitrate alone does not restart the stream.
  expect(screen.queryByText(/The stream restarts/)).not.toBeInTheDocument();
});

test('a value the camera held down is shown with what the camera actually holds', async () => {
  const user = userEvent.setup();
  await renderPanel();

  await chooseOption('Main stream frame rate', '30 fps', user);
  await user.click(mainApply());

  expect(
    await screen.findByText('The camera holds 20 fps for the frame rate, not 30 fps.'),
  ).toBeVisible();
  expect(screen.getByRole('combobox', { name: 'Main stream frame rate' })).toHaveTextContent(
    '20 fps',
  );
  expect(screen.getByText(/The camera did not take everything as asked/)).toBeVisible();
});

test('a change of frame rate says the stream restarts and recording goes on', async () => {
  const user = userEvent.setup();
  await renderPanel();

  await chooseOption('Main stream frame rate', '10 fps', user);
  await user.click(mainApply());

  expect(await screen.findByText(/The stream restarts\. Recording goes on/)).toBeVisible();
});

test('a resolution the camera refuses is said in words of the box, and the card keeps its values', async () => {
  const user = userEvent.setup();
  await renderPanel();

  await chooseOption('Main stream resolution', '2560×1440', user);
  await user.click(mainApply());

  const card = screen.getByRole('region', { name: 'Main stream' });
  await waitFor(() => {
    expect(within(card).getByRole('alert')).toHaveTextContent(
      'The camera did not take these settings. The camera refused 2560×1440 at 20 fps for H.264.',
    );
  });
  expect(screen.getByRole('combobox', { name: 'Main stream resolution' })).toHaveTextContent(
    '2560×1440',
  );
  expect(screen.getAllByRole('button', { name: 'Apply' })[0]).toBeEnabled();
});

test('a value outside the range is flagged and cannot be applied', async () => {
  const user = userEvent.setup();
  const { calls } = await renderPanel();
  const gov = screen.getByRole('spinbutton', { name: 'Main stream keyframe interval' });

  await user.clear(gov);
  await user.type(gov, '999');

  expect(screen.getByText('1 to 300 frames.')).toBeVisible();
  expect(screen.getAllByRole('button', { name: 'Apply' })[0]).toBeDisabled();
  expect(puts(calls)).toHaveLength(0);
});

test('the keyframe interval is shown in seconds beside the frames', async () => {
  const user = userEvent.setup();
  await renderPanel();
  const gov = screen.getByRole('spinbutton', { name: 'Main stream keyframe interval' });

  await user.clear(gov);
  await user.type(gov, '20');

  expect(screen.getByText(/A keyframe every 1 s at 20 fps\./)).toBeVisible();
});

test('the fact beside the codec comes from what this browser says it can play, and the choice stays the users', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass((type) => type.includes('avc1')).Source);
  const user = userEvent.setup();
  const { calls } = await renderPanel();

  expect(
    screen.getAllByText('This browser can play H.264 without the server transcoding it.')[0],
  ).toBeVisible();
  await chooseOption('Main stream codec', 'H.265', user);

  expect(
    screen.getAllByText('This browser cannot play H.265 without the server transcoding it.')[0],
  ).toBeVisible();
  // Nothing was applied, and nothing says that a codec is required.
  expect(puts(calls)).toHaveLength(0);
  expect(screen.queryByText(/required|must|recommended/i)).not.toBeInTheDocument();
});

test('without a media source the browser is said to need the server to transcode', async () => {
  await renderPanel();

  expect(
    screen.getAllByText('This browser cannot play H.264 without the server transcoding it.')[0],
  ).toBeVisible();
});

// ---------- The wizard's step ----------

async function adoption() {
  const { client, calls } = setUp();
  const found = await client.listDiscoveredCameras();
  const barn = found.find((camera) => camera.name.includes('Barn'));
  if (!barn) throw new Error('The mock has no Barn camera');
  const started = await client.startAdoption({
    cameraId: barn.id,
    username: MOCK_ONVIF_USERNAME,
    password: MOCK_ONVIF_PASSWORD,
  });
  return { client, calls, id: started.id };
}

test('the Tune step prefills both cards from the camera and Skip goes on at once, applying nothing', async () => {
  const user = userEvent.setup();
  const { client, calls, id } = await adoption();
  const onSkip = vi.fn();
  const onDone = vi.fn();
  render(
    <ApiContext value={client}>
      <StreamTuneStep
        owner={{ adoption: id }}
        roles={['main', 'sub']}
        onSkip={onSkip}
        onDone={onDone}
      />
    </ApiContext>,
  );
  await screen.findByRole('combobox', { name: 'Sub stream codec' });
  expect(screen.getByRole('spinbutton', { name: 'Main stream bitrate' })).toHaveValue(4096);
  expect(screen.getByRole('button', { name: 'Apply and continue' })).toBeDisabled();

  await user.click(screen.getByRole('button', { name: 'Skip' }));

  expect(onSkip).toHaveBeenCalledTimes(1);
  expect(onDone).not.toHaveBeenCalled();
  expect(puts(calls)).toHaveLength(0);
});

test('Apply and continue applies the changed streams and goes on when the camera took them as asked', async () => {
  const user = userEvent.setup();
  const { client, calls, id } = await adoption();
  const onDone = vi.fn();
  render(
    <ApiContext value={client}>
      <StreamTuneStep
        owner={{ adoption: id }}
        roles={['main', 'sub']}
        onSkip={vi.fn()}
        onDone={onDone}
      />
    </ApiContext>,
  );
  const bitrate = await screen.findByRole('spinbutton', { name: 'Sub stream bitrate' });
  await screen.findByRole('spinbutton', { name: 'Main stream bitrate' });

  await user.clear(bitrate);
  await user.type(bitrate, '256');
  await user.click(screen.getByRole('button', { name: 'Apply and continue' }));

  await waitFor(() => {
    expect(puts(calls)).toHaveLength(1);
  });
  await waitFor(() => {
    expect(onDone).toHaveBeenCalledTimes(1);
  });
  expect(puts(calls)[0]?.path).toBe(`adoptions/${id}/streams/sub/encoder`);
});

test('when the camera held a value down the step stays to show it, and Continue goes on', async () => {
  const user = userEvent.setup();
  const { client, id } = await adoption();
  const onDone = vi.fn();
  render(
    <ApiContext value={client}>
      <StreamTuneStep owner={{ adoption: id }} roles={['main']} onSkip={vi.fn()} onDone={onDone} />
    </ApiContext>,
  );
  await screen.findByRole('combobox', { name: 'Main stream codec' });
  expect(screen.queryByRole('combobox', { name: 'Sub stream codec' })).not.toBeInTheDocument();

  await chooseOption('Main stream frame rate', '25 fps', user);
  await user.click(screen.getByRole('button', { name: 'Apply and continue' }));

  expect(
    await screen.findByText('The camera holds 20 fps for the frame rate, not 25 fps.'),
  ).toBeVisible();
  expect(onDone).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Continue' }));
  expect(onDone).toHaveBeenCalledTimes(1);
});

test('a stream that cannot be read is said, not left empty', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  const failing = createApiClient({
    fetch: (input, init) =>
      input.includes('/encoder')
        ? Promise.resolve(
            new Response(
              JSON.stringify({
                type: 'urn:bullseye:problem:camera-unreachable',
                title: 'The camera does not answer',
                status: 422,
              }),
              { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
            ),
          )
        : createMockControlPlane().fetch(input, init),
  });
  render(
    <ApiContext value={failing}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['main']} />
    </ApiContext>,
  );

  const card = await screen.findByRole('region', { name: 'Main stream' });
  expect(within(card).getByText('The camera does not answer')).toBeVisible();
});

// ---------- A change of codec ----------

test('a change of codec puts what the new codec does not offer inside its offer, and says so', async () => {
  const user = userEvent.setup();
  const { calls } = await renderPanel();
  await chooseOption('Main stream profile', 'High', user);
  const bitrate = screen.getByRole('spinbutton', { name: 'Main stream bitrate' });
  await user.clear(bitrate);
  await user.type(bitrate, '12000');
  const card = screen.getByRole('region', { name: 'Main stream' });
  await user.click(within(card).getByRole('radio', { name: 'CBR' }));

  await chooseOption('Main stream codec', 'H.265', user);

  expect(within(card).getByRole('combobox', { name: 'Main stream profile' })).toHaveTextContent(
    'Main',
  );
  expect(bitrate).toHaveValue(8192);
  const said = within(card).getByRole('list', { name: 'Changed with the codec' });
  expect(said).toHaveTextContent('The profile is now Main: High is not offered for H.265.');
  expect(said).toHaveTextContent(
    'The bitrate is now 8192 kbit/s: 12000 is outside what H.265 offers.',
  );
  expect(said).toHaveTextContent('The rate control is now VBR: CBR is not offered for H.265.');
  // Nothing was sent: the user still has to apply it.
  expect(puts(calls)).toHaveLength(0);

  await user.click(within(card).getByRole('button', { name: 'Apply' }));
  await waitFor(() => {
    expect(puts(calls)).toHaveLength(1);
  });
  expect(JSON.parse(puts(calls)[0]?.body ?? '{}')).toEqual({ encoding: 'H265', bitrateKbps: 8192 });
});

test('switchCodec leaves what the new codec offers alone and picks the nearest frame rate', () => {
  const encoder = createMockEncoders().read('x', 'main');
  const draft = toDraft({
    encoding: 'H264',
    width: 1920,
    height: 1080,
    frameRate: 30,
    govLength: 50,
    bitrateKbps: 4096,
    rateControl: 'vbr',
    profile: 'Main',
  });

  const out = switchCodec(encoder, draft, 'H265');

  expect(out.draft).toMatchObject({
    encoding: 'H265',
    frameRate: '25',
    size: '1920x1080',
    bitrateKbps: '4096',
    profile: 'Main',
  });
  expect(out.notes).toEqual(['The frame rate is now 25 fps: 30 fps is not offered for H.265.']);
  expect(switchCodec(encoder, draft, 'H264').notes).toEqual([]);
});

function withEncoderAnswer(
  change: (url: string, init: RequestInit | undefined, answer: unknown) => unknown,
) {
  const box = createMockControlPlane();
  const fetch: Fetch = async (input, init) => {
    const response = await box.fetch(input, init);
    if (!input.includes('/encoder')) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, init, body)), {
      status: response.status,
      headers: { 'Content-Type': 'application/json' },
    });
  };
  return createApiClient({ fetch });
}

test('the codec the camera holds is shown even when its offer does not list it', async () => {
  const client = withEncoderAnswer((_url, init, answer) => {
    if (init?.method === 'PUT') return answer;
    const encoder = answer as { options: { encoding: string }[] };
    return {
      ...encoder,
      options: encoder.options.filter((options) => options.encoding !== 'H264'),
    };
  });
  const [device] = await client.listDevices();
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['main']} />
    </ApiContext>,
  );

  expect(await screen.findByRole('combobox', { name: 'Main stream codec' })).toHaveTextContent(
    'H.264',
  );
});

test('a resolution the camera holds is no error when its offer for that codec lists none, and is said to be the only one', async () => {
  const client = withEncoderAnswer((_url, init, answer) => {
    if (init?.method === 'PUT') return answer;
    const encoder = answer as { options: { encoding: string; resolutions: unknown[] }[] };
    return {
      ...encoder,
      current: { ...(answer as { current: object }).current, encoding: 'H265' },
      options: encoder.options.map((options) =>
        options.encoding === 'H265' ? { ...options, resolutions: [] } : options,
      ),
    };
  });
  const [device] = await client.listDevices();
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['main']} />
    </ApiContext>,
  );

  const size = await screen.findByRole('combobox', { name: 'Main stream resolution' });
  expect(size).toHaveTextContent('1920×1080');
  expect(screen.queryByText(/Not offered for/)).not.toBeInTheDocument();
  expect(screen.getByText('The camera lists no other sizes for H.265.')).toBeVisible();
});

test('a setting the camera shares with the main stream says so on the sub stream card', async () => {
  const client = withEncoderAnswer((_url, init, answer) =>
    init?.method === 'PUT' ? answer : { ...(answer as object), shared: true },
  );
  const [device] = await client.listDevices();
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['sub']} />
    </ApiContext>,
  );

  expect(
    await screen.findByText(
      'This setting is shared with the main stream on this camera: a change here changes both.',
    ),
  ).toBeVisible();
});

test('no note about sizes is made when the camera holds none', async () => {
  const client = withEncoderAnswer((_url, init, answer) =>
    init?.method === 'PUT'
      ? answer
      : {
          ...(answer as object),
          current: {},
          options: (answer as { options: object[] }).options.map((o) => ({
            ...o,
            resolutions: [],
          })),
        },
  );
  const [device] = await client.listDevices();
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['main']} />
    </ApiContext>,
  );

  await screen.findByRole('combobox', { name: 'Main stream resolution' });
  expect(screen.queryByText(/lists no other sizes/)).not.toBeInTheDocument();
});

test('problemsOf blames a value the camera does not hold, and never one it holds', () => {
  const codec = {
    encoding: 'H265',
    resolutions: [{ width: 640, height: 360 }],
    frameRates: [10, 15],
    frameRateRange: null,
    govLengthRange: { min: 1, max: 30 },
    bitrateRangeKbps: null,
    qualityRange: null,
    profiles: [],
    rateControls: [],
  };
  const held = toDraft({
    encoding: 'H265',
    width: 1920,
    height: 1080,
    frameRate: 25,
    govLength: 50,
  });

  expect(problemsOf(codec, held, held)).toEqual({});
  expect(problemsOf(codec, held)).toMatchObject({ size: 'Not offered for H.265.' });
  expect(problemsOf(codec, { ...held, size: '1280x720' }, held)).toEqual({
    size: 'Not offered for H.265.',
  });
  // Another codec than the camera holds: nothing is kept.
  expect(
    problemsOf(codec, { ...held, encoding: 'H265' }, { ...held, encoding: 'H264' }),
  ).toMatchObject({
    size: 'Not offered for H.265.',
  });
});

test('a change that went through and could not be read back says so and keeps what was asked', async () => {
  const user = userEvent.setup();
  const client = withEncoderAnswer((_url, init, answer) =>
    init?.method === 'PUT'
      ? {
          ...(answer as object),
          readBack: null,
          note: 'The camera took the change, but its settings could not be read back to check them. Read them again.',
        }
      : answer,
  );
  const [device] = await client.listDevices();
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device?.id ?? 'x' }} roles={['main']} />
    </ApiContext>,
  );
  const bitrate = await screen.findByRole('spinbutton', { name: 'Main stream bitrate' });

  await user.clear(bitrate);
  await user.type(bitrate, '2000');
  await user.click(mainApply());

  expect(await screen.findByText(/could not be read back to check them/)).toBeVisible();
  expect(bitrate).toHaveValue(2000);
  expect(mainApply()).toBeDisabled();
});

test('the camera is read once for ten minutes, and Refresh reads it again', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  try {
    const { client, calls } = setUp();
    const [device] = await client.listDevices();
    if (!device) throw new Error('The mock has no device');
    const encoderReads = () =>
      calls.filter((call) => call.method === 'GET' && call.path.includes('/encoder')).length;
    const panel = () => (
      <ApiContext value={client}>
        <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} />
      </ApiContext>
    );

    const first = render(panel());
    expect(await screen.findByRole('combobox', { name: 'Sub stream codec' })).toBeInTheDocument();
    expect(encoderReads()).toBe(2);
    expect(screen.getByText(/^Read from the camera at /)).toBeInTheDocument();
    first.unmount();

    // Opened again within ten minutes: the reading is kept, the camera is not asked.
    vi.setSystemTime(Date.now() + 9 * 60_000);
    const second = render(panel());
    expect(screen.getByRole('combobox', { name: 'Main stream codec' })).toBeInTheDocument();
    expect(encoderReads()).toBe(2);

    await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByRole('combobox', { name: 'Sub stream codec' })).toBeInTheDocument();
    await waitFor(() => {
      expect(encoderReads()).toBe(4);
    });
    second.unmount();

    // Past ten minutes the camera is read again.
    vi.setSystemTime(Date.now() + 11 * 60_000);
    render(panel());
    expect(await screen.findByRole('combobox', { name: 'Sub stream codec' })).toBeInTheDocument();
    await waitFor(() => {
      expect(encoderReads()).toBe(6);
    });
  } finally {
    vi.useRealTimers();
  }
});

test('a codec set by hand says so on its stream and the stream can follow the wanted codecs again', async () => {
  const user = userEvent.setup();
  const { client, calls } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  render(
    <ApiContext value={client}>
      <StreamTunePanel
        owner={{ device: device.id }}
        roles={['main', 'sub']}
        wanted={{ video: ['H264', 'H265'], audio: [] }}
      />
    </ApiContext>,
  );
  await screen.findByRole('combobox', { name: 'Main stream codec' });
  const card = screen.getByRole('region', { name: 'Main stream' });
  expect(card).toHaveTextContent('Wanted video codecs: Applied: H.264.');

  await chooseOption('Main stream codec', 'H.265', user);
  await user.click(within(card).getByRole('button', { name: 'Apply' }));

  const follow = await within(card).findByRole('button', { name: 'Follow the wanted codecs' });
  expect(card).toHaveTextContent('Set by hand to H.265');
  expect(card).not.toHaveTextContent('Refresh sets it');
  const sub = screen.getByRole('region', { name: 'Sub stream' });
  expect(within(sub).queryByRole('button', { name: 'Follow the wanted codecs' })).toBeNull();

  await user.click(follow);
  await waitFor(() => {
    expect(within(card).queryByRole('button', { name: 'Follow the wanted codecs' })).toBeNull();
  });
  expect(
    calls.some(
      (call) =>
        call.method === 'DELETE' &&
        call.path === `devices/${device.id}/streams/main/encoder/by-hand`,
    ),
  ).toBe(true);
  expect(card).toHaveTextContent('Wanted video codecs: H.264 wanted; Refresh sets it.');
});

test('a first read is a skeleton in each card, with its rows and buttons, and Refresh does not turn', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  vi.spyOn(client, 'getStreamEncoder').mockReturnValue(new Promise(() => undefined));
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} />
    </ApiContext>,
  );
  for (const title of ['Main stream', 'Sub stream']) {
    const card = screen.getByRole('region', { name: title });
    const wait = within(card).getByRole('group', { name: title });
    expect(wait).toHaveAttribute('aria-busy', 'true');
    // A label and a value for each row the camera is about to fill.
    expect(within(wait).getAllByTestId('skeleton-bone').length).toBeGreaterThanOrEqual(10);
    expect(within(card).getByRole('button', { name: 'Apply' })).toBeDisabled();
    expect(within(card).getByRole('button', { name: 'Revert' })).toBeDisabled();
  }
  // Nobody pressed it: the wait is in the cards, however long it takes.
  pastTheBusyDelay(screen.getByRole('button', { name: 'Refresh' }));
  expect(screen.getByRole('button', { name: 'Refresh' })).not.toHaveAttribute('aria-busy');
});

test('Refresh turns while the reading it asked for is on its way', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} />
    </ApiContext>,
  );
  expect(await screen.findByRole('combobox', { name: 'Sub stream codec' })).toBeInTheDocument();
  vi.spyOn(client, 'getStreamEncoder').mockReturnValue(new Promise(() => undefined));
  await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
  // Past the busy delay, a CSS animation's end.
  pastTheBusyDelay(screen.getByRole('button', { name: 'Refresh' }));
  expect(screen.getByRole('button', { name: 'Refresh' })).toHaveAttribute('aria-busy', 'true');
});

test('Refresh does not turn while one stream has answered its first read and the other has not', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  const read = client.getStreamEncoder.bind(client);
  vi.spyOn(client, 'getStreamEncoder').mockImplementation((owner, role, ...rest) =>
    role === 'sub' ? new Promise(() => undefined) : read(owner, role, ...rest),
  );
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} />
    </ApiContext>,
  );
  expect(await screen.findByRole('combobox', { name: 'Main stream codec' })).toBeInTheDocument();
  pastTheBusyDelay(screen.getByRole('button', { name: 'Refresh' }));
  expect(screen.getByRole('button', { name: 'Refresh' })).not.toHaveAttribute('aria-busy');
});

test('Refresh turns when pressed after every first read failed', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  const reads = vi.spyOn(client, 'getStreamEncoder').mockRejectedValue(new Error('no answer'));
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main', 'sub']} />
    </ApiContext>,
  );
  expect(await screen.findByText('Not read from the camera.')).toBeInTheDocument();
  reads.mockReturnValue(new Promise(() => undefined));
  await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
  pastTheBusyDelay(screen.getByRole('button', { name: 'Refresh' }));
  expect(screen.getByRole('button', { name: 'Refresh' })).toHaveAttribute('aria-busy', 'true');
});

test('an edit cannot be applied while its card is a skeleton', async () => {
  const { client } = setUp();
  const [device] = await client.listDevices();
  if (!device) throw new Error('The mock has no device');
  render(
    <ApiContext value={client}>
      <StreamTunePanel owner={{ device: device.id }} roles={['main']} />
    </ApiContext>,
  );
  await userEvent.click(await screen.findByRole('combobox', { name: 'Main stream codec' }));
  const other = screen
    .getAllByRole('option')
    .find(
      (option) =>
        option.getAttribute('aria-selected') !== 'true' &&
        option.getAttribute('aria-disabled') !== 'true',
    );
  if (!other) throw new Error('The mock offers one codec only');
  await userEvent.click(other);
  const card = screen.getByRole('region', { name: 'Main stream' });
  expect(within(card).getByRole('button', { name: 'Apply' })).toBeEnabled();
  vi.spyOn(client, 'getStreamEncoder').mockReturnValue(new Promise(() => undefined));
  await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));
  expect(within(card).getByRole('group', { name: 'Main stream' })).toHaveAttribute('aria-busy');
  expect(within(card).getByRole('button', { name: 'Apply' })).toBeDisabled();
  expect(within(card).getByRole('button', { name: 'Revert' })).toBeDisabled();
});
