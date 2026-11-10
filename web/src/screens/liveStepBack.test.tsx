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
  window.localStorage.setItem('bullseye.playback.step.back', '30s');
  renderLive();
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  expect(
    within(bar).getByRole('button', { name: 'Back 30 seconds (hold or press Up for steps)' }),
  ).toHaveAttribute('title', 'Back 30 s (←)');
  cleanup();
  window.localStorage.setItem('bullseye.playback.step.back', 'frame');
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

test('a step picked from the live menu steps that far back and becomes Playback’s back step', async () => {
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
  expect(window.localStorage.getItem('bullseye.playback.step.back')).toBe('30s');
});
