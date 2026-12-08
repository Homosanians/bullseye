import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, onTestFinished, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { withoutFollow } from './withoutFollow';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer } from '../video/recordedPlayer';
import { HealthIndicator } from './HealthIndicator';
import { Live } from './Live';
import { HOVER_OPEN_MS, LONG_PRESS_MS } from './StageMenuButton';

/*
 * The control bar of the one-camera view in Playback: the step and speed menus, the
 * frame steps, the keyboard and the chip that a gap shows on the scale (N and P are the keys for it). The
 * mocked box's footage: six hours back to two hours ago, a gap of almost ten minutes, then
 * footage up to now.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;
/** Gate plays its main stream, which the mocked box makes 20 frames a second. */
const GATE_FRAME_MS = 50;
const AT = NOW - 3 * HOUR;
const GAP = NOW - 2 * HOUR + 5 * MINUTE;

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

/** One camera's Playback at `at`, or the grid's with `camera` null. */
function renderAt(at: number, camera: string | null = 'gate') {
  window.location.hash = camera === null ? `#/live?at=${at}` : `#/live/${camera}?at=${at}`;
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

async function openBar(at = AT) {
  renderAt(at);
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  // The player has been asked for the moment: its seek is the first.
  await within(screen.getByRole('figure', { name: 'Gate' })).findByText(/^Playback, /);
  return bar;
}

const hashAt = () => Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));

test('resting the pointer on a step button opens its menu above it, listing a frame to ten minutes', async () => {
  const user = userEvent.setup();
  const bar = await openBar();
  const back = within(bar).getByRole('button', {
    name: 'Back 10 seconds (hold or press Up for steps)',
  });
  expect(back).toHaveAttribute('aria-expanded', 'false');

  await user.hover(back);
  // Not at once: about 400 ms of rest.
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  const menu = await screen.findByRole('menu', { name: 'Back step' }, { timeout: 2000 });

  expect(menu).toHaveAttribute('data-side', 'above');
  expect(
    within(menu)
      .getAllByRole('menuitemradio')
      .map((item) => item.textContent),
  ).toEqual(['1 frame', '1 s', '5 s', '10 s', '30 s', '1 min', '10 min']);
  expect(within(menu).getByRole('menuitemradio', { name: '10 s' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  expect(HOVER_OPEN_MS).toBe(400);

  // The pointer leaving closes it.
  await user.unhover(back);
  await waitFor(() => {
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });
});

test('a click on a step button steps and opens no menu', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.click(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );

  expect(seek).toHaveBeenLastCalledWith(AT + 10 * SECOND);
  await new Promise((resolve) => setTimeout(resolve, HOVER_OPEN_MS + 100));
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
});

test('choosing 1 min steps by a minute at once and becomes the step of both buttons, kept for the next visit', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.hover(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  const menu = await screen.findByRole('menu', { name: 'Forward step' });
  await user.click(within(menu).getByRole('menuitemradio', { name: '1 min' }));

  expect(seek).toHaveBeenLastCalledWith(AT + MINUTE);
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  const forward = within(bar).getByRole('button', {
    name: 'Forward 1 minute (hold or press Up for steps)',
  });
  expect(forward).toHaveTextContent('+1m');
  expect(forward).toHaveAttribute('title', 'Forward 1 min (→)');
  // Back and forward share one step.
  expect(
    within(bar).getByRole('button', { name: 'Back 1 minute (hold or press Up for steps)' }),
  ).toHaveTextContent('−1m');
  expect(window.localStorage.getItem('bullseye.playback.step')).toBe('1m');

  await user.click(forward);
  expect(seek).toHaveBeenLastCalledWith(AT + 2 * MINUTE);
});

test('both buttons start with the step this browser remembered', async () => {
  window.localStorage.setItem('bullseye.playback.step', '30s');
  const bar = await openBar();

  expect(
    within(bar).getByRole('button', { name: 'Back 30 seconds (hold or press Up for steps)' }),
  ).toHaveTextContent('−30s');
  expect(
    within(bar).getByRole('button', { name: 'Forward 30 seconds (hold or press Up for steps)' }),
  ).toHaveTextContent('+30s');
});

/** A mouse: only the precise-pointer query matches, so the layout stays the wide one. */
function finePointer(fine = true) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: fine && query === '(pointer: fine)',
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

/** One wheel notch up (`deltaY` < 0) or down over `target`; false when the default was prevented. */
const notch = (target: Element, deltaY: number) => {
  // The pointer moves onto the control first: a control scrolled under a still pointer takes nothing.
  fireEvent.pointerMove(target);
  return fireEvent.wheel(target, { deltaY });
};

test('the wheel over either step button changes only the shared step, larger up, smaller down, kept at both ends', async () => {
  finePointer();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  const back = () => within(bar).getAllByRole('button', { name: /^Back / })[0] as HTMLElement;
  const forward = () => within(bar).getAllByRole('button', { name: /^Forward / })[0] as HTMLElement;

  // Up over back: 30 s, on both buttons; the page does not scroll, and nothing steps.
  expect(notch(back(), -100)).toBe(false);
  expect(back()).toHaveTextContent('−30s');
  expect(forward()).toHaveTextContent('+30s');
  expect(forward()).toHaveAttribute('title', 'Forward 30 s (→)');
  expect(window.localStorage.getItem('bullseye.playback.step')).toBe('30s');
  expect(seek).toHaveBeenCalledTimes(1);

  // Down over forward, three notches: 10 s, 5 s, 1 s.
  for (let i = 0; i < 3; i += 1) notch(forward(), 100);
  expect(back()).toHaveTextContent('−1s');
  // Down to a frame, and no further.
  notch(forward(), 100);
  notch(forward(), 100);
  expect(forward()).toHaveTextContent('+1f');
  // Up to ten minutes, and no further.
  for (let i = 0; i < 9; i += 1) notch(back(), -100);
  expect(back()).toHaveTextContent('−10m');
  expect(forward()).toHaveTextContent('+10m');
  // The step is said once the wheel rests, not at each notch.
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('Gate: step 10 minutes.');
  });
});

test('the wheel over the speed goes to the next speed up and the one before down, kept at both ends', async () => {
  finePointer();
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const bar = await openBar();
  const speed = () => within(bar).getByRole('button', { name: /^Playback speed, / });

  expect(notch(speed(), -100)).toBe(false);
  expect(speed()).toHaveTextContent('2×');
  expect(setRate).toHaveBeenLastCalledWith(2);
  notch(speed(), 100);
  notch(speed(), 100);
  notch(speed(), 100);
  expect(speed()).toHaveTextContent('0.25×');
  notch(speed(), 100);
  expect(speed()).toHaveTextContent('0.25×');
  for (let i = 0; i < 12; i += 1) notch(speed(), -100);
  expect(speed()).toHaveTextContent('128×');
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('Gate: speed 128×.');
  });
});

test('a trackpad’s small deltas add up to one notch before the speed moves', async () => {
  finePointer();
  const bar = await openBar();
  const speed = () => within(bar).getByRole('button', { name: /^Playback speed, / });

  notch(speed(), -30);
  notch(speed(), -30);
  notch(speed(), -30);
  expect(speed()).toHaveTextContent('1×');
  notch(speed(), -30);
  expect(speed()).toHaveTextContent('2×');
  // A wheel that reports lines: three lines are one notch.
  fireEvent.wheel(speed(), { deltaY: -3, deltaMode: 1 });
  expect(speed()).toHaveTextContent('4×');
});

test('without a mouse the wheel changes nothing and the page scrolls as before', async () => {
  finePointer(false);
  const bar = await openBar();
  const speed = within(bar).getByRole('button', { name: /^Playback speed, / });
  const back = within(bar).getAllByRole('button', { name: /^Back / })[0] as HTMLElement;

  expect(notch(speed, -100)).toBe(true);
  expect(notch(back, -100)).toBe(true);
  expect(speed).toHaveTextContent('1×');
  expect(back).toHaveTextContent('−10s');
});

test('the step menu works from the keyboard: Up opens it on the chosen step, arrows move, Enter picks, Escape closes and stays in the view', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  const back = within(bar).getByRole('button', {
    name: 'Back 10 seconds (hold or press Up for steps)',
  });
  act(() => {
    back.focus();
  });

  await user.keyboard('{ArrowUp}');
  const menu = await screen.findByRole('menu', { name: 'Back step' });
  await waitFor(() => {
    expect(within(menu).getByRole('menuitemradio', { name: '10 s' })).toHaveFocus();
  });
  // The arrows work the menu, not the picture: nothing stepped.
  await user.keyboard('{ArrowDown}{ArrowDown}');
  expect(within(menu).getByRole('menuitemradio', { name: '1 min' })).toHaveFocus();
  expect(seek).toHaveBeenCalledTimes(1);

  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(back).toHaveFocus();
  // Escape closed the menu only; the view is still open.
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);

  await user.keyboard('{Alt>}{ArrowDown}{/Alt}{ArrowUp}{Enter}');
  expect(seek).toHaveBeenLastCalledWith(AT - 5 * SECOND);
  expect(
    within(bar).getByRole('button', { name: 'Back 5 seconds (hold or press Up for steps)' }),
  ).toHaveFocus();
});

test('Escape closes a menu the pointer opened, and does not leave the view', async () => {
  const user = userEvent.setup();
  const bar = await openBar();
  await user.hover(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await screen.findByRole('menu', { name: 'Forward step' }, { timeout: 2000 });

  await user.keyboard('{Escape}');

  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);
});

test('a finger held on a step button opens its menu, and lifting it presses nothing', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  const back = within(bar).getByRole('button', {
    name: 'Back 10 seconds (hold or press Up for steps)',
  });

  act(() => {
    back.dispatchEvent(
      new PointerEvent('pointerdown', { bubbles: true, pointerType: 'touch', isPrimary: true }),
    );
  });
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  await screen.findByRole('menu', { name: 'Back step' }, { timeout: LONG_PRESS_MS + 1500 });
  act(() => {
    back.dispatchEvent(
      new PointerEvent('pointerup', { bubbles: true, pointerType: 'touch', isPrimary: true }),
    );
    back.click();
  });

  expect(seek).toHaveBeenCalledTimes(1);
  expect(screen.getByRole('menu', { name: 'Back step' })).toBeInTheDocument();
});

test('the speed button opens a menu from 0.25× to 128× with the current speed checked, and resting on it does not change it', async () => {
  const user = userEvent.setup();
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const bar = await openBar();
  setRate.mockClear();

  await user.hover(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  );
  const menu = await screen.findByRole('menu', { name: 'Playback speed' });
  expect(
    within(menu)
      .getAllByRole('menuitemradio')
      .map((item) => item.textContent),
  ).toEqual(['0.25×', '0.5×', '1×', '2×', '4×', '8×', '16×', '32×', '64×', '128×']);
  expect(within(menu).getByRole('menuitemradio', { name: '1×' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  expect(setRate).not.toHaveBeenCalled();
  expect(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  ).toBeInTheDocument();

  await user.unhover(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  );
  await waitFor(() => {
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });
  expect(setRate).not.toHaveBeenCalled();
});

test('16× sets the playback rate of the recording to 16, and the speed is said', async () => {
  const user = userEvent.setup();
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const bar = await openBar();

  await user.hover(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  );
  await user.click(await screen.findByRole('menuitemradio', { name: '16×' }));

  expect(setRate).toHaveBeenLastCalledWith(16);
  expect(screen.getByLabelText('Recording of Gate')).toHaveProperty('playbackRate', 16);
  const speed = within(bar).getByRole('button', {
    name: 'Playback speed, 16× (hold or press Up for speeds)',
  });
  expect(speed).toHaveTextContent('16×');
  await waitFor(() => {
    expect(screen.getByRole('status')).toHaveTextContent('Gate: speed 16×.');
  });
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();

  await user.hover(speed);
  await user.click(await screen.findByRole('menuitemradio', { name: '0.25×' }));
  expect(setRate).toHaveBeenLastCalledWith(0.25);
});

test('Space plays and pauses the recording', async () => {
  const user = userEvent.setup();
  await openBar();
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const resume = vi.spyOn(RecordedPlayer.prototype, 'resume');

  await user.keyboard(' ');
  expect(pause).toHaveBeenCalledTimes(1);
  await user.keyboard(' ');
  expect(resume).toHaveBeenCalledTimes(1);
});

test('the arrows step by the buttons’ step, Shift and the arrows by a minute', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.localStorage.setItem('bullseye.playback.step', '30s');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.keyboard('{ArrowRight}');
  expect(seek).toHaveBeenLastCalledWith(AT + 30 * SECOND);
  await user.keyboard('{ArrowLeft}');
  expect(seek).toHaveBeenLastCalledWith(AT);
  await user.keyboard('{Shift>}{ArrowRight}{/Shift}');
  expect(seek).toHaveBeenLastCalledWith(AT + 60 * SECOND);
  await user.keyboard('{Shift>}{ArrowLeft}{/Shift}');
  expect(seek).toHaveBeenLastCalledWith(AT);
});

test('comma and full stop pause and step one frame, the length of a frame of the stream', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.keyboard('.');
  expect(pause).toHaveBeenCalledTimes(1);
  expect(seek).toHaveBeenLastCalledWith(AT + GATE_FRAME_MS);
  await user.keyboard('.');
  expect(seek).toHaveBeenLastCalledWith(AT + 2 * GATE_FRAME_MS);
  await user.keyboard(',');
  expect(seek).toHaveBeenLastCalledWith(AT + GATE_FRAME_MS);
  await waitFor(() => {
    expect(hashAt()).toBe(AT + GATE_FRAME_MS);
  });
});

test('a frame step button is a step that pauses first: choosing 1 frame from the menu', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.hover(
    within(bar).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  );
  await user.click(await screen.findByRole('menuitemradio', { name: '1 frame' }));

  expect(pause).toHaveBeenCalledTimes(1);
  expect(seek).toHaveBeenLastCalledWith(AT - GATE_FRAME_MS);
  const back = within(bar).getByRole('button', {
    name: 'Back 1 frame (hold or press Up for steps)',
  });
  expect(back).toHaveTextContent('−1f');
});

test('the brackets go slower and faster along the speeds', async () => {
  const user = userEvent.setup();
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const bar = await openBar();
  setRate.mockClear();

  await user.keyboard(']]');
  expect(setRate).toHaveBeenLastCalledWith(4);
  // user-event reads a bracket as the start of a key name.
  for (let press = 0; press < 3; press++) fireEvent.keyDown(document.body, { key: '[' });
  expect(setRate).toHaveBeenLastCalledWith(0.5);
  expect(
    within(bar).getByRole('button', { name: 'Playback speed, 0.5× (hold or press Up for speeds)' }),
  ).toBeInTheDocument();
});

test('the keys leave the scroller’s slider, an open menu, and keys with a modifier alone', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  // The slider has the focus: its own arrows (up and down), and the view's keys stay quiet.
  act(() => {
    screen.getByRole('slider', { name: 'Time on the scale' }).focus();
  });
  await user.keyboard('{ArrowRight}{ArrowLeft}');
  // One seek for each arrow, by the scroller’s own step: the bar’s step did not add its own.
  expect(seek).toHaveBeenCalledTimes(3);
  expect(seek).not.toHaveBeenCalledWith(AT + 10 * SECOND);
  await user.keyboard('.,');
  expect(pause).not.toHaveBeenCalled();
  expect(seek).toHaveBeenCalledTimes(3);

  // A menu opened from the keyboard: the keys are the menu’s.
  act(() => {
    within(bar)
      .getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' })
      .focus();
  });
  await user.keyboard('{ArrowUp}');
  await screen.findByRole('menu', { name: 'Playback speed' });
  await user.keyboard('{ArrowRight}.');
  expect(pause).not.toHaveBeenCalled();
  expect(seek).toHaveBeenCalledTimes(3);
  await user.keyboard('{Escape}');

  // Control or Alt with a key is the browser’s.
  await user.keyboard('{Control>}{ArrowRight}{/Control}{Alt>}{ArrowLeft}{/Alt}');
  expect(seek).toHaveBeenCalledTimes(3);
});

test('the shortcuts popover from the question mark lists the keys, closes with Escape and has a tooltip on each control', async () => {
  const user = userEvent.setup();
  const bar = await openBar();

  await user.click(within(bar).getByRole('button', { name: 'Keyboard shortcuts' }));

  // Found once Floating UI has placed it: it is not shown before.
  const help = await screen.findByRole('dialog', { name: 'Keyboard shortcuts' });
  for (const text of [
    'Play or pause',
    'Step back or forward by the button’s step',
    'Step back or forward 1 min',
    'One frame back or forward',
    'Slower or faster',
    'Next or previous recording',
    'Back to live',
  ]) {
    expect(within(help).getByText(text)).toBeInTheDocument();
  }
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog', { name: 'Keyboard shortcuts' })).not.toBeInTheDocument();
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);

  expect(
    within(bar).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  ).toHaveAttribute('title', 'Back 10 s (←)');
  expect(within(bar).getByRole('button', { name: 'Pause' })).toHaveAttribute(
    'title',
    'Pause (Space)',
  );
});

test('L goes back to live, as the button does', async () => {
  const user = userEvent.setup();
  await openBar();

  await user.keyboard('l');

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate');
  });
  expect(screen.getByRole('figure', { name: 'Gate' })).toHaveAttribute('data-mode', 'live');
});

// ---------- Next and previous recording ----------

test('inside footage there is no chip, and N still goes to the next recording', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  // Time for the coverage and the box’s answer.
  await new Promise((resolve) => setTimeout(resolve, 300));

  expect(screen.queryByTestId('gap-chip')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^(Next|Previous) recording/ })).toBeNull();
  await user.keyboard('n');

  // 110 minutes and 20 seconds back from now.
  expect(seek).toHaveBeenLastCalledWith(NOW - 110 * MINUTE - 20 * SECOND);
});

test('in a gap a chip on the scale says the next footage starts at nine forty, and plays it', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar(GAP);
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  const chip = await screen.findByRole('button', { name: 'No footage, next 10:09 AM' });
  expect(chip).toBeVisible();
  expect(screen.getByRole('slider', { name: 'Time on the scale' }).contains(chip)).toBe(false);
  // No bigger buttons in a row for the same jump.
  expect(screen.queryByRole('button', { name: /^(Next|Previous) recording/ })).toBeNull();

  await user.click(chip);
  expect(seek).toHaveBeenLastCalledWith(NOW - 110 * MINUTE - 20 * SECOND);
});

test('near now nothing is later and the moment is under footage: no chip, and back to live is the LIVE pill', async () => {
  await openBar(NOW - 5 * MINUTE);

  const scroller = screen.getByRole('region', { name: 'Time' });
  expect(within(scroller).getByRole('button', { name: 'Back to live' })).toHaveTextContent('LIVE');
  // The coverage is in; give the chip the moment it would need.
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(screen.queryByTestId('gap-chip')).not.toBeInTheDocument();
});

test('N goes to the next recording and P to the previous one in a gap', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar(GAP);
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  await screen.findByTestId('gap-chip');

  await user.keyboard('n');
  expect(seek).toHaveBeenLastCalledWith(NOW - 110 * MINUTE - 20 * SECOND);

  await waitFor(() => {
    expect(hashAt()).toBe(NOW - 110 * MINUTE - 20 * SECOND);
  });
});

test('P in a gap goes to the end of the footage before it', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar(GAP);
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  await screen.findByTestId('gap-chip');

  await user.keyboard('p');

  // The last ten seconds of the footage before the gap, so that it plays a while.
  expect(seek).toHaveBeenLastCalledWith(NOW - 2 * HOUR - 10 * SECOND);
});

test('P does nothing inside footage, where there is no previous recording', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  await new Promise((resolve) => setTimeout(resolve, 300));

  await user.keyboard('p');

  expect(seek).toHaveBeenCalledTimes(1);
});

test('a jump from the chip while paused plays on from the other recording', async () => {
  const user = userEvent.setup();
  const resume = vi.spyOn(RecordedPlayer.prototype, 'resume');
  await openBar(GAP);
  await user.keyboard(' ');
  await user.click(await screen.findByTestId('gap-chip'));

  expect(resume).toHaveBeenCalledTimes(1);
});

test('the ongoing recording is not offered as the next one, wherever the coverage is cut', async () => {
  await openBar(NOW - 30 * MINUTE);
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  // Time for the coverage and the box’s answer.
  await new Promise((resolve) => setTimeout(resolve, 500));

  expect(screen.queryByTestId('gap-chip')).not.toBeInTheDocument();
});
test('Space after a click on a bar button plays or pauses, it does not press that button again', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const resume = vi.spyOn(RecordedPlayer.prototype, 'resume');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.click(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  expect(seek).toHaveBeenCalledTimes(2);
  await user.keyboard(' ');
  expect(pause).toHaveBeenCalledTimes(1);
  expect(seek).toHaveBeenCalledTimes(2);

  // The same after a pick from the speed menu.
  await user.hover(
    within(bar).getByRole('button', { name: 'Playback speed, 1× (hold or press Up for speeds)' }),
  );
  await user.click(await screen.findByRole('menuitemradio', { name: '2×' }));
  await user.keyboard(' ');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  // The first Space paused, this one resumed.
  expect(resume).toHaveBeenCalledTimes(1);
  expect(seek).toHaveBeenCalledTimes(2);
});

test('a button reached with Tab keeps Space as its own press', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const bar = await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  act(() => {
    within(bar)
      .getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' })
      .focus();
  });

  await user.keyboard(' ');

  expect(seek).toHaveBeenCalledTimes(2);
  expect(pause).not.toHaveBeenCalled();
});

test('with the picture focused and not zoomed, the arrows step (zoomed they pan: see the e2e)', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  act(() => {
    screen.getByRole('group', { name: /^Picture of Gate/ }).focus();
  });

  await user.keyboard('{ArrowRight}');

  expect(seek).toHaveBeenLastCalledWith(AT + 10 * SECOND);
});

test('Escape in the Zoom popover and in the health popover closes only that popover', async () => {
  const user = userEvent.setup();
  const bar = await openBar();

  await user.click(within(bar).getByRole('button', { name: 'Zoom' }));
  expect(screen.getByRole('region', { name: 'Zoom' })).toBeInTheDocument();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('region', { name: 'Zoom' })).not.toBeInTheDocument();
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);

  await user.click(await screen.findByRole('button', { name: /^System health/ }));
  expect(screen.getByRole('region', { name: 'System health' })).toBeInTheDocument();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('region', { name: 'System health' })).not.toBeInTheDocument();
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);
});

test('behind a modal dialog the keys of the view do nothing', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openBar();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  const modal = document.createElement('div');
  modal.setAttribute('aria-modal', 'true');
  document.body.append(modal);

  await user.keyboard('{ArrowRight}.');
  expect(seek).toHaveBeenCalledTimes(1);
  modal.remove();
  await user.keyboard('{ArrowRight}');
  expect(seek).toHaveBeenCalledTimes(2);
});

test('a menu the pointer opened by resting does not stop Space', async () => {
  const user = userEvent.setup();
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const bar = await openBar();
  await user.hover(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await screen.findByRole('menu', { name: 'Forward step' }, { timeout: 2000 });

  await user.keyboard(' ');

  expect(pause).toHaveBeenCalledTimes(1);
});

const speedName = (speed: string) => `Playback speed, ${speed} (hold or press Up for speeds)`;

test('the step and speed buttons have no chevron beside them, and name their menu', async () => {
  const bar = await openBar();

  expect(within(bar).queryByRole('button', { name: /options/ })).not.toBeInTheDocument();
  for (const name of [
    'Back 10 seconds (hold or press Up for steps)',
    'Forward 10 seconds (hold or press Up for steps)',
    speedName('1×'),
  ]) {
    expect(within(bar).getByRole('button', { name })).toHaveAttribute('aria-haspopup', 'menu');
  }
});

test('a click on the speed toggles between 1× and the last other speed, which is kept for the next visit', async () => {
  const user = userEvent.setup();
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const first = await openBar();
  setRate.mockClear();

  // Nothing remembered yet: 2×.
  await user.click(within(first).getByRole('button', { name: speedName('1×') }));
  expect(setRate).toHaveBeenLastCalledWith(2);
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  await user.click(within(first).getByRole('button', { name: speedName('2×') }));
  expect(setRate).toHaveBeenLastCalledWith(1);

  // A pick from the menu is the one remembered. (A pointer that pressed the button opens no
  // menu until it has left.)
  await user.unhover(within(first).getByRole('button', { name: speedName('1×') }));
  await user.hover(within(first).getByRole('button', { name: speedName('1×') }));
  await user.click(await screen.findByRole('menuitemradio', { name: '8×' }));
  expect(window.localStorage.getItem('bullseye.playback.speed')).toBe('8');
  await user.click(within(first).getByRole('button', { name: speedName('8×') }));
  expect(setRate).toHaveBeenLastCalledWith(1);

  cleanup();
  const bar = await openBar();
  setRate.mockClear();
  await user.click(within(bar).getByRole('button', { name: speedName('1×') }));
  expect(setRate).toHaveBeenLastCalledWith(8);
});

test('the speed menu opens by Up and by a long press, and a step is kept across a remount', async () => {
  const user = userEvent.setup();
  const bar = await openBar();
  const speed = within(bar).getByRole('button', { name: speedName('1×') });

  act(() => {
    speed.focus();
  });
  await user.keyboard('{ArrowUp}');
  await screen.findByRole('menu', { name: 'Playback speed' });
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).not.toBeInTheDocument();

  act(() => {
    speed.dispatchEvent(
      new PointerEvent('pointerdown', { bubbles: true, pointerType: 'touch', isPrimary: true }),
    );
  });
  await screen.findByRole('menu', { name: 'Playback speed' }, { timeout: LONG_PRESS_MS + 1500 });
  act(() => {
    speed.dispatchEvent(
      new PointerEvent('pointerup', { bubbles: true, pointerType: 'touch', isPrimary: true }),
    );
    speed.click();
  });
  // The click that ends a long press is not a press: the speed is still 1×.
  expect(within(bar).getByRole('button', { name: speedName('1×') })).toBeInTheDocument();
  await user.keyboard('{Escape}');

  await user.hover(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await user.click(await screen.findByRole('menuitemradio', { name: '30 s' }));
  cleanup();
  const again = await openBar();
  expect(
    within(again).getByRole('button', { name: 'Forward 30 seconds (hold or press Up for steps)' }),
  ).toHaveTextContent('+30s');
});

test('a finger that slides away while held opens no menu', async () => {
  const bar = await openBar();
  const back = within(bar).getByRole('button', {
    name: 'Back 10 seconds (hold or press Up for steps)',
  });
  const touch = { bubbles: true, pointerType: 'touch', isPrimary: true };

  act(() => {
    back.dispatchEvent(new PointerEvent('pointerdown', { ...touch, clientX: 100, clientY: 10 }));
    back.dispatchEvent(new PointerEvent('pointermove', { ...touch, clientX: 100, clientY: 40 }));
  });
  await new Promise((resolve) => setTimeout(resolve, LONG_PRESS_MS + 200));

  expect(screen.queryByRole('menu')).not.toBeInTheDocument();
});

/** A phone held upright: `PHONE_UPRIGHT_QUERY` matches, and so does every narrower query. */
function phoneUpright() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

/** The slots of one camera's phone row, in order, each with whether it is seen. */
function slotsOf(bar: HTMLElement) {
  const row = bar.querySelector(':scope > [data-row]');
  return Array.from(row?.querySelectorAll<HTMLElement>(':scope > [data-slot]') ?? []).map(
    (slot) => ({ slot: slot.dataset.slot, seen: getComputedStyle(slot).visibility !== 'hidden' }),
  );
}

/** The names of the rows of the "⋯" sheet of one camera's phone row, opened from `bar`. */
async function moreRows(bar: HTMLElement, name = 'Gate') {
  await act(async () => {
    await Promise.resolve();
  });
  fireEvent.click(within(bar).getByRole('button', { name: 'More controls' }));
  const sheet = screen.getByRole('dialog', { name });
  return within(sheet)
    .getAllByRole('menuitem')
    .map((row) => row.textContent);
}

/** The rows of "⋯" but the event filter's (with the scroller's filter) and camera settings (an admin's). */
const commonRows = (rows: readonly (string | null)[]) =>
  rows.filter((row) => row !== 'Events on the timeline' && row !== 'Camera settings');

test('on a phone in Playback the row is back a step, play/pause, forward a step, the speed and More after the speaker, every one seen', async () => {
  phoneUpright();
  const bar = await openBar();
  expect(bar).not.toHaveAttribute('data-scroll');
  const row = bar.querySelector<HTMLElement>(':scope > [data-row]');
  if (row === null) throw new Error('no row');
  expect(slotsOf(bar).filter((each) => each.slot !== 'speaker')).toEqual([
    { slot: 'back', seen: true },
    { slot: 'play', seen: true },
    { slot: 'forward', seen: true },
    { slot: 'speed', seen: true },
    { slot: 'more', seen: true },
  ]);
  // No slot is kept empty: every one holds a control to reach.
  for (const slot of Array.from(row.querySelectorAll<HTMLElement>(':scope > [data-slot]'))) {
    expect(slot).not.toHaveAttribute('aria-hidden');
    expect(slot.querySelector('button')).not.toBeNull();
  }
  expect(
    within(row).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  ).toHaveTextContent('−10s');
  expect(within(row).getByRole('button', { name: /^(Play|Pause)$/ })).toBeInTheDocument();
  expect(
    within(row).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  ).toHaveTextContent('+10s');
  expect(within(row).getByRole('button', { name: /^Playback speed, / })).toBeInTheDocument();
  // Nothing of the bar is laid over the time scroller.
  expect(screen.queryByRole('group', { name: 'Playback controls' })).toBeNull();
});

test('on a phone in Playback a camera that moves and takes a voice has no talk, PTZ or LQ/HQ in the row', async () => {
  phoneUpright();
  renderAt(AT, 'yard');
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  await waitFor(() => {
    expect(slotsOf(bar).filter((each) => each.slot !== 'speaker')).toEqual([
      { slot: 'back', seen: true },
      { slot: 'play', seen: true },
      { slot: 'forward', seen: true },
      { slot: 'speed', seen: true },
      { slot: 'more', seen: true },
    ]);
  });
  expect(within(bar).queryByRole('button', { name: /^PTZ/ })).toBeNull();
  expect(within(bar).queryByRole('button', { name: 'Hold to talk' })).toBeNull();
  expect(within(bar).queryByRole('button', { name: /^Picture quality/ })).toBeNull();
});

test('on a phone in Playback "⋯" lists Quality, Clip, Add to case, Full screen, Debug and Help, in that order, and no PTZ for a camera that does not move', async () => {
  phoneUpright();
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  onTestFinished(() => {
    Reflect.deleteProperty(document, 'fullscreenEnabled');
  });
  const bar = await openBar();
  expect(commonRows(await moreRows(bar))).toEqual([
    'Quality',
    'Clip',
    'Add to case',
    'Full screen',
    'Debug',
    'Help',
  ]);
});

test('on a phone in Playback the Quality row of "⋯" opens the Quality sheet', async () => {
  phoneUpright();
  const bar = await openBar();
  expect(within(bar).queryByRole('radiogroup', { name: 'Picture quality' })).toBeNull();
  await moreRows(bar);
  fireEvent.click(screen.getByRole('menuitem', { name: 'Quality' }));
  const sheet = await screen.findByRole('dialog', { name: 'Quality' });
  expect(within(sheet).getAllByRole('menuitemradio')).toHaveLength(2);
});

test('on a phone in Playback "⋯" of a camera that moves has PTZ after Quality, and it goes back to live with the PTZ controls shown', async () => {
  phoneUpright();
  renderAt(AT, 'yard');
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  // PTZ is offered once the camera's capabilities are read: the sheet is opened until it shows.
  await waitFor(async () => {
    const rows = await moreRows(bar, 'Yard');
    if (!rows.includes('PTZ')) {
      fireEvent.click(
        within(screen.getByRole('dialog', { name: 'Yard' })).getByRole('button', { name: 'Close' }),
      );
    }
    expect(commonRows(rows).slice(0, 2)).toEqual(['Quality', 'PTZ']);
  });
  fireEvent.click(screen.getByRole('menuitem', { name: 'PTZ' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  const ptz = await screen.findByRole('button', { name: 'PTZ' }, { timeout: 3000 });
  expect(ptz).toHaveAttribute('aria-pressed', 'true');
});

test('on a phone, live, the row is the speaker, Hold to talk, PTZ, LQ/HQ and More, with no steps and no play/pause', async () => {
  phoneUpright();
  window.location.hash = '#/live/yard';
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext
      value={createApiClient({ fetch: withoutFollow(createMockControlPlane(NOW).fetch) })}
    >
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  await waitFor(() => {
    expect(slotsOf(bar).map((each) => each.slot)).toEqual([
      'speaker',
      'talk',
      'ptz',
      'quality',
      'more',
    ]);
  });
  for (const name of [/^Back /, /^Forward /, /^Playback speed/, /^Play$/, /^Pause$/]) {
    expect(screen.queryByRole('button', { name })).toBeNull();
  }
});

test('grid bar on a phone keeps More controls', async () => {
  phoneUpright();
  renderAt(AT, null);
  const grid = await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  expect(within(grid).getByRole('button', { name: 'More controls' })).toBeInTheDocument();
  expect(grid).not.toHaveAttribute('data-scroll');
});

test('off a phone the steps, play/pause and the speed stay in the bar', async () => {
  const bar = await openBar();
  expect(within(bar).getByRole('button', { name: /^Back / })).toBeInTheDocument();
  expect(within(bar).getByRole('button', { name: /^Forward / })).toBeInTheDocument();
  expect(within(bar).getByRole('button', { name: /^Playback speed/ })).toBeInTheDocument();
});
