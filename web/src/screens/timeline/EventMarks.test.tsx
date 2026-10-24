import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLElement.prototype, 'clientHeight');
  Reflect.deleteProperty(HTMLElement.prototype, 'clientWidth');
});

/**
 * The scale is `size` pixels along (its inset either end is taken off): the test says how long it
 * is, instead of leaning on the scroller's fallback.
 */
function sized(size: number) {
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
  Object.defineProperty(HTMLElement.prototype, 'clientHeight', {
    configurable: true,
    get: () => size,
  });
  Object.defineProperty(HTMLElement.prototype, 'clientWidth', {
    configurable: true,
    get: () => size,
  });
}

interface Setup {
  /** What `GET events` answers instead of the mock's. */
  answer?: (url: string) => Response | null;
  props?: Partial<TimeScrollerProps>;
  /** How long the scale is along, with its room either end. */
  size?: number;
}

/** An hour on a vertical scale of 624: ten pixels a minute from the top (now), 12 px of room. */
function scroller({ answer, props = {}, size = 624 }: Setup = {}) {
  sized(size);
  const onPlayAt = vi.fn();
  const sockets = fakeSockets();
  const asked: string[] = [];
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = (input, init) => {
    if (/\/events\?/.test(input)) {
      asked.push(input);
      const made = answer?.(input);
      if (made) return Promise.resolve(made);
    }
    return box.fetch(input, init);
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="gate"
          eventMarks
          cameraName="Gate"
          onPlayAt={onPlayAt}
          onLive={vi.fn()}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { ...view, onPlayAt, sockets, asked };
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': status === 200 ? 'application/json' : 'application/problem+json' },
  });

const marks = () => screen.findAllByTestId('event-mark');
const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });

function say(sockets: ReturnType<typeof fakeSockets>, event: BoxEventModel) {
  act(() => {
    sockets.opened[0]?.text({ type: 'event', event });
  });
}

function event(id: string, overrides: Partial<BoxEventModel> = {}): BoxEventModel {
  return {
    id,
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: new Date(NOW - 5 * MINUTE).toISOString(),
    end: null,
    message: 'Gate: person',
    ...overrides,
  };
}

test('A_mark_sits_at_its_start_with_a_length_when_it_has_an_end', async () => {
  const { sockets } = scroller();
  await marks();
  say(
    sockets,
    event('long', {
      kind: 'vehicle',
      start: new Date(NOW - 3 * MINUTE).toISOString(),
      end: new Date(NOW - 1 * MINUTE).toISOString(),
    }),
  );
  const mark = screen
    .getAllByTestId('event-mark')
    .find((one) => one.getAttribute('data-kind') === 'vehicle');
  // Three minutes from the top is 30 px, and 12 px of room: the 44 px target is centred on it.
  expect(mark).toHaveStyle({ top: '20px' });
  expect(mark).toHaveStyle({ width: '44px' });
  const length = mark?.previousElementSibling;
  // The two minutes between start and end are 20 px, from the end (1 minute: 10 px + 12) up.
  expect(length).toHaveStyle({ top: '22px', height: '20px' });
});

test('An_event_that_began_before_the_view_and_ended_in_it_keeps_a_mark_at_the_edge', async () => {
  const { asked } = scroller({
    answer: () =>
      json({
        items: [
          event('long', {
            kind: 'tamper',
            source: 'onvif_profile_t',
            start: new Date(NOW - 3 * HOUR).toISOString(),
            end: new Date(NOW - 10 * MINUTE).toISOString(),
          }),
        ],
      }),
  });
  const mark = (await marks())[0] as HTMLElement;
  expect(mark).toHaveAttribute('data-kind', 'tamper');
  expect(mark).toHaveAttribute('data-clipped');
  // The glyph waits at the end of the scale (600 px and 12 of room, less half the target)...
  expect(mark).toHaveStyle({ top: '590px' });
  // ...and its line runs from the event's end, ten minutes ago, down to that edge.
  expect(mark.previousElementSibling).toHaveStyle({ top: '112px', height: '500px' });
  // The words keep the real start.
  await userEvent.click(mark);
  expect(within(screen.getByRole('dialog')).getByText(/9:00:00 AM/)).toBeInTheDocument();
  // And it was asked for: from a lookback before the view, so that a long event is found.
  const from = Date.parse(new URL(asked[0] ?? '', 'http://box/').searchParams.get('from') ?? '');
  expect(from).toBeLessThanOrEqual(NOW - 2 * HOUR - 6 * HOUR);
});

test('An_open_event_says_happening_now', async () => {
  scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  expect(tamper).toBeDefined();
  await userEvent.click(tamper as HTMLElement);
  const popover = screen.getByRole('dialog', { name: 'Camera event' });
  expect(within(popover).getByText('Happening now')).toBeInTheDocument();
  expect(within(popover).getByText('Camera alarms')).toBeInTheDocument();
  expect(within(popover).getByText('Tamper')).toBeInTheDocument();
  expect(within(popover).getByText('Gate')).toBeInTheDocument();
});

test('A_person_from_the_camera_and_a_motion_from_the_camera_are_two_marks_with_two_glyphs', async () => {
  scroller();
  const all = await marks();
  const person = all.find((one) => one.getAttribute('data-kind') === 'person');
  const motion = all.find((one) => one.getAttribute('data-kind') === 'motion');
  expect(person).toBeDefined();
  expect(motion).toBeDefined();
  expect(person).not.toBe(motion);
  expect(person?.getAttribute('data-source')).toBe('onvif_profile_m');
  expect(motion?.getAttribute('data-source')).toBe('onvif_profile_t');
  const glyph = (mark: HTMLElement | undefined) => {
    const svg = mark?.querySelector('svg');
    return `${svg?.getAttribute('data-shape') ?? ''}/${svg?.getAttribute('data-fill') ?? ''}`;
  };
  expect(glyph(person)).not.toBe(glyph(motion));
  // Plain motion has a shape of its own, not the person's circle.
  expect(motion?.querySelector('svg')).not.toHaveAttribute('data-shape', 'circle');
  // The source reads without colour: analytics are filled, the camera's basic alarms outlined.
  expect(person?.querySelector('svg')).toHaveAttribute('data-fill', 'filled');
  expect(motion?.querySelector('svg')).toHaveAttribute('data-fill', 'outlined');
  // Plain motion is small and muted.
  expect(motion).toHaveAttribute('data-quiet');
});

test('Marks_in_a_small_range_fold_into_one_with_a_count_and_the_popover_lists_each_source_and_kind', async () => {
  // A day on the scale: the events of the last two hours are within a few pixels of each other.
  scroller({ props: { zoom: 7 } });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  expect(fold).toBeDefined();
  expect(fold).toHaveAttribute('data-count', '4');
  // It names the sources and the kinds they hold.
  expect(fold?.getAttribute('aria-label')).toBe(
    '4 events: 3 Camera alarms (Motion, Tamper, Cell motion), 1 Camera analytics (Person)',
  );
  await userEvent.click(fold as HTMLElement);
  const popover = screen.getByRole('dialog', { name: '4 camera events' });
  expect(within(popover).getAllByText('Camera alarms')).toHaveLength(3);
  expect(within(popover).getAllByText('Camera analytics')).toHaveLength(1);
  for (const kind of ['Motion', 'Tamper', 'Person', 'Cell motion']) {
    expect(within(popover).getByText(kind)).toBeInTheDocument();
  }
});

test('The_filter_menu_hides_a_source_and_shows_it_again', async () => {
  scroller();
  await marks();
  const person = () =>
    screen.queryAllByTestId('event-mark').filter((one) => one.dataset.kind === 'person');
  expect(person()).toHaveLength(1);

  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  await userEvent.click(within(menu).getByRole('checkbox', { name: 'Show Camera analytics' }));
  expect(person()).toHaveLength(0);
  // The button says in a number that something is hidden.
  expect(screen.getByRole('button', { name: 'Event marks, 1 hidden' })).toHaveTextContent('1');
  // The other source is still there.
  expect(screen.getAllByTestId('event-mark').some((one) => one.dataset.kind === 'tamper')).toBe(
    true,
  );

  await userEvent.click(within(menu).getByRole('checkbox', { name: 'Show Camera analytics' }));
  expect(person()).toHaveLength(1);

  // A kind alone can be hidden too.
  await userEvent.click(within(menu).getByRole('checkbox', { name: 'Tamper' }));
  expect(screen.getAllByTestId('event-mark').some((one) => one.dataset.kind === 'tamper')).toBe(
    false,
  );
});

test('A_live_event_from_the_socket_adds_a_mark_without_a_reload', async () => {
  const { sockets, asked } = scroller();
  const before = (await marks()).length;
  const calls = asked.length;
  say(sockets, event('live-1', { start: new Date(NOW - 30 * MINUTE).toISOString(), end: null }));
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before + 1);
  expect(asked).toHaveLength(calls);
  // Another camera's event is not drawn here.
  say(
    sockets,
    event('other', { cameraId: 'yard', start: new Date(NOW - 35 * MINUTE).toISOString() }),
  );
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before + 1);
});

test('A_fetched_event_and_a_live_event_with_the_same_id_are_one_mark', async () => {
  const { sockets } = scroller();
  const before = (await marks()).length;
  const person = screen
    .getAllByTestId('event-mark')
    .find((one) => one.dataset.kind === 'person') as HTMLElement;
  const key = person.getAttribute('aria-label');
  // The mock's person (20 minutes ago) is told again over the socket, now with its end.
  const mine = await createApiClient({ fetch: createMockControlPlane(NOW).fetch }).listEvents({
    kind: 'person',
    camera: 'gate',
  });
  const known = mine[0] as BoxEventModel;
  say(sockets, { ...known, end: new Date(NOW - 19 * MINUTE).toISOString() });
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before);
  expect(key).toContain('Person');
});

test('Play_from_here_moves_the_player_to_the_start_and_keeps_the_focus', async () => {
  const { onPlayAt } = scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  await userEvent.click(tamper as HTMLElement);
  await userEvent.click(screen.getByRole('button', { name: 'Play from here' }));
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 45 * MINUTE);
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(slider()).toHaveFocus();
});

test('The_events_are_asked_for_once_for_the_camera_and_the_range_with_a_wait', async () => {
  const { asked } = scroller();
  expect(asked).toHaveLength(0);
  await marks();
  expect(asked).toHaveLength(1);
  const query = new URL(asked[0] ?? '', 'http://box/').searchParams;
  expect(query.get('camera')).toBe('gate');
  // The view (an hour to now) and an hour either side of it, and the lookback before that.
  expect(Date.parse(query.get('to') ?? '')).toBe(NOW + HOUR);
  expect(Date.parse(query.get('from') ?? '')).toBe(NOW - 2 * HOUR - 6 * HOUR);
  expect(query.get('limit')).toBe('500');
  // The picture ticking on does not ask again.
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 700));
  });
  expect(asked).toHaveLength(1);
});

test('A_range_of_more_than_a_page_is_read_page_by_page_and_too_many_says_so', async () => {
  const page = (from: number) =>
    Array.from({ length: 500 }, (_, at) =>
      event(`e${String(from + at)}`, { start: new Date(NOW - (from + at) * 1000).toISOString() }),
    );
  let calls = 0;
  const { asked } = scroller({
    answer: (url) => {
      const before = new URL(url, 'http://box/').searchParams.get('before');
      calls += 1;
      const from = before === null ? 0 : Number(before.slice(1)) + 1;
      return json({ items: page(from) });
    },
  });
  await waitFor(() => {
    expect(screen.getByTestId('marks-note')).toHaveTextContent(
      'Too many events to mark; narrow the time.',
    );
  });
  // 2,000 marks at 500 a page: four asks, the later ones from the last id.
  expect(calls).toBe(4);
  expect(new URL(asked[1] ?? '', 'http://box/').searchParams.get('before')).toBe('e499');
});

test('A_failed_ask_says_so_and_is_made_again', async () => {
  let failing = true;
  const { asked } = scroller({
    answer: () => (failing ? json({ title: 'The box did not answer' }, 503) : null),
  });
  await waitFor(() => {
    expect(screen.getByTestId('marks-note')).toHaveTextContent('Event marks could not be loaded.');
  });
  expect(asked).toHaveLength(1);
  failing = false;
  // The view moves (the next minute), the wait is over, and the ask is made again.
  vi.setSystemTime(NOW + 3 * MINUTE);
  await waitFor(
    () => {
      expect(asked.length).toBeGreaterThan(1);
    },
    { timeout: 6000 },
  );
  await marks();
  expect(screen.queryByTestId('marks-note')).toBeNull();
}, 20_000);

test('A_mark_is_reached_by_Tab_opened_by_Enter_and_Escape_gives_the_focus_back', async () => {
  const user = userEvent.setup();
  scroller();
  await marks();
  act(() => {
    slider().focus();
  });
  await user.tab();
  const first = document.activeElement as HTMLElement;
  expect(first).toHaveAttribute('data-testid', 'event-mark');
  await user.keyboard('{Enter}');
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(first).toHaveFocus();
});

test('The_legend_opens_by_Enter_and_Escape_gives_the_focus_back', async () => {
  const user = userEvent.setup();
  scroller();
  await marks();
  const button = screen.getByRole('button', { name: 'Event marks' });
  act(() => {
    button.focus();
  });
  await user.keyboard('{Enter}');
  expect(screen.getByRole('dialog', { name: 'Event marks' })).toBeInTheDocument();
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(button).toHaveFocus();
});

test('The_marks_are_not_inside_the_slider', async () => {
  scroller();
  const [mark] = await marks();
  expect(slider().contains(mark ?? null)).toBe(false);
});

test('On_a_scale_on_its_side_the_marks_lie_along_it_from_the_right', async () => {
  // 372 px along, less 36 of room each end: 300 px an hour, so 5 px a minute.
  scroller({ props: { horizontal: true }, size: 372 });
  const all = await marks();
  expect(all).toHaveLength(3);
  const motion = all.find((one) => one.dataset.kind === 'motion');
  // Ten minutes: 50 px, 36 of room, the target centred on it.
  expect(motion).toHaveStyle({ right: '64px' });
  expect(motion).toHaveAttribute('data-horizontal');
  for (const one of all) expect(one).toHaveStyle({ width: '44px', height: '44px' });
});
