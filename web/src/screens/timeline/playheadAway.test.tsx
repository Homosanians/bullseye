import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { playheadSide, TimeScroller, type TimeScrollerProps } from '../TimeScroller';

/*
 * The playhead scrolled out of view: a pill at the edge it lies beyond, with
 * the playing time, which glides the view back to it.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  // The glide back is in one step for a viewer who asks for reduced motion.
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('prefers-reduced-motion'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(private readonly callback: () => void) {}
      observe() {
        this.callback();
      }
      unobserve() {}
      disconnect() {}
    },
  );
  for (const side of ['clientHeight', 'clientWidth']) {
    Object.defineProperty(HTMLElement.prototype, side, { configurable: true, get: () => 624 });
  }
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

function scroller(props: Partial<TimeScrollerProps> = {}) {
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" onPlayAt={vi.fn()} onLive={vi.fn()} {...props} />
    </ApiContext>,
  );
  return screen.getByRole('slider', { name: 'Time on the scale' });
}

const pill = () => screen.queryByTestId('playhead-away');

test('the side of an off-screen playhead is the edge it lies beyond', () => {
  expect(playheadSide(10, 600)).toBeNull();
  expect(playheadSide(0, 600)).toBeNull();
  expect(playheadSide(600, 600)).toBeNull();
  expect(playheadSide(-1, 600)).toBe('above');
  expect(playheadSide(601, 600)).toBe('below');
});

test('no pill while the playhead is in view', () => {
  scroller();
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
  expect(pill()).toBeNull();
});

test('scrolled into the past, the live playhead is above: its pill says so and brings it back', async () => {
  const scale = scroller();
  // Two hours into the past: now is off the top.
  fireEvent.wheel(scale, { deltaY: 1248 });
  const away = await screen.findByTestId('playhead-away');
  expect(away).toHaveAttribute('data-side', 'above');
  expect(away).toHaveAccessibleName(/^Playhead at .+, above\. Go to playhead$/);
  expect(screen.queryByTestId('playhead')).toBeNull();

  fireEvent.click(away);
  await waitFor(() => {
    expect(pill()).toBeNull();
  });
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
});

/** The pill of a scale scrolled two hours into the past, laid out at a known place. */
async function pillOnScreen() {
  fireEvent.wheel(scroller(), { deltaY: 1248 });
  const away = await screen.findByTestId('playhead-away');
  vi.spyOn(away, 'getBoundingClientRect').mockReturnValue(new DOMRect(10, 10, 80, 20));
  return away;
}

test('a finger let go on the pill brings the playhead back, though no click follows a tap after a flick', async () => {
  const away = await pillOnScreen();
  fireEvent.touchStart(away, { touches: [{ clientX: 50, clientY: 20 }] });
  // The tap is dealt with: the browser is told to make no click of it, which would land on what
  // the pill leaves behind.
  expect(fireEvent.touchEnd(away, { changedTouches: [{ clientX: 50, clientY: 20 }] })).toBe(false);
  await waitFor(() => {
    expect(pill()).toBeNull();
  });
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
});

test('a finger that slid off the pill leaves the scale where it is', async () => {
  const away = await pillOnScreen();
  fireEvent.touchStart(away, { touches: [{ clientX: 50, clientY: 20 }] });
  fireEvent.touchEnd(away, { changedTouches: [{ clientX: 50, clientY: 90 }] });
  expect(pill()).toBe(away);
});

test('a paused moment earlier than the scale shows is below, and its pill brings it into view', async () => {
  scroller({ heldAt: NOW - 3 * HOUR });
  const away = await screen.findByTestId('playhead-away');
  expect(away).toHaveAttribute('data-side', 'below');
  expect(away).toHaveAccessibleName(/, below\. Go to playhead$/);
  fireEvent.click(away);
  await waitFor(() => {
    expect(pill()).toBeNull();
  });
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
});

test('the scale always stands: a playhead scrolled off lies above, never to a side', async () => {
  const scale = scroller();
  expect(scale).toHaveAttribute('aria-orientation', 'vertical');
  fireEvent.wheel(scale, { deltaY: 1248 });
  const away = await screen.findByTestId('playhead-away');
  expect(away).toHaveAttribute('data-side', 'above');
  expect(away).toHaveAccessibleName(/, above\. Go to playhead$/);
});

test('the pill brings a live playhead back even when now ticks while the view glides to it', async () => {
  // The glide as a person sees it (no reduced motion), its frames run by hand, and the page's
  // clock that ticks now each second.
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] });
  vi.setSystemTime(NOW);
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  let frames = new Map<number, FrameRequestCallback>();
  let next = 1;
  let clock = 0;
  vi.stubGlobal('requestAnimationFrame', (work: FrameRequestCallback) => {
    frames.set(next, work);
    return next++;
  });
  vi.stubGlobal('cancelAnimationFrame', (handle: number) => {
    frames.delete(handle);
  });
  vi.spyOn(performance, 'now').mockImplementation(() => clock);
  /** Runs the frames asked for, `ms` later. */
  const frame = (ms: number) => {
    clock += ms;
    const due = frames;
    frames = new Map();
    act(() => {
      for (const work of due.values()) work(clock);
    });
  };

  const scale = scroller();
  fireEvent.wheel(scale, { deltaY: 1248 });
  for (let step = 0; step < 10; step++) frame(50);
  const away = await screen.findByTestId('playhead-away');
  expect(away).toHaveAttribute('data-side', 'above');

  fireEvent.click(away);
  frame(100);
  // Now ticks while the view is on its way to it.
  act(() => {
    vi.advanceTimersByTime(1000);
  });
  for (let step = 0; step < 10; step++) frame(50);
  expect(pill()).toBeNull();
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
});
