import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { sessionLost } from '../api/sessionLost';
import type { Device } from '../api/types';
import { LiveGridContext, LiveSocketContext } from '../video/context';
import {
  fakeSockets,
  fakeTileSockets,
  fakeSourceClass,
  initSegment,
  keyframe,
} from '../video/fakes';
import {
  ConnectionSlots,
  HIDE_DELAY_MS,
  MAX_LIVE_CONNECTIONS,
  OFFLINE_RETRY_MS,
} from '../video/liveGrid';
import { STALL_MS } from '../video/liveStream';
import { DEVICES_REFRESH_MS, Live } from './Live';
import { setLivePrefs } from './live/livePrefs';
import { LiveTile } from './LiveTile';

const INIT = { type: 'init', codec: 'avc1.64001E', width: 640, height: 360 };
const ONLY_H264 = (type: string) => type.includes('avc1');

let revoke: MockInstance<typeof URL.revokeObjectURL>;

beforeEach(() => {
  revoke = vi.spyOn(URL, 'revokeObjectURL').mockReturnValue(undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** The Live screen on the mocked box, with stand-ins for the socket and the media source. */
function renderLive(
  options: { fetch?: Fetch; supported?: ((type: string) => boolean) | null } = {},
) {
  const sockets = fakeTileSockets();
  const sources = options.supported === null ? null : fakeSourceClass(options.supported);
  if (sources) vi.stubGlobal('MediaSource', sources.Source);
  const view = render(
    <ApiContext value={createApiClient({ fetch: options.fetch ?? createMockControlPlane().fetch })}>
      <LiveSocketContext value={sockets.create}>
        <Live />
      </LiveSocketContext>
    </ApiContext>,
  );
  const socketOf = async (device: string, stream = 'sub') => {
    const url = `ws://localhost:3000/api/v1/devices/${device}/live/${stream}`;
    return waitFor(() => {
      const socket = sockets.opened.findLast((candidate) => candidate.url === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  };
  const tile = async (name: string) => {
    const grid = await screen.findByRole('list', { name: 'Cameras' });
    return within(grid).getByRole('figure', { name });
  };
  return { ...view, sockets, sources, socketOf, tile };
}

function devicesOnly(devices: Device[]): Fetch {
  return (input) =>
    Promise.resolve(
      input.endsWith('/devices')
        ? new Response(JSON.stringify({ items: devices }), {
            headers: { 'Content-Type': 'application/json' },
          })
        : new Response(null, { status: 404 }),
    );
}

function camera(id: string, name: string, streams: Device['streams']): Device {
  return {
    id,
    kind: 'camera',
    name,
    status: 'online',
    model: 'Bullet 4K',
    address: '192.0.2.21',
    linkQuality: null,
    lastEventAt: null,
    recordingMode: 'always',
    streams,
  };
}

const measured = (role: 'main' | 'sub', codec: string | null): Device['streams'][number] => ({
  role,
  state: 'receiving',
  codec,
  width: 640,
  height: 360,
  frameRate: 15,
  gopSeconds: 2,
  bitrateKbps: 500,
});

test('the grid has a tile for every camera, named, each playing the sub stream', async () => {
  const { sockets, tile } = renderLive();

  const grid = await screen.findByRole('list', { name: 'Cameras' });
  expect(within(grid).getAllByRole('listitem')).toHaveLength(10);
  const gate = await tile('Gate');
  expect(within(gate).getByText('Connecting…')).toBeInTheDocument();
  expect(within(gate).getByLabelText('Live view of Gate')).toBeInstanceOf(HTMLVideoElement);

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });
  expect(sockets.opened.map((socket) => socket.url)).toContain(
    'ws://localhost:3000/api/v1/devices/gate/live/sub',
  );
  expect(sockets.opened.every((socket) => socket.url.endsWith('/live/sub'))).toBe(true);
});

test('each tile says in words what its stream is doing', async () => {
  const { socketOf, tile } = renderLive();

  const gate = await socketOf('gate');
  act(() => {
    gate.open();
    gate.text(INIT);
    gate.binary(initSegment());
    gate.binary(keyframe());
  });
  // Right after its frame: with no frame for STALL_MS (3 s, real time) the stream is rightly
  // stalled, and on a loaded machine the other two sockets can take that long.
  expect(within(await tile('Gate')).getByText('Live')).toBeInTheDocument();
  expect(await tile('Gate')).toHaveAttribute('data-state', 'playing');
  const yard = await socketOf('yard');
  act(() => {
    yard.open();
    yard.serverCloses(4004);
  });
  const hall = await socketOf('hall');
  act(() => {
    hall.open();
    hall.serverCloses(1006);
  });

  expect(within(await tile('Yard')).getByText('Waiting for camera')).toBeInTheDocument();
  expect(within(await tile('Hall')).getByText('Reconnecting…')).toBeInTheDocument();
  expect(within(await tile('Porch')).getByText('Connecting…')).toBeInTheDocument();
});

test('a camera the box has as offline says so, and still plays as soon as its stream is there', async () => {
  const { socketOf, tile } = renderLive();

  const workshop = await socketOf('workshop');
  expect(within(await tile('Workshop')).getByText('Unreachable')).toBeInTheDocument();
  act(() => {
    workshop.open();
    workshop.serverCloses(4004);
  });
  expect(within(await tile('Workshop')).getByText('Unreachable')).toBeInTheDocument();
  expect(within(await tile('Workshop')).queryByText('Waiting for camera')).not.toBeInTheDocument();
  expect(OFFLINE_RETRY_MS).toBe(30_000);

  const yard = await socketOf('yard');
  act(() => {
    yard.open();
    yard.text(INIT);
    yard.binary(initSegment());
    yard.binary(keyframe());
  });
  expect(within(await tile('Yard')).getByText('Live')).toBeInTheDocument();
});

test('an offline camera whose stream is there plays', async () => {
  const { socketOf, tile } = renderLive();

  const workshop = await socketOf('workshop');
  act(() => {
    workshop.open();
    workshop.text(INIT);
    workshop.binary(initSegment());
    workshop.binary(keyframe());
  });

  expect(within(await tile('Workshop')).getByText('Live')).toBeInTheDocument();
});

test('a stream that stops delivering says "No signal" on its tile, and "Live" again at the next frame', async () => {
  const { socketOf, tile } = renderLive();
  const gate = await socketOf('gate');
  const figure = await tile('Gate');
  within(figure).getByRole('radio', { name: 'Sub' }).focus();
  // The clock of the test from here on, so that three seconds do not take three seconds.
  vi.useFakeTimers();
  act(() => {
    gate.open();
    gate.text(INIT);
    gate.binary(initSegment());
    gate.binary(keyframe());
  });
  expect(within(figure).getByText('Live')).toBeInTheDocument();

  act(() => {
    vi.advanceTimersByTime(STALL_MS);
  });

  expect(within(figure).getByText('No signal')).toBeInTheDocument();
  expect(figure).toHaveAttribute('data-state', 'stalled');
  expect(gate.closed).toBe(false);
  expect(screen.getByRole('status')).toHaveTextContent('Gate: No signal');

  act(() => {
    gate.binary(keyframe());
  });
  expect(within(figure).getByText('Live')).toBeInTheDocument();
});

test('a slow camera whose frame rate the box knows is not called stalled between its frames', async () => {
  const slow = { ...measured('sub', 'avc1.64001E'), frameRate: 0.2 };
  const { socketOf, tile } = renderLive({ fetch: devicesOnly([camera('pier', 'Pier', [slow])]) });
  const pier = await socketOf('pier');
  const figure = await tile('Pier');
  vi.useFakeTimers();
  act(() => {
    pier.open();
    pier.text(INIT);
    pier.binary(initSegment());
    pier.binary(keyframe());
  });

  // One frame in five seconds: three of those is its limit, not three seconds.
  act(() => {
    vi.advanceTimersByTime(14_000);
  });
  expect(within(figure).getByText('Live')).toBeInTheDocument();
  act(() => {
    vi.advanceTimersByTime(1000);
  });
  expect(within(figure).getByText('No signal')).toBeInTheDocument();
});

test('what the box learns later about a playing stream does not restart its tile', async () => {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  const tileWith = (codec: string | null, frameRate: number | null) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <LiveTile deviceId="gate" name="Gate" stream="sub" codec={codec} frameRate={frameRate} />
      </LiveSocketContext>
    </ApiContext>
  );
  // A camera just added: the list does not know its codec or its pace yet.
  const view = render(tileWith(null, null));
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  act(() => {
    sockets.at(0).open();
    sockets.at(0).text(INIT);
    sockets.at(0).binary(initSegment());
    sockets.at(0).binary(keyframe());
  });

  view.rerender(tileWith('avc1.64001E', 15));
  await new Promise((resolve) => setTimeout(resolve, 400));

  expect(sockets.opened).toHaveLength(1);
  expect(sockets.at(0).closed).toBe(false);
  expect(screen.getByText('Live')).toBeInTheDocument();
});

test('a codec the box learns later that this device cannot play does stop the tile, and names it', async () => {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass(ONLY_H264).Source);
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  const tileWith = (codec: string | null) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <LiveTile deviceId="gate" name="Gate" stream="main" codec={codec} />
      </LiveSocketContext>
    </ApiContext>
  );
  const view = render(tileWith(null));
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });

  view.rerender(tileWith('hvc1.1.6.L150.90'));

  await waitFor(() => {
    expect(sockets.at(0).closed).toBe(true);
  });
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveTextContent('(H.265)');
  expect(sockets.opened).toHaveLength(1);
});

test('the list of cameras is read again when the tab is shown again, and tiles that did not change keep playing', async () => {
  const box = createMockControlPlane();
  let extra: Device[] = [];
  let reads = 0;
  const { sockets, socketOf } = renderLive({
    fetch: async (input, init) => {
      const answer = await box.fetch(input, init);
      if (!input.endsWith('/devices')) return answer;
      reads += 1;
      const list = (await answer.json()) as { items: Device[] };
      return new Response(JSON.stringify({ items: [...extra, ...list.items] }), {
        headers: { 'Content-Type': 'application/json' },
      });
    },
  });
  const gate = await socketOf('gate');
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });
  expect(reads).toBe(1);

  // A camera was added elsewhere, and sorts before all the others.
  extra = [camera('attic', 'Attic', [measured('sub', 'avc1.64001E')])];
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });

  await socketOf('attic');
  expect(reads).toBe(2);
  expect(
    within(screen.getByRole('list', { name: 'Cameras' })).getAllByRole('listitem'),
  ).toHaveLength(11);
  // The ten tiles that were there kept their sockets: one new socket, none closed.
  expect(sockets.opened).toHaveLength(11);
  expect(gate.closed).toBe(false);
  expect(sockets.opened.filter((socket) => socket.closed)).toHaveLength(0);
});

test('the list of cameras is also read again every thirty seconds, and a failed reading changes nothing', async () => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
  const box = createMockControlPlane();
  let reads = 0;
  let down = false;
  const { sockets } = renderLive({
    fetch: (input, init) => {
      if (input.endsWith('/devices')) reads += 1;
      return down && input.endsWith('/devices')
        ? Promise.reject(new TypeError('Failed to fetch'))
        : box.fetch(input, init);
    },
  });
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  act(() => {
    vi.advanceTimersByTime(DEVICES_REFRESH_MS);
  });
  expect(DEVICES_REFRESH_MS).toBe(30_000);
  expect(reads).toBe(2);

  down = true;
  act(() => {
    vi.advanceTimersByTime(DEVICES_REFRESH_MS);
  });
  await waitFor(() => {
    expect(reads).toBe(3);
  });
  vi.useRealTimers();
  await new Promise((resolve) => setTimeout(resolve, 50));

  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(screen.getByRole('list', { name: 'Cameras' })).toBeInTheDocument();
  expect(sockets.opened.filter((socket) => socket.closed)).toHaveLength(0);
});

test('a tile’s stream is switched from the keyboard, and only that tile reconnects', async () => {
  const user = userEvent.setup();
  const { sockets, socketOf, tile } = renderLive();
  const sub = await socketOf('gate');
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  const choice = within(await tile('Gate')).getByRole('radiogroup', { name: 'Stream of Gate' });
  expect(within(choice).getByRole('radio', { name: 'Sub' })).toBeChecked();
  within(choice).getByRole('radio', { name: 'Sub' }).focus();
  await user.keyboard('{ArrowRight}');

  expect(within(choice).getByRole('radio', { name: 'Main' })).toBeChecked();
  const main = await socketOf('gate', 'main');
  expect(sub.closed).toBe(true);
  expect(main.closed).toBe(false);
  expect(sockets.opened).toHaveLength(11);
  expect(within(await tile('Yard')).getByRole('radio', { name: 'Sub' })).toBeChecked();
});

test('a camera with one stream plays it and has no switch', async () => {
  const { socketOf, tile } = renderLive({
    fetch: devicesOnly([camera('shed', 'Shed', [measured('main', 'avc1.64001F')])]),
  });

  await socketOf('shed', 'main');

  expect(within(await tile('Shed')).queryByRole('radiogroup')).not.toBeInTheDocument();
});

test('a codec this device cannot play is named, and no socket is opened for it', async () => {
  const user = userEvent.setup();
  const { sockets, socketOf, tile } = renderLive({ supported: ONLY_H264 });
  await socketOf('gate');
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  // The mocked cameras' main streams are H.265.
  await user.click(within(await tile('Gate')).getByRole('radio', { name: 'Main' }));

  const gate = await tile('Gate');
  expect(
    await within(gate).findByText("This device cannot play this camera's video (H.265)."),
  ).toBeInTheDocument();
  expect(within(gate).getByText('Cannot play')).toBeInTheDocument();
  expect(gate).toHaveAttribute('data-state', 'unsupported');
  expect(sockets.opened).toHaveLength(10);
  expect(sockets.opened.every((socket) => socket.url.endsWith('/live/sub'))).toBe(true);
});

test('a codec learnt from the stream itself is checked too', async () => {
  const { socketOf, tile, sources } = renderLive({
    supported: ONLY_H264,
    fetch: devicesOnly([camera('new', 'New', [measured('main', null), measured('sub', null)])]),
  });

  const socket = await socketOf('new');
  act(() => {
    socket.open();
    socket.text({ ...INIT, codec: 'hvc1.1.6.L93.90' });
  });

  expect(
    within(await tile('New')).getByText("This device cannot play this camera's video (H.265)."),
  ).toBeInTheDocument();
  expect(socket.closed).toBe(true);
  expect(sources?.made).toHaveLength(0);
});

test('a browser without a media source says so on every tile and opens no socket', async () => {
  const { sockets, tile } = renderLive({ supported: null });

  const gate = await tile('Gate');
  expect(await within(gate).findByText('This browser cannot play live video.')).toBeInTheDocument();
  expect(sockets.opened).toHaveLength(0);
});

test('a box without cameras points to Devices, and a list that cannot be loaded can be asked for again', async () => {
  const user = userEvent.setup();
  const empty = renderLive({ fetch: devicesOnly([]) });
  expect(await screen.findByText('No cameras yet')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Add a camera' }));
  expect(window.location.hash).toBe('#/devices');
  empty.unmount();

  let down = true;
  const box = createMockControlPlane();
  renderLive({
    fetch: (input, init) =>
      down ? Promise.reject(new TypeError('Failed to fetch')) : box.fetch(input, init),
  });
  // A box that is away is the calm connection state, not a red error (patterns/feedback.md, Connection).
  expect(await screen.findByText("Can't reach Bullseye")).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();

  down = false;
  await user.click(screen.getByRole('button', { name: 'Try now' }));
  expect(await screen.findByRole('list', { name: 'Cameras' })).toBeInTheDocument();
});

test('leaving the screen closes every socket and releases every media source', async () => {
  const { sockets, socketOf, unmount } = renderLive();
  const gate = await socketOf('gate');
  act(() => {
    gate.open();
    gate.text(INIT);
    gate.binary(initSegment());
  });
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  unmount();

  expect(sockets.opened.every((socket) => socket.closed)).toBe(true);
  expect(revoke).toHaveBeenCalledTimes(1);
});

test('a hidden tab lets go of its streams after two seconds and takes them up again when shown', async () => {
  const { sockets, socketOf, tile } = renderLive();
  const first = await socketOf('gate');
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(10);
  });

  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  expect(first.closed).toBe(false);
  await waitFor(
    () => {
      expect(sockets.opened.every((socket) => socket.closed)).toBe(true);
    },
    { timeout: HIDE_DELAY_MS + 1500 },
  );
  expect(within(await tile('Gate')).getByText('Paused')).toBeInTheDocument();

  visibility.mockReturnValue('visible');
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(20);
  });
  expect(within(await tile('Gate')).getByText('Connecting…')).toBeInTheDocument();
});

test('a session that ended shows on the tile and is told to the app', async () => {
  const box = createMockControlPlane();
  const lost = vi.fn();
  const unsubscribe = sessionLost.subscribe(lost);
  const { socketOf, tile } = renderLive({ fetch: box.fetch });
  const gate = await socketOf('gate');
  await screen.findByRole('list', { name: 'Cameras' });

  // The cookie expired: the upgrade is refused, which is all a socket can say.
  box.signOut();
  act(() => {
    gate.serverCloses(1006);
  });

  expect(await within(await tile('Gate')).findByText('Signed out')).toBeInTheDocument();
  expect(lost).toHaveBeenCalledTimes(1);
  unsubscribe();
});

test('the state of the tile that has the focus is announced when it changes', async () => {
  const { socketOf, tile } = renderLive();
  const gate = await socketOf('gate');
  const yard = await socketOf('yard');
  within(await tile('Gate'))
    .getByRole('radio', { name: 'Sub' })
    .focus();

  act(() => {
    yard.open();
    yard.serverCloses(4004);
    gate.open();
    gate.serverCloses(4004);
  });

  // One polite region for the whole grid: ten tiles talking at once would be noise.
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('Gate: Waiting for camera');
  });
});

// ---------- One tile ----------

function renderTiles(
  names: string[],
  slots?: ConnectionSlots,
  codecs: Record<string, string> = {},
  supported: ((type: string) => boolean) | null = () => true,
) {
  const sockets = fakeSockets();
  if (supported) vi.stubGlobal('MediaSource', fakeSourceClass(supported).Source);
  const box = createApiClient({ fetch: createMockControlPlane().fetch });
  const shared = slots
    ? { slots, checkSession: () => Promise.resolve(true), announce: () => undefined }
    : null;
  const tiles = (shown: string[]) => (
    <ApiContext value={box}>
      <LiveSocketContext value={sockets.create}>
        <LiveGridContext value={shared}>
          {shown.map((name) => (
            <LiveTile
              key={name}
              deviceId={name.toLowerCase()}
              name={name}
              stream="sub"
              codec={codecs[name]}
            />
          ))}
        </LiveGridContext>
      </LiveSocketContext>
    </ApiContext>
  );
  const view = render(tiles(names));
  return {
    sockets,
    show: (shown: string[]) => {
      view.rerender(tiles(shown));
    },
  };
}

test('a tile beyond the limit says so and plays when a place comes free', async () => {
  const { sockets, show } = renderTiles(['Gate', 'Yard', 'Hall'], new ConnectionSlots(2));

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(2);
  });
  const hall = screen.getByRole('figure', { name: 'Hall' });
  expect(within(hall).getByText('Not playing')).toBeInTheDocument();
  expect(hall).toHaveTextContent('2 cameras play at once on this page');
  expect(new ConnectionSlots().max).toBe(MAX_LIVE_CONNECTIONS);
  expect(hall).toHaveAttribute('data-state', 'limit');

  show(['Yard', 'Hall']);

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(3);
  });
  expect(sockets.opened[0]?.closed).toBe(true);
  expect(sockets.at(-1).url).toBe('ws://localhost:3000/api/v1/devices/hall/live/sub');
  expect(within(hall).getByText('Connecting…')).toBeInTheDocument();
});

test('a tile that cannot play takes no place from one that can', async () => {
  const { sockets } = renderTiles(
    ['Gate', 'Yard'],
    new ConnectionSlots(1),
    { Gate: 'hvc1.1.6.L150.90', Yard: 'avc1.64001E' },
    ONLY_H264,
  );

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  expect(sockets.at(0).url).toBe('ws://localhost:3000/api/v1/devices/yard/live/sub');
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-state', 'unsupported');
  expect(screen.getByRole('figure', { name: 'Yard' })).toHaveAttribute('data-state', 'connecting');
});

test('a tile that learnt from its stream that it cannot play gives its place back', async () => {
  const { sockets } = renderTiles(['Gate', 'Yard'], new ConnectionSlots(1), {}, ONLY_H264);
  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  expect(screen.getByRole('figure', { name: 'Yard' })).toHaveAttribute('data-state', 'limit');

  act(() => {
    sockets.at(0).open();
    sockets.at(0).text({ ...INIT, codec: 'hvc1.1.6.L93.90' });
  });

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(2);
  });
  expect(sockets.at(1).url).toBe('ws://localhost:3000/api/v1/devices/yard/live/sub');
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-state', 'unsupported');
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveTextContent('(H.265)');
});

test('without a media source no tile waits for a place: each says the browser cannot play', () => {
  renderTiles(['Gate', 'Yard'], new ConnectionSlots(1), {}, null);

  for (const name of ['Gate', 'Yard']) {
    expect(screen.getByRole('figure', { name })).toHaveTextContent(
      'This browser cannot play live video.',
    );
  }
});

test('a tile outside a grid plays the address it is given, with no switch: an adoption’s preview', async () => {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const api = createApiClient({ fetch: createMockControlPlane().fetch });
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <LiveTile
          deviceId="adoption-1"
          name="Barn"
          stream="main"
          url={api.previewUrl('adoption-1', 'main')}
        />
      </LiveSocketContext>
    </ApiContext>,
  );

  await waitFor(() => {
    expect(sockets.opened).toHaveLength(1);
  });
  expect(sockets.at(-1).url).toBe('ws://localhost:3000/api/v1/adoptions/adoption-1/preview/main');
  expect(screen.queryByRole('radiogroup')).not.toBeInTheDocument();
});

test('a number chosen under Columns is the number of columns the grid draws', async () => {
  setLivePrefs({ columns: 2 });
  try {
    renderLive();
    const grid = await screen.findByRole('list', { name: 'Cameras' });
    expect(grid).toHaveAttribute('data-columns', '2');
    expect(grid.style.getPropertyValue('--live-columns')).toBe('2');

    act(() => {
      setLivePrefs({ columns: 'auto' });
    });
    expect(grid).not.toHaveAttribute('data-columns');
  } finally {
    setLivePrefs({ columns: 'auto' });
  }
});

test.each([
  ['needs-attention', 'Needs attention', 'danger'],
  ['unreachable', 'Unreachable', 'neutral'],
] as const)(
  'an offline tile of a camera that is %s says %s, in the device list’s own tone',
  async (status, words, tone) => {
    vi.stubGlobal('MediaSource', fakeSourceClass().Source);
    render(
      <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
        <LiveSocketContext value={fakeSockets().create}>
          <LiveTile deviceId="shed" name="Shed" stream="sub" offline deviceStatus={status} />
        </LiveSocketContext>
      </ApiContext>,
    );

    const label = await screen.findByText(words);
    expect(label.previousElementSibling?.className).toContain(tone);
  },
);
