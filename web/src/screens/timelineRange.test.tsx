import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Me } from '../api/types';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { setBoxFormat } from '../time/boxTime';
import { fromLocalInput, fromZoneInput, toZoneInput } from './cases/caseText';
import { rangeWords } from './timeline/ClipBar';
import { ZoneClock } from './zoneClock';
import { Live } from './Live';
import { withoutFollow } from './withoutFollow';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';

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

async function openAt(
  at = AT,
  /** As an administrator, who may download, with the clip download answered by `clip`. */
  admin?: { clip: (url: URL, init?: RequestInit) => Promise<Response>; me?: Me },
) {
  window.location.hash = `#/live/gate?at=${String(at)}`;
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch = withoutFollow(box.fetch);
  const ui = (
    <ApiContext
      value={createApiClient({
        fetch: (input, init) => {
          const url = new URL(input, 'http://box');
          if (admin && url.pathname.endsWith('/clip')) return admin.clip(url, init);
          return fetch(input, init);
        },
      })}
    >
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={pending}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>
  );
  render(admin ? <AsAdmin {...(admin.me ? { me: admin.me } : {})}>{ui}</AsAdmin> : ui);
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await within(screen.getByRole('figure', { name: 'Gate' })).findByText(/^Playback, /);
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

test('Export video downloads the range as an mp4, is busy meanwhile, and Cancel abandons it', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const asked: { url: URL; signal: AbortSignal | null | undefined }[] = [];
  let release: (response: Response) => void = () => undefined;
  const user = userEvent.setup();
  const bar = await openAt(AT, {
    clip: (url, init) => {
      asked.push({ url, signal: init?.signal });
      return new Promise((resolve) => {
        release = resolve;
      });
    },
  });
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  const exportButton = () =>
    within(clipBar() as HTMLElement).getByRole('button', { name: /^Export/ });
  expect(exportButton()).toBeEnabled();

  await user.click(exportButton());
  // Busy past --motion-busy-delay (jsdom has no AnimationEvent: React hears the prefixed name),
  // its label kept: no "Exporting…" (README rule 24).
  expect(exportButton()).not.toHaveAttribute('aria-busy');
  act(() => {
    fireEvent(exportButton(), new Event('webkitAnimationEnd', { bubbles: true }));
  });
  expect(exportButton()).toHaveAttribute('aria-busy', 'true');
  expect(exportButton()).toHaveTextContent('Export video');
  const first = asked.at(-1);
  expect(first?.url.pathname).toBe('/api/v1/devices/gate/clip');
  expect(Date.parse(first?.url.searchParams.get('from') ?? '')).toBe(AT - 30 * SECOND);
  expect(Date.parse(first?.url.searchParams.get('to') ?? '')).toBe(AT + 30 * SECOND);
  // No stream: the server takes main where it has footage, else sub.
  expect(first?.url.searchParams.get('stream')).toBeNull();

  // Cancel abandons it: nothing is saved when the answer comes late.
  await user.click(within(clipBar() as HTMLElement).getByRole('button', { name: 'Cancel' }));
  expect(first?.signal?.aborted).toBe(true);
  expect(clipBar()).toBeNull();

  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  await user.click(exportButton());
  release(
    new Response(new Uint8Array([0, 0, 0, 8]), {
      status: 200,
      headers: { 'Content-Disposition': 'attachment; filename="gate-2026-10-13-090000.mp4"' },
    }),
  );
  await waitFor(() => {
    expect(click).toHaveBeenCalledTimes(1);
  });
  expect((click.mock.contexts.at(-1) as HTMLAnchorElement).download).toBe(
    'gate-2026-10-13-090000.mp4',
  );
  expect(exportButton()).toHaveTextContent('Export video');
});

test('Export video is disabled with a reason over 30 minutes', async () => {
  const user = userEvent.setup();
  const bar = await openAt(AT, { clip: () => new Promise<Response>(() => undefined) });
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  for (let step = 0; step < 3; step += 1)
    await user.click(screen.getByRole('button', { name: 'Zoom out' }));
  const end = valueOf(endHandle());
  drag(startHandle(), yOf(AT - 30 * SECOND), 300);
  expect(end - valueOf(startHandle())).toBeGreaterThan(30 * MINUTE);
  const exported = within(clipBar() as HTMLElement).getByRole('button', { name: /^Export/ });
  expect(exported).toBeDisabled();
  expect(exported.parentElement).toHaveAttribute(
    'title',
    expect.stringContaining('at most 30 minutes'),
  );
});

test('Export video is disabled with a reason for a user who may not download', async () => {
  const user = userEvent.setup();
  const plain = await openAt(AT, {
    clip: () => new Promise<Response>(() => undefined),
    me: {
      ...ADMIN_ME,
      isAdmin: false,
      permissions: ADMIN_ME.permissions.filter((each) => each !== 'playbackDownload'),
    },
  });
  await user.click(within(plain).getByRole('button', { name: 'Clip' }));
  const refused = within(clipBar() as HTMLElement).getByRole('button', { name: /^Export/ });
  expect(refused).toBeDisabled();
  expect(refused.parentElement).toHaveAttribute(
    'title',
    'You may not download footage of this camera.',
  );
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
  // jsdom resolves no custom property: the grip is the touch-target token, which the tokens make 44 px.
  for (const handle of [startHandle(), endHandle()])
    expect(handle).toHaveStyle({ height: 'var(--size-touch-target)' });
  const tokens = readFileSync(join(__dirname, '..', 'styles', 'tokens.css'), 'utf8');
  expect(Number(/--size-touch-target:\s*(\d+)px/.exec(tokens)?.[1])).toBeGreaterThanOrEqual(44);
  // The end's grip reaches up from its line (later), the start's down (earlier).
  expect(endHandle()).toHaveStyle({ bottom: '0px' });
  expect(startHandle()).toHaveStyle({ top: '0px' });
});

test('with a range on, Escape in a menu of the bar closes the menu only, and Enter on its item acts on the item only', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  const speed = within(bar).getByRole('button', { name: /^Playback speed, 1×/ });
  act(() => {
    speed.focus();
  });
  await user.keyboard('{ArrowUp}');
  await screen.findByRole('menu', { name: 'Playback speed' });
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).toBeNull();
  expect(clipBar()).not.toBeNull();

  act(() => {
    speed.focus();
  });
  await user.keyboard('{ArrowUp}');
  const menu = await screen.findByRole('menu', { name: 'Playback speed' });
  const two = within(menu).getByRole('menuitemradio', { name: '2×' });
  // The menu's own arrows to 2×, then Enter on it.
  for (let step = 0; step < 10 && document.activeElement !== two; step += 1) {
    await user.keyboard('{ArrowDown}');
  }
  for (let step = 0; step < 10 && document.activeElement !== two; step += 1) {
    await user.keyboard('{ArrowUp}');
  }
  expect(two).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(within(bar).getByRole('button', { name: /^Playback speed, 2×/ })).toBeInTheDocument();
  expect(screen.queryByRole('dialog', { name: 'Add to case' })).toBeNull();
  expect(clipBar()).not.toBeNull();
});

test('the toolbar’s Add to case, with a range on, opens the dialog with that range', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  drag(endHandle(), yOf(AT + 30 * SECOND), -60);
  const from = valueOf(startHandle());
  const to = valueOf(endHandle());
  await user.click(within(bar).getByRole('button', { name: 'Add to case' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to case' });
  const field = (name: string) =>
    fromLocalInput(within(dialog).getByLabelText<HTMLInputElement>(name).value);
  expect(field('Start')).toBe(from);
  expect(field('End')).toBe(to);
});

test('the dialog holds the range on the server’s clock and names its zone', async () => {
  setBoxFormat({ zone: 'Asia/Tokyo', clockFormat: '24h', dateFormat: 'ymd' });
  try {
    const user = userEvent.setup();
    const bar = await openAt();
    await user.click(within(bar).getByRole('button', { name: 'Clip' }));
    const tokyo = new ZoneClock('Asia/Tokyo', { clockFormat: '24h', dateFormat: 'ymd' });
    // The grips and the dialog say the same wall times: Tokyo's.
    expect(within(endHandle()).getByText(tokyo.clock(AT + 30 * SECOND))).toBeInTheDocument();
    await user.click(within(clipBar() as HTMLElement).getByRole('button', { name: 'Add to case' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add to case' });
    const field = (name: string) => within(dialog).getByLabelText<HTMLInputElement>(name).value;
    expect(fromZoneInput(field('Start'), tokyo)).toBe(AT - 30 * SECOND);
    expect(fromZoneInput(field('End'), tokyo)).toBe(AT + 30 * SECOND);
    expect(field('Start').slice(11, 16)).toBe(toZoneInput(AT - 30 * SECOND, tokyo).slice(11, 16));
    expect(within(dialog).getByTestId('clip-zone')).toHaveTextContent('Asia/Tokyo');
  } finally {
    setBoxFormat(null);
  }
});

test('the commit bar dates a clip that is not today, and both ends of one across midnight', async () => {
  const user = userEvent.setup();
  // The day before, at 9 AM (UTC, the tests' zone).
  const bar = await openAt(NOW - 27 * HOUR);
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  expect(within(clipBar() as HTMLElement).getByTestId('clip-times')).toHaveTextContent(
    /^Mon, Oct 12, 8:59:30 AM\s*–\s*(to)?\s*9:00:30 AM$/,
  );

  // Today, the times alone; a minute around midnight, the date at both ends.
  const clock = new ZoneClock('UTC');
  expect(rangeWords({ startMs: AT, endMs: AT + MINUTE }, clock, NOW)).toEqual({
    from: '9:00:00 AM',
    to: '9:01:00 AM',
  });
  const midnight = Date.parse('2026-10-13T00:00:00Z');
  expect(
    rangeWords({ startMs: midnight - 30 * SECOND, endMs: midnight + 30 * SECOND }, clock, NOW),
  ).toEqual({ from: 'Oct 12, 11:59:30 PM', to: 'Oct 13, 12:00:30 AM' });
});

test('the grips are sliders with their whole reach, and Home and End go to its ends', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  const start = startHandle();
  const end = endHandle();
  expect(start).toHaveAttribute('aria-valuemin', String(AT + 30 * SECOND - 6 * HOUR));
  expect(start).toHaveAttribute('aria-valuemax', String(AT + 29 * SECOND));
  expect(end).toHaveAttribute('aria-valuemin', String(AT - 29 * SECOND));
  // Six hours after the start is past now: now is the end's latest.
  expect(end).toHaveAttribute('aria-valuemax', String(NOW));
  act(() => {
    end.focus();
  });
  await user.keyboard('{Home}');
  expect(valueOf(endHandle())).toBe(AT - 29 * SECOND);
  await user.keyboard('{End}');
  expect(valueOf(endHandle())).toBe(NOW);
  expect(within(clipBar() as HTMLElement).getByTestId('clip-length')).toHaveTextContent('3 h');
});

test('the span says its length in its middle', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  // A minute on five minutes over 600 px is 120 px: room for the words.
  expect(screen.getByTestId('clip-span-length')).toHaveTextContent('1 min');
  expect(screen.getByTestId('clip-span-length')).toHaveStyle({ top: `${String(yOf(AT))}px` });
});

test('after a clip is added, a playhead moved during the range is still on the scale', async () => {
  const user = userEvent.setup();
  const bar = await openAt();
  await user.click(within(bar).getByRole('button', { name: 'Clip' }));
  // The scale moved far: out to a day, and the playhead back by the scale's own keys.
  for (let step = 0; step < 7; step += 1) {
    const out = screen.getByRole('button', { name: 'Zoom out' });
    if ((out as HTMLButtonElement).disabled) break;
    await user.click(out);
  }
  act(() => {
    scale().focus();
  });
  await user.keyboard('{PageDown}');
  const moved = Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));
  expect(moved).toBeLessThan(AT - 3 * HOUR);

  await user.click(within(clipBar() as HTMLElement).getByRole('button', { name: 'Add to case' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add to case' });
  await user.click(within(dialog).getByRole('combobox', { name: 'Case' }));
  await user.click(await screen.findByRole('option', { name: 'New case…' }));
  await user.type(within(dialog).getByLabelText('Title of the new case'), 'Far');
  await user.click(within(dialog).getByRole('button', { name: 'Add' }));
  await waitFor(() => {
    expect(clipBar()).toBeNull();
  });
  // The zoom is back to the hour, and the window shows the playhead where it now is.
  expect(spanOfScale()).toBe(HOUR);
  const top = Number(scale().getAttribute('data-top'));
  expect(moved).toBeLessThanOrEqual(top);
  expect(moved).toBeGreaterThanOrEqual(top - HOUR);
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
});
