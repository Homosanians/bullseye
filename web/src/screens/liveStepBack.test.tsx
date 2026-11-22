import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { withoutFollow } from './withoutFollow';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { HealthIndicator } from './HealthIndicator';
import { Live } from './Live';

/*
 * The step back of the one-camera view's live bar: Playback's step button, its menu
 * and memory, and the left arrow, each a seek into Playback that far back.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const SECOND = 1000;
const MINUTE = 60 * SECOND;

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

/** The box has no files to play: the player is left waiting, as in the other Playback tests. */
const pending = () => new Promise<ArrayBuffer>(() => undefined);

function renderLive() {
  window.location.hash = '#/live/gate';
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  return render(
    <ApiContext value={createApiClient({ fetch: withoutFollow(box.fetch) })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <HealthIndicator />
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const hashAt = () => Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));

/** The pointer moves onto 	arget, then the wheel turns there; false when the default was prevented. */
function wheelOver(target: Element, init: WheelEventInit): boolean {
  fireEvent.pointerMove(target);
  return fireEvent.wheel(target, init);
}

test('the live bar steps back into Playback by the step: 10 s at first', async () => {
  renderLive();
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await userEvent.click(
    within(bar).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  );
  await waitFor(() => {
    expect(hashAt()).toBe(NOW - 10 * SECOND);
  });
});

test('the live step remembers Playback’s step, and a frame step is 10 s live', async () => {
  window.localStorage.setItem('bullseye.playback.step', '30s');
  renderLive();
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  expect(
    within(bar).getByRole('button', { name: 'Back 30 seconds (hold or press Up for steps)' }),
  ).toHaveAttribute('title', 'Back 30 s (←)');
  cleanup();
  window.localStorage.setItem('bullseye.playback.step', 'frame');
  renderLive();
  const again = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  expect(
    within(again).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  ).toBeInTheDocument();
});

test('the left arrow steps back into Playback by the step', async () => {
  renderLive();
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  fireEvent.keyDown(document.body, { key: 'ArrowLeft' });
  await waitFor(() => {
    expect(hashAt()).toBe(NOW - 10 * SECOND);
  });
});

test('Shift and the left arrow go a minute back from live', async () => {
  renderLive();
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  fireEvent.keyDown(document.body, { key: 'ArrowLeft', shiftKey: true });
  await waitFor(() => {
    expect(hashAt()).toBe(NOW - MINUTE);
  });
});

test('a step picked from the live menu steps that far back and becomes Playback’s step', async () => {
  const user = userEvent.setup();
  renderLive();
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  const back = within(bar).getByRole('button', {
    name: 'Back 10 seconds (hold or press Up for steps)',
  });
  act(() => {
    back.focus();
  });
  await user.keyboard('{ArrowUp}');
  const menu = await screen.findByRole('menu', { name: 'Back step' });
  // Live offers no frame step: 1 s is the first.
  expect(within(menu).queryByRole('menuitemradio', { name: '1 frame' })).not.toBeInTheDocument();
  expect(within(menu).getAllByRole('menuitemradio')[0]).toHaveAccessibleName('1 s');
  await waitFor(() => {
    expect(within(menu).getByRole('menuitemradio', { name: '10 s' })).toHaveFocus();
  });
  await user.keyboard('{ArrowDown}{Enter}');
  await waitFor(() => {
    expect(hashAt()).toBe(NOW - 30 * SECOND);
  });
  expect(window.localStorage.getItem('bullseye.playback.step')).toBe('30s');
});

test('the wheel over the live step changes the step only, from 1 s to 10 min, and steps nothing', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(pointer: fine)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  renderLive();
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  const back = () => within(bar).getByRole('button', { name: /^Back / });

  expect(wheelOver(back(), { deltaY: -100 })).toBe(false);
  expect(back()).toHaveTextContent('−30s');
  expect(window.localStorage.getItem('bullseye.playback.step')).toBe('30s');
  expect(window.location.hash).toBe('#/live/gate');
  // Live has no frame step: down stops at 1 s.
  for (let i = 0; i < 6; i += 1) wheelOver(back(), { deltaY: 100 });
  expect(back()).toHaveTextContent('−1s');
  for (let i = 0; i < 9; i += 1) wheelOver(back(), { deltaY: -100 });
  expect(back()).toHaveTextContent('−10m');
});
