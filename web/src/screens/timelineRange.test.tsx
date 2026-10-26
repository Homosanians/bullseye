import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { fromLocalInput } from './cases/caseText';
import { Live } from './Live';
import { withoutFollow } from './withoutFollow';

/*
 * The clip range of the one-camera view in Playback: the Clip button (or "Add to case", or I and
 * O) puts a span with two handles on the time scale; the handles and the span are dragged, nudged
 * with the arrows, stop at the clip's limits, and the span's holes are hatched; the commit bar
 * adds the clip to a case through the dialog with the range filled in, or cancels and puts the
 * scale back. The mocked box's footage: six hours back to two hours ago, a gap of almost ten
 * minutes, then footage up to now. jsdom has no layout: the scale is 600 px with 12 px of room
 * either end, and its box is at 0, 0.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;
const AT = NOW - 3 * HOUR;
/** The scale's length along when it cannot be measured, and its room at either end. */
const LENGTH = 600;
const INSET = 12;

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

const pending = () => new Promise<ArrayBuffer>(() => undefined);

async function openAt(at = AT) {
  window.location.hash = `#/live/gate?at=${String(at)}`;
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  render(
    <ApiContext value={createApiClient({ fetch: withoutFollow(box.fetch) })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await within(screen.getByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);
  return bar;
}

const scale = () => screen.getByRole('slider', { name: 'Time on the scale' });
const startHandle = () => screen.getByRole('slider', { name: 'Start of the clip' });
const endHandle = () => screen.getByRole('slider', { name: 'End of the clip' });
const valueOf = (element: HTMLElement) => Number(element.getAttribute('aria-valuenow'));
const spanOfScale = () => Number(scale().getAttribute('data-span'));
const clipBar = () => screen.queryByRole('group', { name: 'Clip' });

/** Where a moment is on the scale, from the top of its box (no layout: the box is at 0). */
function yOf(timeMs: number): number {
  const top = Number(scale().getAttribute('data-top'));
  return ((top - timeMs) / spanOfScale()) * LENGTH + INSET;
}

/** Drags an element of the layer from `fromY` by `by` pixels down the scale (into the past). */
function drag(element: HTMLElement, fromY: number, by: number) {
  fireEvent.pointerDown(element, {
    pointerId: 7,
    pointerType: 'mouse',
    button: 0,
    clientX: 50,
    clientY: fromY,
  });
  fireEvent.pointerMove(element, {
    pointerId: 7,
    pointerType: 'mouse',
    clientX: 50,
    clientY: fromY + by / 2,
  });
  fireEvent.pointerMove(element, {
    pointerId: 7,
    pointerType: 'mouse',
    clientX: 50,
    clientY: fromY + by,
  });
  fireEvent.pointerUp(element, {
    pointerId: 7,
    pointerType: 'mouse',
    clientX: 50,
    clientY: fromY + by,
  });
}

test('the Clip button puts a minute around the playhead on the scale, zoomed in, and Cancel puts it back', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  const spanBefore = spanOfScale();
  const topBefore = Number(scale().getAttribute('data-top'));
  expect(clipBar()).toBeNull();

  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  expect(clipBar()).not.toBeNull();
  expect(within(bar).getByRole('button', { name: 'Clip' })).toHaveAttribute('aria-pressed', 'true');
  expect(valueOf(startHandle())).toBe(AT - 30 * SECOND);
  expect(valueOf(endHandle())).toBe(AT + 30 * SECOND);
  expect(within(clipBar() as HTMLElement).getByTestId('clip-length')).toHaveTextContent('1 min');
  // Zoomed in to the five minutes, the span in the middle.
  expect(spanOfScale()).toBe(5 * MINUTE);
  expect(Number(scale().getAttribute('data-top'))).toBe(AT + 150 * SECOND);

  await user.click(within(clipBar() as HTMLElement).getByRole('button', { name: 'Cancel' }));
  expect(clipBar()).toBeNull();
  expect(screen.queryByTestId('clip-range')).toBeNull();
  expect(spanOfScale()).toBe(spanBefore);
  expect(Math.abs(Number(scale().getAttribute('data-top')) - topBefore)).toBeLessThan(SECOND);
});

test('"Add to case" begins a clip too, and Escape cancels it without leaving the view', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Add to case' }));
  expect(clipBar()).not.toBeNull();
  // Not the dialog yet: the range is chosen on the scale first.
  expect(screen.queryByRole('dialog', { name: 'Add to case' })).toBeNull();
  await user.keyboard('{Escape}');
  expect(clipBar()).toBeNull();
  expect(screen.getByRole('toolbar', { name: 'Controls of Gate' })).toBeInTheDocument();
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=/);
});

test('a handle dragged moves its end, in whole seconds, and stops a second from the other end', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  const end = endHandle();
  const start = valueOf(startHandle());
  // Five minutes over 600 px: 60 px up is 30 s later.
  drag(end, yOf(AT + 30 * SECOND), -60);
  expect(valueOf(endHandle())).toBe(AT + 60 * SECOND);
  expect(valueOf(startHandle())).toBe(start);
  expect(valueOf(endHandle()) % SECOND).toBe(0);

  // Below the start, it stops a second after it, and says why.
  drag(endHandle(), yOf(AT + 60 * SECOND), 400);
  expect(valueOf(endHandle())).toBe(start + SECOND);
  expect(screen.getByTestId('clip-note')).toHaveTextContent('A clip is at least 1 second.');
});

test('a handle stops at six hours, the longest clip', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  // Out to a day on the scale: 600 px are 24 hours.
  for (let step = 0; step < 7; step += 1) {
    const out = screen.getByRole('button', { name: 'Zoom out' });
    if ((out as HTMLButtonElement).disabled) break;
    await user.click(out);
  }
  expect(spanOfScale()).toBe(24 * HOUR);
  const end = valueOf(endHandle());
  drag(startHandle(), yOf(AT - 30 * SECOND), 300);
  expect(end - valueOf(startHandle())).toBe(6 * HOUR);
  expect(screen.getByTestId('clip-note')).toHaveTextContent('A clip is at most 6 hours.');
});

test('the span dragged by its body moves whole, its length kept', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  const body = screen.getByTestId('clip-body');
  drag(body, yOf(AT), 120);
  expect(valueOf(startHandle())).toBe(AT - 90 * SECOND);
  expect(valueOf(endHandle())).toBe(AT - 30 * SECOND);
});

test('the parts of the span with no footage are hatched', async () => {
  const user = userEvent.setup();
  // Ten seconds before the gap: the range opens clamped to the footage, then its end goes into the gap.
  const bar = await openAt(NOW - 2 * HOUR - 10 * SECOND);
  // The coverage is drawn: the range knows where the footage is.
  await screen.findAllByTestId('track');
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  expect(valueOf(endHandle())).toBe(NOW - 2 * HOUR);
  expect(screen.queryAllByTestId('clip-gap')).toHaveLength(0);
  const end = valueOf(endHandle());
  drag(endHandle(), yOf(end), -120);
  expect(valueOf(endHandle())).toBe(end + MINUTE);
  await waitFor(() => {
    expect(screen.getAllByTestId('clip-gap')).toHaveLength(1);
  });
});

test('I and O set the ends at the playhead, the arrows nudge the focused handle, and Enter opens the dialog', async () => {
  const user = userEvent.setup();
  await openAt();
  await user.keyboard('i');
  expect(clipBar()).not.toBeNull();
  expect(valueOf(startHandle())).toBe(AT);
  expect(valueOf(endHandle())).toBe(AT + 30 * SECOND);
  await user.keyboard('o');
  // The end at the playhead, at the start: the start goes a minute before it.
  expect(valueOf(endHandle())).toBe(AT);
  expect(valueOf(startHandle())).toBe(AT - MINUTE);

  act(() => {
    startHandle().focus();
  });
  await user.keyboard('{ArrowDown}');
  expect(valueOf(startHandle())).toBe(AT - MINUTE - SECOND);
  await user.keyboard('{Shift>}{ArrowUp}{/Shift}');
  expect(valueOf(startHandle())).toBe(AT - MINUTE + 9 * SECOND);
  // The scale's own keys are not taken: the playhead stays.
  expect(window.location.hash).toBe(`#/live/gate?at=${String(AT)}`);

  await user.keyboard('{Enter}');
  const dialog = await screen.findByRole('dialog', { name: 'Add to case' });
  // The dialog's Escape closes it; the range stays.
  await user.keyboard('{Escape}');
  expect(dialog).not.toBeInTheDocument();
  expect(clipBar()).not.toBeNull();
});

test('Add to case opens the dialog with the range exactly, and the clip made ends the range', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  drag(endHandle(), yOf(AT + 30 * SECOND), -60);
  const from = valueOf(startHandle());
  const to = valueOf(endHandle());
  await user.click(within(clipBar() as HTMLElement).getByRole('button', { name: 'Add to case' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to case' });
  // The fields hold the range to the second (jsdom writes a whole minute without its seconds).
  const field = (name: string) =>
    fromLocalInput(within(dialog).getByLabelText<HTMLInputElement>(name).value);
  expect(field('Start')).toBe(from);
  expect(field('End')).toBe(to);

  await user.click(within(dialog).getByRole('combobox', { name: 'Case' }));
  await user.click(await screen.findByRole('option', { name: 'New case…' }));
  await user.type(within(dialog).getByLabelText('Title of the new case'), 'Ranged');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Add to case' })).toBeNull();
  });
  expect(clipBar()).toBeNull();
  expect(await screen.findByText('Added to Ranged')).toBeInTheDocument();
});

test('the grips are 44 px targets along the scale, outside the span', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  for (const handle of [startHandle(), endHandle()]) expect(handle).toHaveStyle({ height: '44px' });
  // The end's grip reaches up from its line (later), the start's down (earlier).
  expect(endHandle()).toHaveStyle({ bottom: '0px' });
  expect(startHandle()).toHaveStyle({ top: '0px' });
});
