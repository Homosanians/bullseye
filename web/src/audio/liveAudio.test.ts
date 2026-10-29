import { expect, test, vi } from 'vitest';
import { fakeSockets } from '../video/fakes';
import { FakeAudioSource } from './fakeAudioSource';
import { openLiveAudio } from './liveAudio';

const plays = () => true;

function opened(options: Parameters<typeof openLiveAudio>[2] = {}) {
  const sockets = fakeSockets();
  const feed = openLiveAudio('/api/v1/devices/cam/live/main/audio?codec=pass', sockets.create, {
    support: plays,
    ...options,
  });
  return { feed, socket: sockets.at(0) };
}

test('the feed adds its buffer once the codec is known and appends one piece at a time', () => {
  const { feed, socket } = opened();
  const source = new FakeAudioSource();
  source.open();
  feed.attach(source);
  expect(source.mimes).toEqual([]);
  socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  expect(source.mimes).toEqual(['audio/mp4; codecs="mp4a.40.2"']);
  socket.binary([1, 2, 3]);
  socket.binary([4, 5]);
  const buffer = source.buffers[0];
  expect(buffer?.appended).toEqual([3]);
  buffer?.finish([0, 0.1]);
  expect(buffer?.appended).toEqual([3, 2]);
  buffer?.finish([0, 0.2]);
  expect(feed.bufferedEnd).toBe(0.2);
  expect(buffer?.overlapping).toBe(0);
});

test('an expected codec lets the buffer be added before the socket says it', () => {
  const { feed, socket } = opened({ expectedCodec: 'PCMA' });
  const source = new FakeAudioSource();
  feed.attach(source);
  source.open();
  expect(source.mimes).toEqual(['audio/mp4; codecs="alaw"']);
  socket.text({ type: 'audio-init', codec: 'alaw' });
  expect(source.buffers[0]?.types).toEqual([]);
});

test('an audio gap and alive keep the feed going', () => {
  const { feed, socket } = opened();
  socket.text({ type: 'audio-init', codec: 'opus' });
  socket.text({ type: 'audio-gap' });
  socket.text({ type: 'alive' });
  expect(feed.failed).toBeNull();
  expect(socket.closed).toBe(false);
});

test('a codec the box cannot serve or a stream without audio is unsupported', () => {
  for (const code of [4004, 4005]) {
    const onFailed = vi.fn();
    const { feed, socket } = opened({ onFailed });
    socket.serverCloses(code);
    expect(feed.failed).toBe('unsupported');
    expect(onFailed).toHaveBeenCalledWith('unsupported');
  }
});

test('a codec this browser does not play is unsupported', () => {
  const { feed, socket } = opened({ support: () => false });
  socket.text({ type: 'audio-init', codec: 'opus' });
  expect(feed.failed).toBe('unsupported');
  expect(socket.closed).toBe(true);
});

test('any other close fails the socket, and closing it ourselves fails nothing', () => {
  const broken = opened();
  broken.socket.serverCloses(1006);
  expect(broken.feed.failed).toBe('socket');
  const ours = opened();
  ours.feed.close();
  expect(ours.socket.closed).toBe(true);
  expect(ours.feed.failed).toBeNull();
});

test('a long unmute drops the audio already played', () => {
  const { feed, socket } = opened();
  const source = new FakeAudioSource();
  source.open();
  feed.attach(source);
  socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  socket.binary([1]);
  socket.binary([2]);
  source.buffers[0]?.finish([0, 20]);
  expect(source.buffers[0]?.removed).toEqual([[0, 10]]);
});
