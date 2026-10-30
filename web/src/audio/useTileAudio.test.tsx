import { act, render, renderHook, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import type { CameraAudio, SegmentAudio, StreamAudio } from '../api/types';
import { fakeSockets } from '../video/fakes';
import { audioMime } from './audioSupport';
import { FakeAudioSource } from './fakeAudioSource';
import { openLiveAudio } from './liveAudio';
import { SpeakerButton } from './SpeakerButton';
import { useTileAudio } from './useTileAudio';

const chrome = (mime: string) => ['mp4a.40.2', 'opus', 'flac'].map(audioMime).includes(mime);

function camera(codec: string | null, overrides: Partial<CameraAudio> = {}): CameraAudio {
  const stream: StreamAudio = {
    role: 'main',
    state: codec === null ? 'none' : 'on',
    codec,
    sampleRate: 16_000,
    channels: 1,
    recordable: true,
  };
  return {
    deviceId: 'cam-1',
    hasInput: codec !== null,
    streams: [stream],
    readAt: null,
    transcodeTarget: null,
    talk: null,
    ...overrides,
  };
}

/** A tile: the hook and its button, as Tasks 12 and 13 put them together. */
function Tile({
  id,
  audio,
  recorded,
}: {
  id: string;
  audio: CameraAudio | null;
  recorded?: SegmentAudio | null;
}) {
  const sound = useTileAudio(id, audio, recorded, chrome);
  return (
    <div data-testid={id}>
      <SpeakerButton sound={sound.sound} reason={sound.reason} onToggle={sound.toggle} />
    </div>
  );
}

test('every tile starts muted', () => {
  render(
    <>
      <Tile id="a" audio={camera('AAC')} />
      <Tile id="b" audio={camera('AAC')} />
    </>,
  );
  expect(screen.getAllByRole('button', { name: 'Turn sound on' })).toHaveLength(2);
  expect(screen.queryByRole('button', { name: 'Turn sound off' })).toBeNull();
});

test('unmuting a tile mutes the one that was playing', async () => {
  const user = userEvent.setup();
  render(
    <>
      <Tile id="a" audio={camera('AAC')} />
      <Tile id="b" audio={camera('AAC')} />
    </>,
  );
  const [first, second] = screen.getAllByRole('button', { name: 'Turn sound on' });
  if (!first || !second) throw new Error('two tiles were rendered');
  await user.click(first);
  expect(first).toHaveAccessibleName('Turn sound off');
  expect(second).toHaveAccessibleName('Turn sound on');
  await user.click(second);
  expect(first).toHaveAccessibleName('Turn sound on');
  expect(second).toHaveAccessibleName('Turn sound off');
  await user.click(second);
  expect(screen.getAllByRole('button', { name: 'Turn sound on' })).toHaveLength(2);
});

test('a tile is muted when its camera changes', async () => {
  const user = userEvent.setup();
  const { rerender } = render(<Tile id="a" audio={camera('AAC')} />);
  await user.click(screen.getByRole('button', { name: 'Turn sound on' }));
  expect(screen.getByRole('button')).toHaveAccessibleName('Turn sound off');
  rerender(<Tile id="a" audio={camera('AAC', { deviceId: 'cam-2' })} />);
  expect(screen.getByRole('button')).toHaveAccessibleName('Turn sound on');
  // The turn was given up: going back to the first camera does not bring its sound back.
  rerender(<Tile id="a" audio={camera('AAC')} />);
  expect(screen.getByRole('button')).toHaveAccessibleName('Turn sound on');
});

test('a camera with no audio input has no speaker button', () => {
  render(
    <>
      <Tile id="a" audio={camera(null)} />
      <Tile id="b" audio={null} />
    </>,
  );
  expect(screen.queryByRole('button')).toBeNull();
});

test('footage without audio shows no audio recorded and cannot be turned on', async () => {
  const user = userEvent.setup();
  const expired: SegmentAudio = {
    codec: 'mp4a.40.2',
    sampleRate: 16_000,
    channels: 1,
    expired: true,
  };
  render(
    <>
      <Tile id="a" audio={camera('AAC')} recorded={null} />
      <Tile id="b" audio={camera('AAC')} recorded={expired} />
    </>,
  );
  for (const button of screen.getAllByRole('button', { name: 'Turn sound on' })) {
    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription('No audio recorded');
    expect(button).toHaveAttribute('title', 'No audio recorded');
    await user.click(button);
    expect(button).toHaveAccessibleName('Turn sound on');
  }
});

test('recorded audio the browser plays can be turned on', () => {
  const { result } = renderHook(() =>
    useTileAudio(
      'r',
      camera('AAC'),
      { codec: 'mp4a.40.2', sampleRate: 16_000, channels: 1, expired: false },
      chrome,
    ),
  );
  expect(result.current.sound).toBe('muted');
  expect(result.current.codec).toBe('aac@16000/1');
});

test('a pcma camera on a browser without g.711 and no transcode target cannot be turned on', () => {
  render(<Tile id="a" audio={camera('PCMA')} />);
  const button = screen.getByRole('button', { name: 'Turn sound on' });
  expect(button).toBeDisabled();
  expect(button).toHaveAccessibleDescription('Sound unavailable in this browser');
});

test('audio that falls a second behind the picture is given up and the picture keeps playing', () => {
  const { result } = renderHook(() => useTileAudio('a', camera('AAC'), undefined, chrome));
  act(() => {
    result.current.toggle();
  });
  expect(result.current.sound).toBe('on');
  expect(result.current.codec).toBe('pass');

  // The tile's fresh MediaSource: the audio buffer is added before the video's first append.
  const source = new FakeAudioSource();
  source.open();
  const sockets = fakeSockets();
  const feed = openLiveAudio('/api/v1/devices/cam-1/live/main/audio?codec=pass', sockets.create, {
    support: chrome,
    onFailed: (failure) => {
      act(() => {
        result.current.feedFailed(failure);
      });
    },
  });
  feed.attach(source);
  const socket = sockets.at(0);
  socket.text({ type: 'audio-init', codec: 'mp4a.40.2' });
  const video = source.addSourceBuffer('video/mp4; codecs="avc1.64001F"');
  const audio = source.buffers[0];
  expect(audio).not.toBe(video);

  socket.binary([1]);
  audio?.finish([0, 0.5]);
  feed.keepUp(1.2);
  expect(feed.failed).toBeNull();

  // The audio stops coming; the picture buffers on to a second past it, and is still past it a
  // second later.
  const clock = vi.spyOn(Date, 'now').mockReturnValue(10_000);
  feed.keepUp(1.5);
  expect(feed.failed).toBeNull();
  clock.mockReturnValue(11_000);
  feed.keepUp(2.5);
  clock.mockRestore();
  expect(feed.failed).toBe('behind');
  expect(socket.closed).toBe(true);
  // Its buffer is taken out, so the video is not held at the audio's end.
  expect(source.removedBuffers).toEqual([audio]);
  expect(source.removedBuffers).not.toContain(video);
  expect(result.current.sound).toBe('unavailable');
  expect(result.current.reason).toBe("Sound stopped: the camera's audio fell behind");
});

test('audio that never comes is given up once the picture is a second on', () => {
  const sockets = fakeSockets();
  const feed = openLiveAudio('/audio', sockets.create, { support: chrome });
  const source = new FakeAudioSource();
  source.open();
  feed.attach(source);
  const clock = vi.spyOn(Date, 'now').mockReturnValue(10_000);
  feed.keepUp(3);
  feed.keepUp(3.9);
  expect(feed.failed).toBeNull();
  feed.keepUp(4);
  // A second's grace: the video's burst may go in before the audio socket has answered.
  expect(feed.failed).toBeNull();
  clock.mockReturnValue(11_000);
  feed.keepUp(5);
  clock.mockRestore();
  expect(feed.failed).toBe('behind');
});

test('a broken socket mutes the tile without calling its sound unavailable', () => {
  const { result } = renderHook(() => useTileAudio('a', camera('AAC'), undefined, chrome));
  act(() => {
    result.current.toggle();
  });
  act(() => {
    result.current.feedFailed('socket');
  });
  expect(result.current.sound).toBe('muted');
});

test("nothing of a tile's sound outlives it", async () => {
  const user = userEvent.setup();
  const first = render(<Tile id="a" audio={camera('AAC')} />);
  await user.click(screen.getByRole('button', { name: 'Turn sound on' }));
  first.unmount();
  render(<Tile id="a" audio={camera('AAC')} />);
  expect(screen.getByRole('button')).toHaveAccessibleName('Turn sound on');
});
