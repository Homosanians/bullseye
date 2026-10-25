import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { StreamStats } from '../api/types';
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
  fireEvent.keyDown(document.body, { key: 'D', shiftKey: true });
};

test('it asks the server at once and every two seconds while open, and not after it closes', async () => {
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
  fireEvent.keyDown(screen.getByLabelText('note'), { key: 'D', shiftKey: true });
  await flush();
  expect(screen.queryByTestId('stats-overlay')).toBeNull();
});

test('it shows the server and the browser figures, and what was not answered yet', async () => {
  setStatsOpen(true);
  getStreamStats.mockReturnValue(new Promise(() => undefined));
  render(<Harness tally={new NetworkTally()} />);
  await flush();
  expect(screen.getByText('Asking the server…')).toBeTruthy();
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
  expect(screen.getByText('Copied.')).toBeTruthy();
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
