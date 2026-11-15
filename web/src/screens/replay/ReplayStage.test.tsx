import { act, render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { TimeCell } from '../playback';
import { spanOn } from './ReplayPanel';
import { ReplayPicture } from './ReplayStage';
import { DEFAULT_REPLAY_LAYERS } from './replayLayers';
import { ReplayTrace } from './replayTrace';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);

/** One frame on the sub stream at T0 with a kept person; main is sub + 600 ms. */
function trace(): ReplayTrace {
  const made = new ReplayTrace('sub', 600);
  made.add(
    [
      { atMs: T0, stage: 'decode', code: 'decoded' },
      {
        atMs: T0,
        stage: 'detector',
        code: 'detected',
        value: 0,
        line: 0.5,
        boxes: [
          { x1: 0.1, y1: 0.1, x2: 0.3, y2: 0.6, score: 0.8, label: 'person', code: '', track: 0 },
        ],
      },
    ],
    T0 + 1000,
  );
  return made;
}

test('the overlay follows the stream the player shows now, by the offset', () => {
  const time = new TimeCell();
  time.set(T0 + 600);
  const replay = trace();
  const { rerender } = render(
    <ReplayPicture
      trace={replay}
      version={replay.version}
      time={time}
      playerStream="main"
      layers={DEFAULT_REPLAY_LAYERS}
      zones={[]}
    />,
  );
  // On main, 600 ms after the sub frame's time is that frame.
  expect(screen.getByText(/Person/)).toBeInTheDocument();
  // The viewer switched to LQ (sub): the same moment of the picture is no frame of the trace.
  rerender(
    <ReplayPicture
      trace={replay}
      version={replay.version}
      time={time}
      playerStream="sub"
      layers={DEFAULT_REPLAY_LAYERS}
      zones={[]}
    />,
  );
  expect(screen.queryByText(/Person/)).toBeNull();
  act(() => {
    time.set(T0);
  });
  expect(screen.getByText(/Person/)).toBeInTheDocument();
});

test('a span picked on one stream is moved by the offset onto the other', () => {
  const span = { fromMs: T0, toMs: T0 + 30_000 };
  expect(spanOn(span, 'sub', 'main', 600)).toEqual({ fromMs: T0 + 600, toMs: T0 + 30_600 });
  expect(spanOn(span, 'main', 'sub', 600)).toEqual({ fromMs: T0 - 600, toMs: T0 + 29_400 });
  expect(spanOn(span, 'main', 'main', 600)).toBe(span);
  expect(spanOn(span, 'sub', 'main', null)).toBe(span);
});
