import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect, useState } from 'react';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { catalogueModel } from '../../api/mockModels';
import { clientWithAnswers } from '../../api/testClient';
import { PROBLEM_REPLAY_BUSY, type ReplayStarted } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeCell } from '../playback';
import { ZoneClock } from '../zoneClock';
import { ReplayPanel } from './ReplayPanel';
import { DEFAULT_REPLAY_LAYERS } from './replayLayers';
import { useReplay } from './useReplay';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const SPAN = { fromMs: T0, toMs: T0 + 30_000 };
const clock = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });

const STARTED: ReplayStarted = {
  replayId: 'r1',
  stream: 'sub',
  offsetMs: 120,
  notes: [],
  settings: {
    minScore: 0.6,
    minBoxHeight: 3,
    motionSensitivity: 50,
    rateFps: 5,
    labels: ['person'],
    keepWeak: false,
  },
  model: 'yolo26n',
  liveModel: 'yolo26n',
};

function card(name: string, offered: boolean, inUse = false) {
  const found = catalogueModel(name);
  if (found === undefined) throw new Error(`no catalogue model ${name}`);
  return { ...found, offered, inUse, state: offered ? 'installed' : 'not_installed' };
}

const LIBRARY = {
  models: [card('yolo26n', true, true), card('yolo26s', true), card('yolo11n', false)],
  customFamilies: [],
};

/** The panel as the camera view hosts it: the replay starts on open, and closing cancels it. */
function Harness({ onClose }: { onClose: () => void }) {
  const replay = useReplay('gate');
  const [layers, setLayers] = useState(DEFAULT_REPLAY_LAYERS);
  const [time] = useState(() => new TimeCell());
  const { start, cancel } = replay;
  useEffect(() => {
    start({
      from: new Date(SPAN.fromMs).toISOString(),
      to: new Date(SPAN.toMs).toISOString(),
      stream: 'auto',
      playerStream: 'sub',
    });
  }, [start]);
  return (
    <ReplayPanel
      span={SPAN}
      clock={clock}
      replay={replay}
      playerStream="sub"
      spanStream="sub"
      time={time}
      onSeek={() => undefined}
      layers={layers}
      onLayers={setLayers}
      sheet={false}
      onClose={() => {
        cancel();
        onClose();
      }}
    />
  );
}

function setUp(
  api = clientWithAnswers({
    'POST devices/{id}/replay': STARTED,
    'DELETE devices/{id}/replay/{replayId}': undefined,
    'GET intelligence/models': LIBRARY,
  }),
) {
  const sockets = fakeSockets();
  const onClose = vi.fn();
  render(
    <ApiContext value={api.api}>
      <LiveSocketContext value={sockets.create}>
        <Harness onClose={onClose} />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { ...api, sockets, onClose };
}

async function running() {
  const setup = setUp();
  await waitFor(() => {
    expect(setup.sockets.opened).toHaveLength(1);
  });
  const socket = setup.sockets.at(-1);
  act(() => {
    socket.open();
  });
  return { ...setup, socket };
}

const end = (reason = '') => ({
  type: 'replayTrace',
  replayId: 'r1',
  end: { state: 'done', reason, fragmentsSkipped: 0 },
});

test('Try other values replays with them and saves nothing', async () => {
  const { socket, requests } = await running();
  act(() => {
    socket.text(end());
  });
  fireEvent.click(screen.getByRole('button', { name: 'Try other values' }));
  fireEvent.change(screen.getByLabelText('Least score'), { target: { value: '0.7' } });
  fireEvent.click(screen.getByRole('checkbox', { name: 'Vehicle' }));
  fireEvent.click(screen.getByTestId('replay-again'));
  await waitFor(() => {
    expect(requests.filter((one) => one.method === 'POST')).toHaveLength(2);
  });
  const again = requests.filter((one) => one.method === 'POST')[1];
  expect(again?.body).toMatchObject({
    stream: 'auto',
    playerStream: 'sub',
    values: { minScore: 0.7, labels: ['person', 'vehicle'] },
  });
  // Only the values changed are sent, and no setting is ever written.
  expect(again?.body).not.toHaveProperty('values.rateFps');
  expect(requests.some((one) => one.url.includes('/settings'))).toBe(false);
});

test('Try other values can replay on another installed detector, the live model unchanged', async () => {
  const { socket, requests } = await running();
  act(() => {
    socket.text(end());
  });
  fireEvent.click(screen.getByRole('button', { name: 'Try other values' }));
  const select = await screen.findByRole('combobox', { name: 'Detector model' });
  expect(select).toHaveTextContent('yolo26n');
  fireEvent.click(select);
  // Only the installed detectors are offered.
  expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual([
    'yolo26n (live)',
    'yolo26s',
  ]);
  fireEvent.click(screen.getByRole('option', { name: 'yolo26s' }));
  expect(screen.getByText(/The live model stays yolo26n/)).toBeInTheDocument();
  fireEvent.click(screen.getByTestId('replay-again'));
  await waitFor(() => {
    expect(requests.filter((one) => one.method === 'POST')).toHaveLength(2);
  });
  expect(requests.filter((one) => one.method === 'POST')[1]?.body).toMatchObject({
    model: 'yolo26s',
  });
  expect(requests.some((one) => one.url.includes('/settings'))).toBe(false);
});

test('the settings used name the model the replay ran on', async () => {
  await running();
  expect(await screen.findByText('Detector model')).toBeInTheDocument();
  expect(screen.getByText('yolo26n, the live model')).toBeInTheDocument();
});

test("a value out of the camera row's range is refused and does not replay", async () => {
  const { socket, requests } = await running();
  act(() => {
    socket.text(end());
  });
  fireEvent.click(screen.getByRole('button', { name: 'Try other values' }));
  fireEvent.change(screen.getByLabelText('Least score'), { target: { value: '0.95' } });
  expect(screen.getByText('From 0.3 to 0.85')).toBeInTheDocument();
  expect(screen.getByTestId('replay-again')).toBeDisabled();
  expect(requests.filter((one) => one.method === 'POST')).toHaveLength(1);
});

test('a whole-number field refuses a fraction, as the box would', async () => {
  const { socket, requests } = await running();
  act(() => {
    socket.text(end());
  });
  fireEvent.click(screen.getByRole('button', { name: 'Try other values' }));
  fireEvent.change(screen.getByLabelText('Frames a second, at most'), {
    target: { value: '2.5' },
  });
  expect(screen.getByText('From 1 to 10')).toBeInTheDocument();
  expect(screen.getByTestId('replay-again')).toBeDisabled();
  // A fraction where the field takes one (Least score) still replays.
  fireEvent.change(screen.getByLabelText('Frames a second, at most'), { target: { value: '3' } });
  fireEvent.change(screen.getByLabelText('Least score'), { target: { value: '0.55' } });
  fireEvent.click(screen.getByTestId('replay-again'));
  await waitFor(() => {
    expect(requests.filter((one) => one.method === 'POST')).toHaveLength(2);
  });
  expect(requests.filter((one) => one.method === 'POST')[1]?.body).toMatchObject({
    values: { rateFps: 3, minScore: 0.55 },
  });
});

test('closing the panel cancels the replay', async () => {
  const { requests, onClose } = await running();
  fireEvent.click(screen.getByRole('button', { name: 'Close' }));
  expect(onClose).toHaveBeenCalledOnce();
  await waitFor(() => {
    expect(requests.some((one) => one.method === 'DELETE')).toBe(true);
  });
  expect(requests.find((one) => one.method === 'DELETE')?.url).toBe(
    '/api/v1/devices/gate/replay/r1',
  );
});

test('Escape in the panel closes it', async () => {
  const { onClose } = await running();
  fireEvent.keyDown(screen.getByRole('heading', { name: 'Analysis replay' }), { key: 'Escape' });
  expect(onClose).toHaveBeenCalledOnce();
});

test('the busy refusal names who is replaying', async () => {
  const api = createApiClient({
    fetch: () =>
      Promise.resolve(
        Response.json(
          { type: PROBLEM_REPLAY_BUSY, title: 'Busy', status: 409, replayingUser: 'Dana' },
          { status: 409 },
        ),
      ),
  });
  setUp({ api, requests: [] });
  expect(await screen.findByTestId('replay-error')).toHaveTextContent('Dana is replaying now');
});

test('the error sits apart from the span line, never touching it', async () => {
  const api = createApiClient({
    fetch: () =>
      Promise.resolve(
        Response.json(
          { type: PROBLEM_REPLAY_BUSY, title: 'Busy', status: 409, replayingUser: 'Dana' },
          { status: 409 },
        ),
      ),
  });
  setUp({ api, requests: [] });
  const error = await screen.findByTestId('replay-error');
  const callout = error.parentElement?.parentElement?.parentElement;
  expect(callout?.className).toMatch(/underSpan/);
  expect(screen.getByTestId('replay-span').nextElementSibling).toBe(callout);
});

test('while the replay waits before its first footage, Replay again says what for, and no line does', async () => {
  const { socket } = await running();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      progress: { phase: 'starting', model: '' },
    });
  });
  // Taken and starting: the waiting button is all there is to say.
  expect(screen.getByTestId('replay-again')).not.toHaveAttribute('title');
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      progress: { phase: 'loading_model', model: 'yolo26s' },
    });
  });
  const why = 'The replay starts once the model yolo26s has loaded';
  expect(screen.getByTestId('replay-again')).toHaveAttribute('title', why);
  expect(screen.getByTestId('replay-again')).toHaveAttribute('aria-description', why);
  expect(screen.queryByText(why)).toBeNull();
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      progress: { phase: 'waiting_detector', model: '' },
    });
  });
  expect(screen.getByTestId('replay-again')).toHaveAttribute(
    'title',
    'Live cameras are keeping the detector busy; the replay gets its share of it',
  );
  act(() => {
    socket.text({
      type: 'replayTrace',
      replayId: 'r1',
      start: { stream: 'sub', width: 640, height: 360, model: 'm', modelVersion: '1' },
    });
  });
  expect(screen.getByTestId('replay-again')).not.toHaveAttribute('title');
});

test('missing footage is said in words', async () => {
  const { socket } = await running();
  act(() => {
    socket.text(end('gone'));
  });
  expect(await screen.findByTestId('replay-error')).toHaveTextContent(
    'Only part of this span was read: The footage of this span is gone',
  );
});

test('the known differences are listed', async () => {
  await running();
  fireEvent.click(screen.getByRole('button', { name: 'Known differences from live analysis' }));
  const known = screen.getByTestId('replay-known');
  expect(known).toHaveTextContent("The detector's own filtering is not shown.");
  expect(known).toHaveTextContent('Live dropped frames are not kept per span.');
  expect(known).toHaveTextContent('PTZ positions are not stored');
  expect(known.querySelectorAll('li')).toHaveLength(11);
});

test('the panel shows the stream and the settings used, and the notes in words', async () => {
  await running();
  expect(await screen.findByTestId('replay-stream')).toHaveTextContent('Sub stream');
  expect(screen.getByText('0.60')).toBeInTheDocument();
  expect(screen.getByText('5 fps')).toBeInTheDocument();
  // No progress words while it runs (README rule 24): the button waits instead.
  expect(screen.queryByText(/analysing|loading/i)).toBeNull();
});
