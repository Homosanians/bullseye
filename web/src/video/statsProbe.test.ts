import { expect, test } from 'vitest';
import { NetworkTally, VideoProbe, type ProbedVideo } from './statsProbe';

/** A video element the test moves by hand. */
class FakeVideo extends EventTarget implements ProbedVideo {
  currentTime = 10;
  paused = false;
  seeking = false;
  videoWidth = 1920;
  videoHeight = 1080;
  ranges: [number, number][] = [[5, 12.5]];
  total = 0;
  dropped = 0;

  get buffered() {
    const ranges = this.ranges;
    return {
      length: ranges.length,
      start: (index: number) => ranges[index]?.[0] ?? 0,
      end: (index: number) => ranges[index]?.[1] ?? 0,
    };
  }

  getVideoPlaybackQuality = () => ({
    totalVideoFrames: this.total,
    droppedVideoFrames: this.dropped,
  });

  say(type: string) {
    this.dispatchEvent(new Event(type));
  }
}

function probe() {
  let now = 1_000_000;
  const clock = {
    advance(ms: number) {
      now += ms;
    },
  };
  return { probe: new VideoProbe(() => now), clock, video: new FakeVideo() };
}

test('the buffer ahead is the end of the range the playhead is in, minus the playhead', () => {
  const { probe: p, video } = probe();
  p.attach(video);
  expect(p.read().bufferAheadSeconds).toBeCloseTo(2.5);
  video.currentTime = 20;
  expect(p.read().bufferAheadSeconds).toBe(0);
});

test('decoded fps is the frames shown since the last reading, over the time between', () => {
  const { probe: p, clock, video } = probe();
  p.attach(video);
  expect(p.read().decodedFps).toBeNull();
  clock.advance(2000);
  video.total = 60;
  video.dropped = 10;
  const reading = p.read();
  expect(reading.decodedFps).toBe(25);
  expect(reading).toMatchObject({ droppedFrames: 10, totalFrames: 60, width: 1920, height: 1080 });
  // A reading inside a second repeats the last rate.
  clock.advance(100);
  video.total = 200;
  expect(p.read().decodedFps).toBe(25);
});

test('a browser that cannot say its frames gives none', () => {
  const { probe: p, video } = probe();
  (video as { getVideoPlaybackQuality?: unknown }).getVideoPlaybackQuality = undefined;
  p.attach(video);
  expect(p.read()).toMatchObject({ droppedFrames: null, totalFrames: null, decodedFps: null });
});

test('a wait that ends is a stall, counted with its length; one that has not ended counts up to now', () => {
  const { probe: p, clock, video } = probe();
  p.attach(video);
  video.say('waiting');
  clock.advance(700);
  expect(p.read()).toMatchObject({ stalls: 1, stallMs: 700, lastStall: { durationMs: 700 } });
  clock.advance(300);
  video.say('playing');
  expect(p.read()).toMatchObject({ stalls: 1, stallMs: 1000, lastStall: { durationMs: 1000 } });
  clock.advance(5000);
  video.say('waiting');
  clock.advance(200);
  video.say('playing');
  expect(p.read()).toMatchObject({ stalls: 2, stallMs: 1200, lastStall: { durationMs: 200 } });
});

test('a seek, or a wait while paused, is no stall', () => {
  const { probe: p, clock, video } = probe();
  p.attach(video);
  video.seeking = true;
  video.say('waiting');
  clock.advance(500);
  video.seeking = false;
  video.say('playing');
  video.paused = true;
  video.say('waiting');
  clock.advance(500);
  video.say('playing');
  expect(p.read().stalls).toBe(0);
  // A wait that a seek then takes over is dropped.
  video.paused = false;
  video.say('waiting');
  video.say('seeking');
  video.say('playing');
  expect(p.read().stalls).toBe(0);
});

test('moving to the other element keeps the counts and stops listening to the first', () => {
  const { probe: p, clock, video } = probe();
  const other = new FakeVideo();
  p.attach(video);
  video.say('waiting');
  clock.advance(100);
  video.say('playing');
  p.attach(other);
  video.say('waiting');
  clock.advance(100);
  video.say('playing');
  expect(p.read().stalls).toBe(1);
  other.say('waiting');
  clock.advance(100);
  other.say('playing');
  expect(p.read().stalls).toBe(2);
  p.dispose();
  other.say('waiting');
  expect(p.read().stalls).toBe(2);
});

test('the tally counts bytes and lost connections', () => {
  const tally = new NetworkTally();
  tally.bytes(100);
  tally.bytes(50);
  tally.reconnect();
  expect(tally.read()).toEqual({ bytes: 150, reconnects: 1 });
});
