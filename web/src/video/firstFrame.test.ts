import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeVideo } from './fakes';
import { FIRST_FRAME_SLOW_MS, onNextFrame } from './firstFrame';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('it waits for the first frame the browser presents, and says so once', () => {
  const video = new FakeVideo();
  const done = vi.fn();
  onNextFrame(video, done);

  expect(done).not.toHaveBeenCalled();
  video.present(1);
  video.present(2);

  expect(done).toHaveBeenCalledTimes(1);
  expect(video.frameCallbacksWaiting).toBe(0);
});

test('a paused, seeked frame that comes without a frame callback counts, once a frame is decoded', () => {
  const video = new FakeVideo();
  const done = vi.fn();
  onNextFrame(video, done);

  // Seeked, but nothing decoded yet: not a picture.
  video.emit('seeked');
  expect(done).not.toHaveBeenCalled();

  video.readyState = 2;
  video.emit('seeked');
  expect(done).toHaveBeenCalledTimes(1);
});

test('a time update with a decoded frame counts, for a paused video that shows no frame callback', () => {
  const video = new FakeVideo();
  const done = vi.fn();
  onNextFrame(video, done);

  video.emit('timeupdate');
  expect(done).not.toHaveBeenCalled();
  video.readyState = 2;
  video.emit('timeupdate');

  expect(done).toHaveBeenCalledTimes(1);
});

test('a browser without frame callbacks is told by loadeddata', () => {
  const video = new FakeVideo();
  Object.defineProperty(video, 'requestVideoFrameCallback', { value: undefined });
  const done = vi.fn();
  onNextFrame(video, done);

  video.readyState = 2;
  video.emit('loadeddata');

  expect(done).toHaveBeenCalledTimes(1);
});

test('a frame that is slow is said to be once, and the wait goes on to the frame', () => {
  const video = new FakeVideo();
  const done = vi.fn();
  const slow = vi.fn();
  onNextFrame(video, done, slow);

  vi.advanceTimersByTime(FIRST_FRAME_SLOW_MS - 1);
  expect(slow).not.toHaveBeenCalled();
  vi.advanceTimersByTime(1);
  vi.advanceTimersByTime(FIRST_FRAME_SLOW_MS * 5);

  expect(slow).toHaveBeenCalledTimes(1);
  expect(done).not.toHaveBeenCalled();
  video.present(1);
  expect(done).toHaveBeenCalledTimes(1);
});

test('giving up leaves nothing waiting and never calls back', () => {
  const video = new FakeVideo();
  const done = vi.fn();
  const cancel = onNextFrame(video, done);

  cancel();
  video.present(1);
  vi.advanceTimersByTime(FIRST_FRAME_SLOW_MS * 2);

  expect(done).not.toHaveBeenCalled();
  expect(video.frameCallbacksWaiting).toBe(0);
});
