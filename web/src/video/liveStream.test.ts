import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { fakeSockets } from './fakes';
import { NetworkTally } from './statsProbe';
import {
  LiveStream,
  MEDIA_TIMEOUT_MS,
  RESTART_GRACE_MS,
  RESTART_RETRY_MS,
  STABLE_PLAY_MS,
  STALL_MS,
  reconnectDelay,
  type LiveState,
  type LiveStreamOptions,
} from './liveStream';

const INIT = { type: 'init', codec: 'avc1.64001F', width: 640, height: 360 };

function stream(overrides: Partial<LiveStreamOptions> = {}) {
  const states: [LiveState, string | undefined][] = [];
  const data: number[] = [];
  const sockets = fakeSockets();
  const live = new LiveStream({
    url: 'ws://box/api/v1/devices/gate/live/sub',
    createSocket: sockets.create,
    onInit: () => true,
    onData: (bytes) => data.push(bytes.byteLength),
    onState: (state, detail) => states.push([state, detail]),
    ...overrides,
  });
  /** A connection as the server makes it: the description, the init segment and one frame. */
  const plays = (index: number) => {
    const socket = sockets.at(index);
    socket.open();
    socket.text(INIT);
    socket.binary([0]);
    socket.binary([1]);
    return socket;
  };
  return { live, states, data, sockets, opened: sockets.opened, at: sockets.at, plays };
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('the wait before connecting again depends on why the socket closed', () => {
  const others = [0, 1, 2, 3, 4, 9].map((attempt) => reconnectDelay(attempt, 1006));
  expect(others).toEqual([500, 1000, 2000, 4000, 5000, 5000]);
  expect(reconnectDelay(0, null)).toBe(500);

  // The stream restarted: come back now. Not twice in a row, though.
  expect(reconnectDelay(0, 4001)).toBe(0);
  expect(reconnectDelay(1, 4001)).toBe(1000);
  expect(reconnectDelay(3, 4001)).toBe(4000);

  // This viewer was too slow: at once would only be too slow again.
  expect(reconnectDelay(0, 4002)).toBe(500);
  expect(reconnectDelay(2, 4002)).toBe(2000);

  // Nothing to show yet, or the server is going away: never sooner than a second.
  expect(reconnectDelay(0, 4004)).toBe(1000);
  expect(reconnectDelay(2, 4004)).toBe(2000);
  // Never more than two: a camera that comes back should show soon.
  expect(reconnectDelay(9, 4004)).toBe(2000);
  expect(reconnectDelay(9, 1001)).toBe(5000);
  expect(reconnectDelay(0, 1001)).toBe(1000);
});

test('the description comes first, then every binary message is media', () => {
  const { live, states, data, at } = stream();
  live.start();
  const socket = at(0);

  expect(socket.url).toBe('ws://box/api/v1/devices/gate/live/sub');
  expect(socket.binaryType).toBe('arraybuffer');
  socket.open();
  socket.text(INIT);
  // The init segment is not a picture yet; the first fragment is.
  socket.binary([1, 2, 3]);
  expect(states.map(([state]) => state)).toEqual(['connecting']);
  socket.binary([4, 5]);
  socket.binary([6]);

  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);
  expect(data).toEqual([3, 2, 1]);
});

test('the description is handed over at the start of every connection', () => {
  const inits: string[] = [];
  const { live, plays, opened } = stream({
    onInit: (init) => {
      inits.push(`${init.codec} ${init.width}x${init.height}`);
      return true;
    },
  });
  live.start();
  plays(0).serverCloses(4001);
  vi.advanceTimersByTime(0);
  plays(1);

  expect(opened).toHaveLength(2);
  expect(inits).toEqual(['avc1.64001F 640x360', 'avc1.64001F 640x360']);
});

test('the camera’s clock is handed over from the description and from the messages between fragments', () => {
  const offsets: (number | null)[] = [];
  const { live, at, data } = stream({
    onInit: (init) => {
      offsets.push(init.cameraOffsetMs);
      return true;
    },
    onClock: (offset) => offsets.push(offset),
  });
  live.start();
  const socket = at(0);
  socket.open();
  socket.text({ ...INIT, startMs: 1_000_000, cameraOffsetMs: -12.5 });
  socket.binary([0]);
  socket.binary([1]);
  socket.text({ type: 'clock', cameraOffsetMs: -11 });
  socket.text({ type: 'something else', cameraOffsetMs: 3 });
  socket.onmessage?.({ data: 'not even JSON' });
  socket.binary([2]);

  expect(offsets).toEqual([-12.5, -11]);
  // Text between fragments is no fragment.
  expect(data).toEqual([1, 1, 1]);
});

test('a shift of time zero on the server’s clock (a re-anchor the server absorbed) is handed over, and is no fragment', () => {
  const shifts: number[] = [];
  const { live, at, data } = stream({ onShift: (startMs) => shifts.push(startMs) });
  live.start();
  const socket = at(0);
  socket.open();
  socket.text({ ...INIT, startMs: 1_000_000 });
  socket.binary([0]);
  socket.binary([1]);
  socket.text({ type: 'shift', startMs: 1_004_000.5 });
  socket.text({ type: 'shift', startMs: 'soon' });
  socket.binary([2]);

  expect(shifts).toEqual([1_004_000.5]);
  expect(data).toEqual([1, 1, 1]);
});

test('bursts four seconds apart and a re-anchor in the middle keep the stream playing while the server says alive', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  for (let frame = 0; frame < 20; frame++) {
    vi.advanceTimersByTime(40);
    socket.binary([frame]);
  }

  for (let burst = 0; burst < 6; burst++) {
    // Four seconds in which nothing comes but the server's word that all is well.
    aliveFor(socket, 4);
    // Then the delayed frames, all at once; the third burst comes with a shift (the timeline re-anchored).
    if (burst === 2) socket.text({ type: 'shift', startMs: 1_004_000 });
    for (let frame = 0; frame < 100; frame++) {
      vi.advanceTimersByTime(1);
      socket.binary([frame]);
    }
  }

  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);
});

test('how far the first burst reaches is handed over, when the server says it and it makes sense', () => {
  const reaches: (number | null)[] = [];
  const { live, at } = stream({
    onInit: (init) => {
      reaches.push(init.backlogMs);
      return true;
    },
  });
  live.start();
  for (const backlogMs of [1240.5, undefined, -40, 'far']) {
    const socket = at(-1);
    socket.open();
    socket.text({ ...INIT, startMs: 1_000_000, backlogMs });
    socket.serverCloses(4001);
    vi.advanceTimersByTime(5000);
  }

  expect(reaches).toEqual([1240.5, null, null, null]);
});

test('where the stream’s time zero is on the server’s clock is handed over, when the server says it', () => {
  const starts: (number | null)[] = [];
  const { live, at } = stream({
    onInit: (init) => {
      starts.push(init.startMs);
      return true;
    },
  });
  live.start();
  at(0).open();
  at(0).text({ ...INIT, startMs: 1791792001040.011 });
  at(0).serverCloses(4001);
  vi.advanceTimersByTime(5000);
  // A server from before Task 41, or the mocked box, does not say it; nor does a value that is not a time.
  at(1).open();
  at(1).text(INIT);
  at(1).serverCloses(4001);
  vi.advanceTimersByTime(5000);
  at(2).open();
  at(2).text({ ...INIT, startMs: 'soon' });

  expect(starts).toEqual([1791792001040.011, null, null]);
});

test('a codec the browser cannot play ends the stream with the codec named and no reconnect', () => {
  const { live, states, opened, at } = stream({ onInit: () => false });
  live.start();
  const socket = at(0);

  socket.open();
  socket.text(INIT);
  vi.advanceTimersByTime(60_000);

  expect(states.at(-1)).toEqual(['unsupported', 'avc1.64001F']);
  expect(socket.closed).toBe(true);
  expect(opened).toHaveLength(1);
});

test('a closed socket is reopened with a growing wait', () => {
  const { live, states, opened, at } = stream();
  live.start();

  at(0).open();
  at(0).serverCloses(1006);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
  vi.advanceTimersByTime(499);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);

  at(1).serverCloses(1006);
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(3);

  // Trying again is not news: the tile says "reconnecting" once, not at every attempt.
  expect(states.map(([state]) => state)).toEqual(['connecting', 'reconnecting']);
});

test('a viewer cut off as too slow backs off, and the waits start over only after sustained playback', () => {
  const { live, plays, opened } = stream();
  live.start();

  // Cut off right after the first picture: the first bytes prove nothing.
  plays(0).serverCloses(4002);
  vi.advanceTimersByTime(499);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);

  // Played, but not for long enough: the wait keeps growing.
  const second = plays(1);
  vi.advanceTimersByTime(STABLE_PLAY_MS - 1);
  second.serverCloses(4002);
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(3);

  // Played for five seconds: the next trouble is a first one again.
  const third = plays(2);
  vi.advanceTimersByTime(STABLE_PLAY_MS);
  third.serverCloses(4002);
  vi.advanceTimersByTime(500);
  expect(opened).toHaveLength(4);
});

test('bytes that arrive while the picture stands still are not playback', () => {
  let moving = false;
  const { live, plays, opened } = stream({ isPlaying: () => moving });
  live.start();
  plays(0).serverCloses(1006);
  vi.advanceTimersByTime(500);

  const second = plays(1);
  vi.advanceTimersByTime(STABLE_PLAY_MS * 1.5);
  second.binary([2]);
  moving = true;
  second.serverCloses(1006);
  // Asked at five seconds, the picture had not moved: this is the second failure in a row.
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);

  // It is asked again every five seconds while the connection lasts.
  const third = plays(2);
  vi.advanceTimersByTime(STABLE_PLAY_MS);
  third.serverCloses(1006);
  vi.advanceTimersByTime(500);
  expect(opened).toHaveLength(4);
});

test('a stream the server restarted reconnects at once and goes on saying it plays', () => {
  const { live, states, plays, opened } = stream();
  live.start();
  const first = plays(0);

  first.serverCloses(4001);
  vi.advanceTimersByTime(0);

  expect(opened).toHaveLength(2);
  expect(first.closed).toBe(true);
  plays(1);
  // No "reconnecting" in between: the last picture stays and the next one follows it.
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);
});

test('a stream that restarts again before it played is news, and waits', () => {
  const { live, states, plays, opened } = stream();
  live.start();
  plays(0).serverCloses(4001);
  vi.advanceTimersByTime(0);

  // A frame the server's writer refuses closes every new connection the same way.
  plays(1).serverCloses(4001);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(3);
});

test('no stream yet waits at least a second and says it waits for the camera, until a picture comes', () => {
  const { live, states, plays, opened, at } = stream();
  live.start();

  at(0).open();
  at(0).serverCloses(4004);
  expect(states.at(-1)).toEqual(['waiting', undefined]);
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);

  at(1).open();
  at(1).serverCloses(4004);
  vi.advanceTimersByTime(1000);
  expect(opened).toHaveLength(3);
  plays(2);

  expect(states.map(([state]) => state)).toEqual(['connecting', 'waiting', 'playing']);
});

test('a restarted stream that has no keyframe yet is asked again quietly, and stays live', () => {
  const { live, states, plays, opened, at } = stream();
  live.start();
  plays(0).serverCloses(4001);
  vi.advanceTimersByTime(0);

  // The real hub answers "no stream yet" within milliseconds, until the camera's next keyframe.
  for (let attempt = 1; attempt <= 6; attempt++) {
    at(attempt).open();
    at(attempt).serverCloses(4004);
    vi.advanceTimersByTime(RESTART_RETRY_MS - 1);
    expect(opened).toHaveLength(attempt + 1);
    vi.advanceTimersByTime(1);
    expect(opened).toHaveLength(attempt + 2);
  }
  plays(7);
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);

  // Those were not failures: the next real one waits as a second in a row, not as an eighth.
  at(7).serverCloses(1006);
  vi.advanceTimersByTime(1000);
  expect(opened).toHaveLength(9);
});

test('a camera that stays away after a restart turns the tile to waiting after three seconds', () => {
  const { live, states, plays, opened, at } = stream();
  live.start();
  plays(0).serverCloses(4001);
  vi.advanceTimersByTime(0);

  const start = Date.now();
  let asked = 1;
  while (Date.now() - start < RESTART_GRACE_MS) {
    at(asked).open();
    at(asked).serverCloses(4004);
    expect(states.at(-1)?.[0]).toBe('playing');
    vi.advanceTimersByTime(RESTART_RETRY_MS);
    asked += 1;
  }
  expect(RESTART_GRACE_MS).toBe(3000);
  at(asked).open();
  at(asked).serverCloses(4004);

  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing', 'waiting']);
  // From here on it is "no stream yet" as always: a second, then two.
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(asked + 1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(asked + 2);
});

test('a camera known to be offline is asked for as seldom as its owner says', () => {
  const { live, states, opened, at } = stream({ waitForStreamMs: 30_000 });
  live.start();

  at(0).open();
  at(0).serverCloses(4004);
  vi.advanceTimersByTime(29_999);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);
  at(1).serverCloses(4004);
  vi.advanceTimersByTime(30_000);

  expect(opened).toHaveLength(3);
  expect(states.at(-1)?.[0]).toBe('waiting');
});

test('a playing stream without a frame for three seconds says so, keeps its socket, and is live again at the next frame', () => {
  const { live, states, plays, opened } = stream();
  live.start();
  const socket = plays(0);
  // Twenty-five frames a second for two seconds.
  for (let frame = 0; frame < 50; frame++) {
    vi.advanceTimersByTime(40);
    socket.binary([frame]);
  }

  vi.advanceTimersByTime(STALL_MS - 1);
  expect(states.at(-1)?.[0]).toBe('playing');
  vi.advanceTimersByTime(1);
  expect(states.at(-1)?.[0]).toBe('stalled');
  expect(socket.closed).toBe(false);
  expect(opened).toHaveLength(1);

  socket.binary([1]);
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing', 'stalled', 'playing']);

  // And it is watched again.
  vi.advanceTimersByTime(STALL_MS);
  expect(states.at(-1)?.[0]).toBe('stalled');
});

/** The server's "alive" once a second for `seconds`, as it says it while the camera sends no frame. */
function aliveFor(socket: { text: (value: object) => void }, seconds: number) {
  for (let second = 0; second < seconds; second++) {
    vi.advanceTimersByTime(1000);
    socket.text({ type: 'alive' });
  }
}

test('a camera that sends no frame for 3.6 seconds while the connection is alive is not stalled', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  for (let frame = 0; frame < 50; frame++) {
    vi.advanceTimersByTime(40);
    socket.binary([frame]);
  }

  // A smart codec: ten frames, then 3.6 seconds of nothing, again and again.
  for (let pause = 0; pause < 5; pause++) {
    aliveFor(socket, 3);
    vi.advanceTimersByTime(600);
    for (let frame = 0; frame < 10; frame++) {
      vi.advanceTimersByTime(5);
      socket.binary([frame]);
    }
  }

  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);
});

test('a camera quiet for ten seconds is stalled even though the connection is alive', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  vi.advanceTimersByTime(40);
  socket.binary([1]);

  aliveFor(socket, 9);
  expect(states.at(-1)?.[0]).toBe('playing');
  aliveFor(socket, 2);

  expect(states.at(-1)?.[0]).toBe('stalled');
  socket.binary([2]);
  expect(states.at(-1)?.[0]).toBe('playing');
});

test('a connection that stops saying it is alive is stalled after the usual three seconds', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  vi.advanceTimersByTime(40);
  socket.binary([1]);
  aliveFor(socket, 1);

  vi.advanceTimersByTime(2000);
  expect(states.at(-1)?.[0]).toBe('playing');
  vi.advanceTimersByTime(2000);

  expect(states.at(-1)?.[0]).toBe('stalled');
});

test('a slow camera is stalled only after three of its own frame intervals', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  // One frame in two seconds.
  for (let frame = 0; frame < 3; frame++) {
    vi.advanceTimersByTime(2000);
    socket.binary([frame]);
  }
  expect(states.at(-1)?.[0]).toBe('playing');

  vi.advanceTimersByTime(5999);
  expect(states.at(-1)?.[0]).toBe('playing');
  vi.advanceTimersByTime(1);
  expect(states.at(-1)?.[0]).toBe('stalled');
});

test('a stream that restarts while it is stalled is not live: the tile says it reconnects', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  vi.advanceTimersByTime(STALL_MS);

  socket.serverCloses(4001);

  expect(states.map(([state]) => state)).toEqual([
    'connecting',
    'playing',
    'stalled',
    'reconnecting',
  ]);
});

test('a server that is going away is given a second', () => {
  const { live, states, plays, opened } = stream();
  live.start();

  plays(0).serverCloses(1001);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);
});

test('stopping closes the socket and nothing connects again', () => {
  const { live, data, states, opened, at } = stream();
  live.start();
  const socket = at(0);

  live.stop();
  socket.open();
  socket.text(INIT);
  socket.binary([1]);
  socket.serverCloses(1006);
  vi.advanceTimersByTime(60_000);

  expect(socket.closed).toBe(true);
  expect(socket.onmessage).toBeNull();
  expect(socket.onclose).toBeNull();
  expect(opened).toHaveLength(1);
  expect(data).toEqual([]);
  expect(states.map(([state]) => state)).toEqual(['connecting']);
});

test('stopping while waiting to reconnect cancels the reconnect', () => {
  const { live, opened, at } = stream();
  live.start();
  at(0).serverCloses(1006);

  live.stop();
  vi.advanceTimersByTime(60_000);

  expect(opened).toHaveLength(1);
});

test('a message that is not the description where one is due closes the socket and reconnects with a wait', () => {
  for (const first of [
    (socket: ReturnType<typeof fakeSockets>['opened'][number]) => {
      socket.binary([1, 2, 3]);
    },
    (socket: ReturnType<typeof fakeSockets>['opened'][number]) => {
      socket.text({ type: 'init', codec: 7 });
    },
    (socket: ReturnType<typeof fakeSockets>['opened'][number]) => {
      socket.onmessage?.({ data: 'not json' });
    },
  ]) {
    const { live, states, opened, at } = stream();
    live.start();
    at(0).open();

    first(at(0));

    expect(states.at(-1)?.[0]).toBe('reconnecting');
    expect(at(0).closed).toBe(true);
    vi.advanceTimersByTime(499);
    expect(opened).toHaveLength(1);
    vi.advanceTimersByTime(1);
    expect(opened).toHaveLength(2);
    live.stop();
  }
});

test('a connection that says nothing for longer than the server lets a stream be silent is given up and made again', () => {
  const { live, states, opened, at } = stream();
  live.start();
  at(0).open();
  at(0).text(INIT);

  vi.advanceTimersByTime(MEDIA_TIMEOUT_MS - 1);
  expect(at(0).closed).toBe(false);
  vi.advanceTimersByTime(1);

  expect(at(0).closed).toBe(true);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
  vi.advanceTimersByTime(500);
  expect(opened).toHaveLength(2);
});

test('a playing stream that falls silent stops saying it plays', () => {
  const { live, states, plays, opened } = stream();
  live.start();
  const socket = plays(0);

  // A camera of one frame in sixteen seconds is the slowest the recorder supports, and is
  // not silence: the time counts from the last frame.
  for (let frame = 0; frame < 20; frame++) {
    vi.advanceTimersByTime(16_000);
    socket.binary([frame]);
  }
  // Before its second frame the camera's pace is not known: it reads as stalled once, then never again.
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing', 'stalled', 'playing']);
  expect(opened).toHaveLength(1);
  // The server ends a stream itself when a frame comes more than 30 s after the one before.
  expect(MEDIA_TIMEOUT_MS).toBeGreaterThan(30_000);

  // The laptop slept, or the network went without a word.
  vi.advanceTimersByTime(MEDIA_TIMEOUT_MS);

  expect(socket.closed).toBe(true);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
});

test('a player that gave up is told to the user, and the stream is fetched again with a wait', () => {
  const { live, states, plays, opened } = stream();
  live.start();
  const first = plays(0);

  live.fail('The browser could not decode the video.');

  expect(first.closed).toBe(true);
  expect(states.at(-1)).toEqual(['failed', 'The browser could not decode the video.']);
  // Not at once: bytes the browser refuses would be refused again, in a loop.
  vi.advanceTimersByTime(499);
  expect(opened).toHaveLength(1);
  vi.advanceTimersByTime(1);
  expect(opened).toHaveLength(2);

  plays(1);
  live.fail('The browser could not decode the video.');
  vi.advanceTimersByTime(999);
  expect(opened).toHaveLength(2);
  vi.advanceTimersByTime(1);
  plays(2);

  expect(states.map(([state]) => state)).toEqual([
    'connecting',
    'playing',
    'failed',
    'playing',
    'failed',
    'playing',
  ]);
});

test('a connection refused before it opened asks whether the session is still there', async () => {
  const checkSession = vi.fn(() => Promise.resolve(false));
  const { live, states, opened, at } = stream({ checkSession });
  live.start();

  // A refused upgrade carries no body: all the browser says is "closed".
  at(0).serverCloses(1006);
  await vi.advanceTimersByTimeAsync(0);

  expect(checkSession).toHaveBeenCalledTimes(1);
  expect(states.at(-1)).toEqual(['signedOut', undefined]);
  await vi.advanceTimersByTimeAsync(60_000);
  expect(opened).toHaveLength(1);
});

test('with the session still there, or the question unanswered, it goes on trying', async () => {
  const answers = [() => Promise.resolve(true), () => Promise.reject<boolean>(new Error('down'))];
  const checkSession = vi.fn(() => (answers.shift() ?? (() => Promise.resolve(true)))());
  const { live, states, opened, at } = stream({ checkSession });
  live.start();

  at(0).serverCloses(1006);
  await vi.advanceTimersByTimeAsync(500);
  at(1).serverCloses(1006);
  await vi.advanceTimersByTimeAsync(1000);

  expect(checkSession).toHaveBeenCalledTimes(2);
  expect(opened).toHaveLength(3);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
});

test('a close the server explained, or one after the socket opened, is not about the session', () => {
  const checkSession = vi.fn(() => Promise.resolve(false));
  const { live, plays, at } = stream({ checkSession });
  live.start();

  at(0).serverCloses(4004);
  vi.advanceTimersByTime(1000);
  plays(1).serverCloses(1006);

  expect(checkSession).not.toHaveBeenCalled();
});

test('a stream started again after a stop begins from the beginning', () => {
  const { live, states, opened, at } = stream();
  live.start();
  at(0).serverCloses(1006);
  vi.advanceTimersByTime(500);
  at(1).serverCloses(1006);
  live.stop();

  live.start();
  at(2).serverCloses(1006);
  vi.advanceTimersByTime(500);

  expect(opened).toHaveLength(4);
  expect(states.map(([state]) => state)).toEqual([
    'connecting',
    'reconnecting',
    'connecting',
    'reconnecting',
  ]);
});

test('after a reconnect for silence the server’s old frame is not called live, until frames really come', () => {
  const { live, states, plays, at } = stream();
  live.start();
  plays(0);
  vi.advanceTimersByTime(MEDIA_TIMEOUT_MS);
  expect(states.at(-1)?.[0]).toBe('reconnecting');
  vi.advanceTimersByTime(500);

  // The hub hands out what it has: one fragment, thirty-five seconds old.
  const second = plays(1);
  expect(states.at(-1)?.[0]).toBe('stalled');
  // More of the same backlog, in the same burst, proves nothing either.
  vi.advanceTimersByTime(100);
  second.binary([2]);
  expect(states.at(-1)?.[0]).toBe('stalled');

  vi.advanceTimersByTime(401);
  second.binary([3]);
  expect(states.map(([state]) => state)).toEqual([
    'connecting',
    'playing',
    'stalled',
    'reconnecting',
    'stalled',
    'playing',
  ]);
  // From here it is an ordinary playing stream: three seconds without a frame is a stall.
  vi.advanceTimersByTime(STALL_MS);
  expect(states.at(-1)?.[0]).toBe('stalled');
  expect(at(1).closed).toBe(false);
});

test('a camera of one frame in five seconds, its pace known from the device list, never reads as stalled', () => {
  const { live, states, plays } = stream({ frameIntervalMs: 5000 });
  live.start();
  const socket = plays(0);

  for (let frame = 0; frame < 6; frame++) {
    vi.advanceTimersByTime(5000);
    socket.binary([frame]);
  }
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing']);

  // Three of its intervals without a frame is a stall for it too.
  vi.advanceTimersByTime(14_999);
  expect(states.at(-1)?.[0]).toBe('playing');
  vi.advanceTimersByTime(1);
  expect(states.at(-1)?.[0]).toBe('stalled');
});

test('the few milliseconds between the frames of the first burst are not taken for the camera’s pace', () => {
  const { live, states, plays } = stream();
  live.start();
  const socket = plays(0);
  for (let frame = 0; frame < 5; frame++) {
    vi.advanceTimersByTime(2);
    socket.binary([frame]);
  }

  for (let frame = 0; frame < 5; frame++) {
    vi.advanceTimersByTime(5000);
    socket.binary([frame]);
  }

  // Unknown pace: stalled once, at three seconds. One real interval settles it; no flapping after.
  expect(states.map(([state]) => state)).toEqual(['connecting', 'playing', 'stalled', 'playing']);
});

test('a tally counts the bytes of the messages and the connections lost', () => {
  const tally = new NetworkTally();
  const { live, at, plays } = stream({ tally });
  live.start();
  const first = plays(0);
  first.binary([2, 3, 4]);
  expect(tally.read().bytes).toBe(5);
  expect(tally.read().reconnects).toBe(0);

  first.serverCloses(1006);
  expect(tally.read().reconnects).toBe(1);
  vi.advanceTimersByTime(600);
  at(1).open();
  live.stop();
});
