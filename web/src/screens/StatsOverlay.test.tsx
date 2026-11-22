import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { CameraAudio, StreamStats } from '../api/types';
import { liveSoundReading, recordedSoundReading, type SoundReading } from '../audio/audioStats';
import { stats } from '../test/streamStats';
import { NetworkTally } from '../video/statsProbe';
import { StatsButton, StatsOverlay, STATS_POLL_MS } from './StatsOverlay';
import { setStatsOpen, useStatsOpen } from './statsLogic';

/*
 * The stats overlay (Task 88): it asks the box only while it is open, every two seconds, and stops
 * when it closes or goes; the button and Shift+D turn the one switch; amber marks what needs a look;
 * Copy gives the values as text.
 */

let answers: StreamStats[];
let getStreamStats: ReturnType<typeof vi.fn>;

beforeEach(() => {
  vi.useFakeTimers();
  window.localStorage.clear();
  setStatsOpen(false);
  answers = [stats()];
  getStreamStats = vi.fn(() =>
    Promise.resolve(answers[Math.min(getStreamStats.mock.calls.length - 1, answers.length - 1)]),
  );
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function Harness({ tally }: { tally?: NetworkTally }) {
  const [open, setOpen] = useStatsOpen();
  return (
    <ApiContext value={{ getStreamStats } as unknown as ApiClient}>
      <StatsButton mode="live" />
      {open && (
        <StatsOverlay
          deviceId="gate"
          role="main"
          recording={false}
          video={() => null}
          tally={tally}
          latency={() => 0.8}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </ApiContext>
  );
}

const flush = async (ms = 0) => {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
};

const pressShiftD = () => {
  fireEvent.keyDown(document.body, { key: 'D', code: 'KeyD', shiftKey: true });
};

test('it asks the box at once and every two seconds while open, and not after it closes', async () => {
  setStatsOpen(true);
  render(<Harness />);
  await flush();
  expect(getStreamStats).toHaveBeenCalledTimes(1);
  expect(getStreamStats).toHaveBeenCalledWith('gate', 'main');

  await flush(STATS_POLL_MS);
  await flush(STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(3);

  fireEvent.click(screen.getByRole('button', { name: 'Close' }));
  await flush(10 * STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(3);
  expect(screen.queryByTestId('stats-overlay')).toBeNull();
});

test('it asks nothing while it is closed, and stops when its screen goes away', async () => {
  const { unmount } = render(<Harness />);
  await flush(10 * STATS_POLL_MS);
  expect(getStreamStats).not.toHaveBeenCalled();

  pressShiftD();
  await flush();
  expect(getStreamStats).toHaveBeenCalledTimes(1);

  unmount();
  await flush(10 * STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(1);
});

test('Shift+D and the button turn the overlay on and off, and the choice is kept for the browser', async () => {
  render(<Harness />);
  expect(screen.queryByTestId('stats-overlay')).toBeNull();

  pressShiftD();
  await flush();
  expect(screen.getByTestId('stats-overlay')).toBeTruthy();
  expect(window.localStorage.getItem('bullseye.statsOverlay')).toBe('1');
  expect(screen.getByRole('button', { name: 'Debug' }).getAttribute('aria-pressed')).toBe('true');

  pressShiftD();
  await flush();
  expect(screen.queryByTestId('stats-overlay')).toBeNull();

  fireEvent.click(screen.getByRole('button', { name: 'Debug' }));
  await flush();
  expect(screen.getByTestId('stats-overlay')).toBeTruthy();
});

test('Shift+D in a text field is left to the field', async () => {
  render(
    <>
      <input aria-label="note" />
      <Harness />
    </>,
  );
  fireEvent.keyDown(screen.getByLabelText('note'), { key: 'D', code: 'KeyD', shiftKey: true });
  await flush();
  expect(screen.queryByTestId('stats-overlay')).toBeNull();
});

test('it shows the box and the browser figures, and what was not answered yet', async () => {
  setStatsOpen(true);
  getStreamStats.mockReturnValue(new Promise(() => undefined));
  render(<Harness tally={new NetworkTally()} />);
  await flush();
  expect(screen.queryByText(/Asking/)).toBeNull();
  expect(screen.getByText('0.8 s')).toBeTruthy();

  cleanup();
  getStreamStats.mockReturnValue(Promise.resolve(stats()));
  render(<Harness />);
  await flush();
  expect(screen.getByText('20.00')).toBeTruthy();
  expect(screen.getByText('6000 kbit/s')).toBeTruthy();
  expect(screen.getByText('50 ms ago')).toBeTruthy();
});

test('the received rate turns amber when it falls under 80% of what the stream usually gives', async () => {
  setStatsOpen(true);
  answers = [stats(), stats(), stats(), stats({ framesPerSecond: 12 })];
  render(<Harness />);
  await flush();
  const rate = () => screen.getByText(/^(20\.00|12\.00)/);
  expect(rate().hasAttribute('data-amber')).toBe(false);
  await flush(STATS_POLL_MS);
  await flush(STATS_POLL_MS);
  expect(rate().hasAttribute('data-amber')).toBe(false);
  await flush(STATS_POLL_MS);
  expect(rate().textContent).toBe('12.00');
  expect(rate().hasAttribute('data-amber')).toBe(true);
});

test('a box that does not answer is said, and the overlay goes on asking', async () => {
  setStatsOpen(true);
  getStreamStats.mockReturnValue(Promise.reject(new Error('down')));
  render(<Harness />);
  await flush();
  expect(screen.getByText('The server did not answer.')).toBeTruthy();
  await flush(STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(2);
});

test('Copy puts the values on the clipboard as text', async () => {
  setStatsOpen(true);
  const writeText = vi.fn(() => Promise.resolve());
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
  render(<Harness />);
  await flush();
  fireEvent.click(screen.getByRole('button', { name: 'Copy' }));
  await flush();
  expect(writeText).toHaveBeenCalledTimes(1);
  const text = String((writeText.mock.calls as unknown as string[][])[0]?.[0]);
  expect(text).toContain('received fps: 20.00');
  expect(text).toContain('stream: HQ (main), live');
  expect(screen.getByText('Copied', { selector: '[role="status"]' })).toBeTruthy();
});

test('a hidden tab is not asked for, and shows again with an asking at once', async () => {
  setStatsOpen(true);
  render(<Harness />);
  await flush();
  expect(getStreamStats).toHaveBeenCalledTimes(1);

  const hidden = vi.spyOn(document, 'hidden', 'get');
  hidden.mockReturnValue(true);
  document.dispatchEvent(new Event('visibilitychange'));
  await flush(10 * STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(1);

  hidden.mockReturnValue(false);
  document.dispatchEvent(new Event('visibilitychange'));
  await flush();
  expect(getStreamStats).toHaveBeenCalledTimes(2);
  await flush(STATS_POLL_MS);
  expect(getStreamStats).toHaveBeenCalledTimes(3);
});

/* The Audio group: the tab's sound, and the box's audio of the stream that carries it. */

function camera(codec: string, sampleRate: number, hasInput = true): CameraAudio {
  return {
    deviceId: 'gate',
    hasInput,
    streams: hasInput
      ? [
          { role: 'main', state: 'on', codec, sampleRate, channels: 1, recordable: true },
          {
            role: 'sub',
            state: 'off',
            codec: null,
            sampleRate: null,
            channels: null,
            recordable: true,
          },
        ]
      : [],
    readAt: null,
    transcodeTarget: 'opus',
    talk: null,
  };
}

function SoundHarness({ sound }: { sound: () => SoundReading | null }) {
  return (
    <ApiContext value={{ getStreamStats } as unknown as ApiClient}>
      <StatsOverlay
        deviceId="gate"
        role="main"
        recording={false}
        video={() => null}
        sound={sound}
        onClose={() => undefined}
      />
    </ApiContext>
  );
}

/** The value of the row named `label`; null when there is none. */
function rowOf(label: string): string | null {
  const term = screen.queryAllByText(label, { selector: 'dt' })[0];
  return term?.nextElementSibling?.textContent ?? null;
}

const feed = { sampleRate: null, channels: null, audioEnd: 10.5, videoEnd: 10.3, playhead: 9.5 };

test('the audio group shows passed through for a camera whose codec the browser plays', async () => {
  answers = [
    {
      ...stats(),
      audio: {
        codec: 'AAC',
        sampleRate: 16000,
        channels: 1,
        bitrateKbps: 32.4,
        framesReceived: 900,
        framesFilled: 3,
        framesDropped: 0,
        recorded: true,
        listeners: 1,
        transcodes: [],
      },
    },
  ];
  render(
    <SoundHarness
      sound={() =>
        liveSoundReading(camera('AAC', 16000), 'on', null, 'pass', {
          codec: 'mp4a.40.2',
          ...feed,
        })
      }
    />,
  );
  await flush();
  expect(screen.getByRole('heading', { name: 'Audio' })).toBeTruthy();
  expect(rowOf('Sound')).toBe('Playing');
  expect(rowOf('Delivered')).toBe('AAC 16 kHz mono, passed through');
  expect(rowOf('Sound buffer ahead')).toBe('1.0 s');
  expect(rowOf('Sound vs picture')).toBe('+200 ms');
  expect(rowOf('Sound in')).toBe('AAC 16 kHz mono, 32 kbit/s');
  expect(rowOf('Sound frames')).toBe('900 in, 3 filled with silence, 0 dropped');
  expect(rowOf('Sound recorded')).toBe('yes');
  expect(rowOf('Sound listeners')).toBe('1 passed through');
  expect(rowOf('Transcode 1')).toBeNull();
});

test('the audio group shows transcoded from g711 when the tab receives opus', async () => {
  answers = [
    {
      ...stats(),
      audio: {
        codec: 'PCMA',
        sampleRate: 8000,
        channels: 1,
        bitrateKbps: 64,
        framesReceived: 2500,
        framesFilled: 0,
        framesDropped: 0,
        recorded: false,
        listeners: 0,
        transcodes: [
          {
            target: 'opus',
            sampleRate: 48000,
            channels: 1,
            bitrateKbps: 24.2,
            listeners: 2,
            cpuSecondsPerSecond: 0.0042,
          },
        ],
      },
    },
  ];
  render(
    <SoundHarness
      sound={() =>
        liveSoundReading(camera('PCMA', 8000), 'on', null, 'opus', { codec: 'opus', ...feed })
      }
    />,
  );
  await flush();
  expect(rowOf('Delivered')).toBe('Opus 48 kHz mono, transcoded from G.711 A-law');
  expect(rowOf('Sound recorded')).toBe('no');
  expect(rowOf('Sound listeners')).toBe('0 passed through');
  expect(rowOf('Transcode 1')).toBe('Opus 48 kHz mono, 24 kbit/s, 2 listeners, CPU 0.004 s/s');
});

test("a muted speaker shows the camera's audio and muted only", async () => {
  render(
    <SoundHarness
      sound={() => liveSoundReading(camera('PCMA', 8000), 'muted', null, 'opus', null)}
    />,
  );
  await flush();
  expect(rowOf('Camera')).toBe('G.711 A-law 8 kHz mono (main)');
  expect(rowOf('Sound')).toBe('Muted');
  for (const label of ['Delivered', 'Sound buffer ahead', 'Sound vs picture', 'Silent files']) {
    expect(rowOf(label)).toBeNull();
  }
});

test('a camera without audio input has no audio group', async () => {
  render(
    <SoundHarness
      sound={() => liveSoundReading(camera('PCMA', 8000, false), 'none', null, null, null)}
    />,
  );
  await flush();
  expect(screen.queryByRole('heading', { name: 'Audio' })).toBeNull();
  expect(rowOf('Sound')).toBeNull();
  expect(rowOf('Sound in')).toBeNull();
});

test('playback shows the silent files of the run, its sound in the picture buffer', async () => {
  render(
    <SoundHarness
      sound={() =>
        recordedSoundReading(
          camera('PCMA', 8000),
          'on',
          null,
          'opus@8000/1',
          { codec: 'alaw', sampleRate: 8000, channels: 1, expired: false },
          { silent: 2, fetched: 5 },
        )
      }
    />,
  );
  await flush();
  expect(rowOf('Delivered')).toBe('Opus 48 kHz mono, transcoded from G.711 A-law');
  expect(rowOf('Sound vs picture')).toBe('one buffer with the picture');
  expect(rowOf('Silent files')).toBe('2 of 5');
});
