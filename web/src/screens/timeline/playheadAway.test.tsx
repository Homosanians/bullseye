import { fireEvent, render, screen, waitFor } from '@testing-library/react';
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
  expect(playheadSide(10, 600, false)).toBeNull();
  expect(playheadSide(-1, 600, false)).toBe('above');
  expect(playheadSide(601, 600, false)).toBe('below');
  expect(playheadSide(-1, 600, true)).toBe('right');
  expect(playheadSide(601, 600, true)).toBe('left');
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

test('on a scale on its side the playhead lies right or left', async () => {
  const scale = scroller({ horizontal: true });
  fireEvent.wheel(scale, { deltaY: 1248 });
  const away = await screen.findByTestId('playhead-away');
  expect(away).toHaveAttribute('data-side', 'right');
  expect(away).toHaveAccessibleName(/, to the right\. Go to playhead$/);
});
