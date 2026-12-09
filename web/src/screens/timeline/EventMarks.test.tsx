import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { rememberFeedChoice } from '../../feed/feedChoice';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';
import { TimeCell } from '../playback';
import { EVENT_LEAD_IN_MS, playFromMs } from '../../events/playFrom';
import { PREROLL_MS } from '../search/searchWords';
import { ReplayEntryContext, type ReplayEntry } from '../replay/replayEntry';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  // These marks are every event of the camera: the Feed's picker on All events.
  rememberFeedChoice(null, 'all');
});

afterEach(() => {
  window.localStorage.clear();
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
      constructor(private readonly callback: (entries: readonly unknown[]) => void) {}
      observe() {
        // No entries, as a real observer's first call can be read (an (i)'s tip reads them).
        this.callback([]);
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
  /** `GET events` waits for this before it answers. */
  hold?: Promise<void>;
  props?: Partial<TimeScrollerProps>;
  /** How long the scale is along, with its room either end. */
  size?: number;
  /** An analysis replay's entry over the scroller (the one-camera view, an administrator). */
  entry?: ReplayEntry;
}

/** An hour on a vertical scale of 624: ten pixels a minute from the top (now), 12 px of room. */
function scroller({ answer, hold, props = {}, size = 624, entry }: Setup = {}) {
  sized(size);
  const onPlayAt = vi.fn();
  const sockets = fakeSockets();
  const asked: string[] = [];
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = (input, init) => {
    // The offline bands ask for system events of their own: those are not the marks' asking.
    if (/\/events\?/.test(input) && !/source=system/.test(input)) {
      asked.push(input);
      const made = answer?.(input);
      if (made) return Promise.resolve(made);
      if (hold) return hold.then(() => box.fetch(input, init));
    }
    return box.fetch(input, init);
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <ReplayEntryContext value={entry ?? null}>
          <TimeScroller
            deviceId="gate"
            eventMarks
            cameraName="Gate"
            onPlayAt={onPlayAt}
            onLive={vi.fn()}
            {...props}
          />
        </ReplayEntryContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  return { ...view, onPlayAt, sockets, asked };
}

/** A box's name, and the count of its marks in view where it has one: "Person, Camera analytics (2)". */
const counted = (name: string) => new RegExp(`^${name}( \\(\\d+\\))?$`);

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
  expect(
    within(screen.getByRole('dialog')).getByText(/9:00:00 AM/, { selector: 'time' }),
  ).toBeInTheDocument();
  // And it was found: the block before the view's is asked for too, at least six hours back.
  const froms = asked.map((url) =>
    Date.parse(new URL(url, 'http://box/').searchParams.get('from') ?? ''),
  );
  expect(Math.min(...froms)).toBeLessThanOrEqual(NOW - HOUR - 6 * HOUR);
});

test('A_camera_status_report_draws_no_mark_and_its_alarms_do', async () => {
  const at = (minutes: number) => new Date(NOW - minutes * MINUTE).toISOString();
  scroller({
    answer: () =>
      json({
        items: [
          event('motion', { source: 'onvif_profile_t', kind: 'motion', start: at(5) }),
          // The server classes this vendor topic as an alarm (`events/kinds`).
          event('cell', {
            source: 'onvif_profile_t',
            kind: 'vendor.RuleEngine/CellMotion',
            start: at(10),
          }),
          // Status reports: one the server classes so, one it has not listed yet.
          event('load', {
            source: 'onvif_profile_t',
            kind: 'vendor.Monitoring/ProcessorUsage',
            start: at(15),
          }),
          event('unheard', { source: 'onvif_profile_t', kind: 'vendor.Some/Thing', start: at(20) }),
        ],
      }),
  });
  await waitFor(async () => {
    expect((await marks()).map((mark) => mark.getAttribute('data-kind'))).toEqual([
      'motion',
      'vendor.RuleEngine/CellMotion',
    ]);
  });
});

test('Bullseye_detections_draw_marks_of_their_own_and_its_motion_does_not', async () => {
  const at = (minutes: number) => new Date(NOW - minutes * MINUTE).toISOString();
  scroller({
    answer: () =>
      json({
        items: [
          event('camera', { start: at(5) }),
          event('ours', { source: 'server_analytics', kind: 'person', start: at(10) }),
          event('animal', { source: 'server_analytics', kind: 'animal', start: at(15) }),
          // Our plain motion is an alarm to the server, but never a detection.
          event('motion', { source: 'server_motion', kind: 'motion', start: at(20) }),
        ],
      }),
  });
  await waitFor(async () => {
    expect(
      (await marks()).map((mark) => `${mark.dataset.source ?? ''}.${mark.dataset.kind ?? ''}`),
    ).toEqual(['onvif_profile_m.person', 'server_analytics.person', 'server_analytics.animal']);
  });
  const [camera, ours] = screen.getAllByTestId('event-mark');
  // The same kind from two sources: one shape, told apart by the fill, and named by its source.
  expect(camera).toHaveAttribute('data-fill', 'filled');
  expect(ours).toHaveAttribute('data-fill', 'tinted');
  expect(ours).toHaveAccessibleName(/^Person, Bullseye detections, /);
});

test('The_filter_menu_hides_Bullseye_detections_on_their_own', async () => {
  const at = (minutes: number) => new Date(NOW - minutes * MINUTE).toISOString();
  scroller({
    answer: () =>
      json({
        items: [
          event('camera', { start: at(5) }),
          event('ours', { source: 'server_analytics', kind: 'person', start: at(10) }),
        ],
      }),
  });
  await waitFor(async () => {
    expect(await marks()).toHaveLength(2);
  });
  const sources = () => screen.queryAllByTestId('event-mark').map((one) => one.dataset.source);
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  const box = (name: string) => within(menu).getByRole('checkbox', { name: counted(name) });
  // The group's own box is its Show all.
  await userEvent.click(box('Bullseye detections'));
  expect(sources()).toEqual(['onvif_profile_m']);
  // The camera's groups are untouched by it.
  expect(box('Camera analytics')).toBeChecked();
  await userEvent.click(box('Bullseye detections'));
  expect(sources()).toEqual(['onvif_profile_m', 'server_analytics']);
  // A kind of ours alone, and the camera's Person stays.
  await userEvent.click(box('Person, Bullseye detections'));
  expect(sources()).toEqual(['onvif_profile_m']);
});

test('An_open_event_says_happening_now', async () => {
  scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  expect(tamper).toBeDefined();
  await userEvent.click(tamper as HTMLElement);
  const popover = screen.getByRole('dialog', { name: 'Camera event' });
  expect(within(popover).getByText('Ongoing')).toBeInTheDocument();
  expect(within(popover).getByText('Tamper')).toBeInTheDocument();
  expect(within(popover).getByText('Gate', { selector: 'dd' })).toBeInTheDocument();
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
  const glyph = (mark: HTMLElement | undefined) => mark?.querySelector('[data-kind-icon]');
  // Each kind its pictogram: a walking figure for a person, speed lines for motion.
  expect(glyph(person)).toHaveAttribute('data-kind-icon', 'person');
  expect(glyph(motion)).toHaveAttribute('data-kind-icon', 'motion');
  // The source reads without colour: analytics are filled, the camera's basic alarms outlined.
  expect(glyph(person)).toHaveAttribute('data-fill', 'filled');
  expect(glyph(motion)).toHaveAttribute('data-fill', 'outlined');
  // Plain motion is small and muted.
  expect(motion).toHaveAttribute('data-quiet');
});

test('Marks_in_a_small_range_fold_into_one_with_a_count_and_the_popover_lists_each_kind', async () => {
  // A day on the scale: the events of the last two hours are within a few pixels of each other.
  scroller({ props: { zoom: 7 } });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  expect(fold).toBeDefined();
  expect(fold).toHaveAttribute('data-count', '5');
  // It names the kinds it holds; every mark is the camera's.
  expect(fold?.getAttribute('aria-label')).toBe(
    '5 events: Motion, Person, Tamper, Cell motion, Object left behind near the south loading bay gate',
  );
  await userEvent.click(fold as HTMLElement);
  const popover = screen.getByRole('dialog', { name: '5 camera events' });
  expect(within(popover).getAllByText('Gate', { selector: 'dd' })).toHaveLength(5);
  for (const kind of ['Motion', 'Tamper', 'Person', 'Cell motion']) {
    expect(within(popover).getByText(kind)).toBeInTheDocument();
  }
});

test('Each_event_in_the_popover_shows_its_picture_named_for_it_and_a_press_on_the_picture_plays_it', async () => {
  const { onPlayAt } = scroller({ props: { zoom: 7 } });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  const open = async () => {
    await userEvent.click(fold as HTMLElement);
    return screen.getByRole('dialog', { name: '5 camera events' });
  };
  const rows = within(await open()).getAllByRole('listitem');
  expect(rows).toHaveLength(5);
  for (const row of rows) {
    // The strip's still for the event: its picture, a skeleton on its way, or the strip's own
    // placeholder (the camera and the time), never an empty box.
    const picture = within(row).getByRole('button', {
      name: /^.+ on Gate at .+\. Play$/,
    });
    expect(picture.querySelector('[data-still]')).not.toBeNull();
    // Beside it, the facts and the button, kept for clarity: the one "Play from here" of the row
    // (the picture's name never contains it, so a search by that name finds the button alone).
    expect(within(row).getAllByRole('button', { name: /Play from here/ })).toHaveLength(1);
  }
  const first = rows[0];
  if (!first) throw new Error('no row');
  // A press on the picture plays the event as "Play from here" does.
  await userEvent.click(within(first).getByRole('button', { name: /\. Play$/ }));
  expect(screen.queryByRole('dialog', { name: '5 camera events' })).toBeNull();
  const fromPicture = onPlayAt.mock.lastCall;
  const again = within(await open()).getAllByRole('listitem')[0];
  if (!again) throw new Error('no row');
  await userEvent.click(within(again).getByRole('button', { name: 'Play from here' }));
  expect(onPlayAt.mock.lastCall).toEqual(fromPicture);
});

test('An_events_Analysis_replay_plays_it_and_opens_the_replay_of_its_window_for_an_administrator', async () => {
  const open = vi.fn();
  const { onPlayAt } = scroller({
    props: { zoom: 7 },
    entry: { cameraId: 'gate', maxSeconds: 120, open },
  });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  await userEvent.click(fold as HTMLElement);
  const rows = within(screen.getByRole('dialog', { name: '5 camera events' })).getAllByRole(
    'listitem',
  );
  for (const row of rows) {
    expect(within(row).getAllByRole('button', { name: 'Analysis replay' })).toHaveLength(1);
  }
  const first = rows[0];
  if (!first) throw new Error('no row');
  await userEvent.click(within(first).getByRole('button', { name: 'Analysis replay' }));
  expect(onPlayAt).toHaveBeenCalled();
  expect(open).toHaveBeenCalledOnce();
  const span = open.mock.lastCall?.[0] as { fromMs: number; toMs: number };
  // The event's window, never past now nor longer than a replay takes.
  expect(span.toMs).toBeGreaterThan(span.fromMs);
  expect(span.toMs - span.fromMs).toBeLessThanOrEqual(120_000);
  expect(span.toMs).toBeLessThanOrEqual(NOW);
});

test('Without_the_entry_an_event_has_no_Analysis_replay', async () => {
  scroller({ props: { zoom: 7 } });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  await userEvent.click(fold as HTMLElement);
  expect(screen.queryByRole('button', { name: 'Analysis replay' })).toBeNull();
});

test('The_filter_menu_hides_a_source_and_shows_it_again', async () => {
  scroller();
  await marks();
  const person = () =>
    screen.queryAllByTestId('event-mark').filter((one) => one.dataset.kind === 'person');
  expect(person()).toHaveLength(1);

  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  const box = (name: string) => within(menu).getByRole('checkbox', { name: counted(name) });
  await userEvent.click(box('Person, Camera analytics'));
  expect(person()).toHaveLength(0);
  // The button says in a number that something is hidden.
  expect(screen.getByRole('button', { name: 'Event marks, 1 hidden' })).toHaveTextContent('1');
  // The other kinds are still there, and Camera analytics is mixed.
  expect(screen.getAllByTestId('event-mark').some((one) => one.dataset.kind === 'tamper')).toBe(
    true,
  );
  const analytics = box('Camera analytics');
  expect(analytics).toBePartiallyChecked();

  // The group's box shows everything again, and then hides the camera's analytics.
  const fromAnalytics = () =>
    screen.queryAllByTestId('event-mark').filter((one) => one.dataset.source === 'onvif_profile_m');
  await userEvent.click(analytics);
  expect(person()).toHaveLength(1);
  await userEvent.click(analytics);
  expect(fromAnalytics()).toHaveLength(0);
  // The camera's alarms are another group: they stay.
  expect(screen.getAllByTestId('event-mark').some((one) => one.dataset.kind === 'tamper')).toBe(
    true,
  );
  await userEvent.click(analytics);
  expect(person()).toHaveLength(1);

  // A kind alone can be hidden too.
  await userEvent.click(box('Tamper, Camera alarms'));
  expect(screen.getAllByTestId('event-mark').some((one) => one.dataset.kind === 'tamper')).toBe(
    false,
  );
});

test('After_the_group_box_clears_the_group_a_tick_on_one_kind_shows_that_kind_alone', async () => {
  scroller();
  await marks();
  // The camera's alarms in the mock: motion and tamper.
  const kinds = () =>
    screen
      .queryAllByTestId('event-mark')
      .filter((one) => one.dataset.source === 'onvif_profile_t')
      .map((one) => one.dataset.kind);
  expect(new Set(kinds())).toEqual(new Set(['motion', 'tamper']));
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  const box = (name: string) => within(menu).getByRole('checkbox', { name: counted(name) });
  const all = box('Camera alarms');
  const motion = () => box('Motion, Camera alarms');
  const tamper = () => box('Tamper, Camera alarms');

  // The group unticked: none of it is ticked, none drawn, and every kind can still be ticked.
  await userEvent.click(all);
  expect(kinds()).toEqual([]);
  expect(all).not.toBeChecked();
  expect(all).not.toBePartiallyChecked();
  for (const one of [motion(), tamper()]) {
    expect(one).not.toBeChecked();
    expect(one).toBeEnabled();
  }
  // The camera's analytics are another group: untouched.
  expect(box('Person, Camera analytics')).toBeChecked();

  // One tick: that kind alone, and the group is mixed.
  await userEvent.click(tamper());
  expect(kinds()).toEqual(['tamper']);
  expect(tamper()).toBeChecked();
  expect(motion()).not.toBeChecked();
  expect(all).toBePartiallyChecked();

  // A second tick adds its kind.
  await userEvent.click(motion());
  expect(new Set(kinds())).toEqual(new Set(['motion', 'tamper']));

  // Unticking both leaves the group empty: unticked, not mixed.
  await userEvent.click(motion());
  await userEvent.click(tamper());
  expect(kinds()).toEqual([]);
  expect(all).not.toBeChecked();
  expect(all).not.toBePartiallyChecked();

  // The group's box brings every kind back.
  await userEvent.click(all);
  expect(all).toBeChecked();
  expect(all).not.toBePartiallyChecked();
  expect(new Set(kinds())).toEqual(new Set(['motion', 'tamper']));
});

test('The_marks_menu_keeps_how_each_source_is_drawn_in_an_info_tip_by_its_title', async () => {
  scroller();
  await marks();
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  // No key lines before the boxes: the (i) by the title holds them.
  const tip = within(menu).getByRole('button', { name: 'More about Event marks' });
  await userEvent.click(tip);
  const key = screen.getByRole('tooltip');
  expect(key).toHaveTextContent('Outlined: alarms');
  expect(key).toHaveTextContent('Filled: analytics');
  expect(key).toHaveTextContent('Tinted: Bullseye detections');
  // A press inside the tip leaves the menu open.
  await userEvent.click(key);
  expect(screen.getByRole('dialog', { name: 'Event marks' })).toBeInTheDocument();
});

test('The_marks_menu_counts_the_marks_in_view_of_each_kind', async () => {
  const at = (minutes: number) => new Date(NOW - minutes * MINUTE).toISOString();
  scroller({
    answer: () =>
      json({
        items: [
          event('a', { start: at(5) }),
          event('b', { start: at(25) }),
          event('ours', { source: 'server_analytics', kind: 'vehicle', start: at(40) }),
          // Loaded, but hours before what the scale shows: not counted.
          event('old', { start: at(300), end: at(299) }),
        ],
      }),
  });
  await waitFor(async () => {
    expect(await marks()).toHaveLength(3);
  });
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  const row = (name: string) =>
    within(menu)
      .getByRole('checkbox', { name: counted(name) })
      .closest('[data-mark-kind]') as HTMLElement;
  expect(row('Person, Camera analytics')).toHaveTextContent(/2$/);
  expect(row('Vehicle, Bullseye detections')).toHaveTextContent(/1$/);
  // A screen reader hears the count too.
  expect(
    within(menu).getByRole('checkbox', { name: 'Person, Camera analytics (2)' }),
  ).toBeInTheDocument();
  // A kind with no marks in view says 0, and the count stays when its kind is unticked.
  expect(row('Animal, Bullseye detections')).toHaveTextContent(/0$/);
  await userEvent.click(
    within(menu).getByRole('checkbox', { name: counted('Person, Camera analytics') }),
  );
  expect(row('Person, Camera analytics')).toHaveTextContent(/2$/);
});

test('The_marks_menu_has_one_Show_all_while_something_is_hidden', async () => {
  scroller();
  await marks();
  await userEvent.click(screen.getByRole('button', { name: 'Event marks' }));
  const menu = screen.getByRole('dialog', { name: 'Event marks' });
  expect(within(menu).queryByRole('button', { name: 'Show all' })).toBeNull();
  await userEvent.click(within(menu).getByRole('checkbox', { name: counted('Camera alarms') }));
  await userEvent.click(
    within(menu).getByRole('checkbox', { name: counted('Person, Camera analytics') }),
  );
  await userEvent.click(within(menu).getByRole('button', { name: 'Show all' }));
  expect(within(menu).getByRole('checkbox', { name: counted('Camera alarms') })).toBeChecked();
  expect(within(menu).getByRole('checkbox', { name: counted('Camera analytics') })).toBeChecked();
  expect(screen.getByRole('button', { name: 'Event marks' })).toBeInTheDocument();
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

test('A_live_event_is_still_marked_when_the_scroller_comes_back_before_its_block_is_read_again', async () => {
  sized(624);
  const sockets = fakeSockets();
  // One page, one box: the blocks it read are kept for the page's life (timeBlocks.ts).
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const tree = (key: string) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          key={key}
          deviceId="gate"
          eventMarks
          cameraName="Gate"
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
        />
      </LiveSocketContext>
    </ApiContext>
  );
  const first = render(tree('first'));
  const before = (await marks()).length;
  say(sockets, event('live-1', { start: new Date(NOW - 30 * MINUTE).toISOString(), end: null }));
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before + 1);
  // Away to another screen and back: the block of now is still fresh, read before the event.
  first.unmount();
  render(tree('again'));
  expect(await marks()).toHaveLength(before + 1);
});

test('Play_from_here_moves_the_player_to_the_start_and_keeps_the_focus', async () => {
  const { onPlayAt } = scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  await userEvent.click(tamper as HTMLElement);
  await userEvent.click(screen.getByRole('button', { name: 'Play from here' }));
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(playFromMs(NOW - 45 * MINUTE));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(slider()).toHaveFocus();
});

test('The_events_are_asked_for_once_in_blocks_of_six_hours_aligned_to_the_clock_with_a_wait', async () => {
  const { asked } = scroller();
  expect(asked).toHaveLength(0);
  await marks();
  // The view (an hour to now, noon) is in the block from 6:00; the blocks on either side are
  // asked for too, the one of now included.
  await waitFor(() => {
    expect(asked).toHaveLength(3);
  });
  const ranges = asked.map((url) => {
    const query = new URL(url, 'http://box/').searchParams;
    expect(query.get('camera')).toBe('gate');
    expect(query.get('limit')).toBe('500');
    return [Date.parse(query.get('from') ?? ''), Date.parse(query.get('to') ?? '')];
  });
  expect(ranges).toEqual([
    [NOW - 6 * HOUR, NOW],
    [NOW - 12 * HOUR, NOW - 6 * HOUR],
    [NOW, NOW + 6 * HOUR],
  ]);
  // The picture ticking on does not ask again.
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 700));
  });
  expect(asked).toHaveLength(3);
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
  // 2,000 marks at 500 a page: four asks for each of the three blocks, the later ones from the
  // last id.
  await waitFor(() => {
    expect(calls).toBe(12);
  });
  expect(
    asked.filter((url) => new URL(url, 'http://box/').searchParams.get('before') === 'e499'),
  ).toHaveLength(3);
});

test('A_failed_ask_says_so_and_is_made_again', async () => {
  let failing = true;
  const { asked } = scroller({
    answer: () => (failing ? json({ title: 'The server did not answer' }, 503) : null),
  });
  await waitFor(() => {
    expect(screen.getByTestId('marks-note')).toHaveTextContent('Event marks could not be loaded.');
  });
  const first = asked.length;
  expect(first).toBeGreaterThan(0);
  failing = false;
  // The view moves (the next minute), the wait is over, and the ask is made again.
  vi.setSystemTime(NOW + 3 * MINUTE);
  await waitFor(
    () => {
      expect(asked.length).toBeGreaterThan(first);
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

test('The_marks_lie_down_the_scale_from_the_top_never_along_a_side', async () => {
  // 324 px high, less 12 of room each end: 300 px an hour, so 5 px a minute
  // (the scale always stands).
  scroller({ size: 324 });
  const all = await marks();
  expect(all).toHaveLength(3);
  const motion = all.find((one) => one.dataset.kind === 'motion');
  // Ten minutes: 50 px, 12 of room, the 44 px target centred on it.
  expect(motion).toHaveStyle({ top: '40px' });
  expect(motion?.style.right).toBe('');
  expect(motion).not.toHaveAttribute('data-horizontal');
  for (const one of all) expect(one).toHaveStyle({ width: '44px', height: '44px' });
});

/** The scale as the gesture tests have it: 624 high from y = 0, 12 of room, 6 seconds a pixel. */
function rects() {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 100,
    bottom: 624,
    width: 100,
    height: 624,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
}
const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;
const motionMark = async () =>
  (await marks()).find((one) => one.dataset.kind === 'motion') as HTMLElement;
const topOf = () => Number(slider().getAttribute('data-top'));
const spanOf = () => Number(slider().getAttribute('data-span'));

test('A_pan_that_starts_on_a_mark_moves_the_scale_and_opens_no_popover', async () => {
  scroller();
  const mark = await motionMark();
  rects();
  const before = topOf();
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientX: 90 };
  fireEvent.pointerDown(mark, { ...mouse, clientY: y(10) });
  fireEvent.pointerMove(mark, { ...mouse, clientY: y(0) });
  // The finger went up ten minutes of scale: the window shows ten minutes more of the past.
  expect(topOf()).toBe(before - 10 * MINUTE);
  fireEvent.pointerUp(mark, { ...mouse, clientY: y(0) });
  fireEvent.click(mark, { detail: 1 });
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('A_pinch_with_one_finger_on_a_mark_zooms', async () => {
  scroller();
  const mark = await motionMark();
  rects();
  const before = spanOf();
  const touch = { pointerType: 'touch', clientX: 90 };
  fireEvent.pointerDown(mark, { pointerId: 1, ...touch, clientY: y(20) });
  fireEvent.pointerDown(slider(), { pointerId: 2, ...touch, clientY: y(40) });
  fireEvent.pointerMove(mark, { pointerId: 1, ...touch, clientY: y(20) - 100 });
  fireEvent.pointerMove(slider(), { pointerId: 2, ...touch, clientY: y(40) + 100 });
  expect(spanOf()).toBeLessThan(before);
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  fireEvent.pointerUp(mark, { pointerId: 1, pointerType: 'touch' });
  fireEvent.click(mark, { detail: 1 });
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('The_wheel_over_a_mark_pans_and_with_Ctrl_zooms_like_the_scale', async () => {
  scroller();
  const mark = await motionMark();
  rects();
  const before = topOf();
  // The wheel is the scale's, not the page's, over a mark as well.
  expect(fireEvent.wheel(mark, { deltaY: 100 })).toBe(false);
  expect(topOf()).toBeLessThan(before);
  const span = spanOf();
  fireEvent.wheel(mark, { deltaY: -100, ctrlKey: true, clientY: y(30) });
  expect(spanOf()).toBeLessThan(span);
});

test('A_tap_on_a_mark_opens_it_and_seeks_nowhere', async () => {
  const { onPlayAt } = scroller();
  const mark = await motionMark();
  rects();
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientX: 90, clientY: y(10) };
  fireEvent.pointerDown(mark, mouse);
  fireEvent.pointerUp(mark, mouse);
  fireEvent.click(mark, { detail: 1 });
  expect(screen.getByRole('dialog', { name: 'Camera event' })).toBeInTheDocument();
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('A_touch_pan_from_a_mark_goes_on_when_the_mark_loses_the_pointer_to_the_scale', async () => {
  scroller();
  const mark = await motionMark();
  rects();
  const touch = { pointerId: 1, pointerType: 'touch', clientX: 90 };
  fireEvent.pointerDown(mark, { ...touch, clientY: y(10) });
  fireEvent.pointerMove(mark, { ...touch, clientY: y(5) });
  const first = topOf();
  expect(first).toBeLessThan(NOW);
  // The scale takes the pointer from the mark it pressed: the mark's loss is not the pan's end.
  fireEvent.lostPointerCapture(mark, { pointerId: 1 });
  fireEvent.pointerMove(slider(), { ...touch, clientY: y(0) });
  expect(topOf()).toBeLessThan(first);
  fireEvent.pointerUp(slider(), { ...touch, clientY: y(0) });
  fireEvent.click(mark, { detail: 1 });
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('The_click_of_a_key_on_a_mark_is_never_swallowed_after_a_gesture', async () => {
  scroller();
  const mark = await motionMark();
  rects();
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientX: 90 };
  fireEvent.pointerDown(mark, { ...mouse, clientY: y(10) });
  fireEvent.pointerMove(mark, { ...mouse, clientY: y(0) });
  fireEvent.pointerUp(mark, { ...mouse, clientY: y(0) });
  // A key has no pointer: Enter opens the mark whatever came before.
  fireEvent.click(mark, { detail: 0 });
  expect(screen.getByRole('dialog', { name: 'Camera event' })).toBeInTheDocument();
});

test('The_playhead_handle_wins_over_a_mark_lying_over_it', async () => {
  const time = new TimeCell();
  time.set(NOW - 10 * MINUTE);
  const { onPlayAt } = scroller({ props: { playback: { time, at: NOW - 10 * MINUTE } } });
  // The motion mark is at ten minutes ago, where the handle is.
  const mark = await motionMark();
  rects();
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientX: 90 };
  fireEvent.pointerDown(mark, { ...mouse, clientY: y(10) });
  fireEvent.pointerMove(mark, { ...mouse, clientY: y(20) });
  // The marker follows the pointer to twenty minutes ago; the window did not move.
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 20 * MINUTE));
  fireEvent.pointerUp(mark, { ...mouse, clientY: y(20) });
  fireEvent.click(mark, { detail: 1 });
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 20 * MINUTE);
  expect(screen.queryByRole('dialog')).toBeNull();
});

/** Opens the scale out to twelve hours, and back. */
const zoomOut = async () => {
  for (let step = 0; step < 3; step += 1) {
    await userEvent.click(screen.getByRole('button', { name: 'Zoom out' }));
  }
};
const zoomIn = async () => {
  for (let step = 0; step < 3; step += 1) {
    await userEvent.click(screen.getByRole('button', { name: 'Zoom in' }));
  }
};
const face = () => screen.queryAllByRole('button', { name: /^Face, / });
const far = event('far', {
  kind: 'face',
  start: new Date(NOW - 5 * HOUR).toISOString(),
  end: new Date(NOW - 5 * HOUR + MINUTE).toISOString(),
});

test('A_socket_event_far_from_the_view_is_kept_for_a_minute_and_then_pruned', async () => {
  const { sockets } = scroller();
  await marks();
  // The first event is the first look through; the far one comes inside the minute: it stays.
  say(sockets, event('near-1'));
  say(sockets, far);
  await zoomOut();
  expect(face()).toHaveLength(1);
  await zoomIn();
  // A minute on, the next event looks through again, and the far one is gone.
  vi.setSystemTime(NOW + 61_000);
  say(sockets, event('near-2'));
  await zoomOut();
  expect(face()).toHaveLength(0);
}, 20_000);

test('A_socket_event_far_from_the_view_is_pruned_at_once_when_there_are_more_than_the_marks_hold', async () => {
  const { sockets } = scroller();
  await marks();
  say(sockets, event('near-1'));
  say(sockets, far);
  act(() => {
    for (let at = 0; at < 2001; at += 1) {
      sockets.opened[0]?.text({
        type: 'event',
        event: event(`flood-${String(at)}`, {
          start: new Date(NOW - 1000 - at).toISOString(),
          end: new Date(NOW - at).toISOString(),
        }),
      });
    }
  });
  await zoomOut();
  expect(face()).toHaveLength(0);
}, 30_000);

// ---------- The gap chip beside the marks ----------

function inGap() {
  const time = new TimeCell();
  const at = NOW - 20 * MINUTE;
  time.set(at);
  const onJump = vi.fn();
  return {
    onJump,
    props: {
      playback: { time, at },
      neighbours: {
        inGap: true,
        next: NOW - 10 * MINUTE,
        previous: null,
        previousEnd: null,
      },
      onJump,
    } satisfies Partial<TimeScrollerProps>,
  };
}

test('The_gap_chip_is_compact_keeps_clear_of_the_marks_column_and_names_the_gap', async () => {
  const { props } = inGap();
  scroller({ props });
  await marks();

  const chip = screen.getByTestId('gap-chip');
  expect(chip).toHaveTextContent(/^next \d{1,2}:\d{2} [AP]M$/);
  expect(chip).toHaveAttribute(
    'aria-label',
    expect.stringMatching(/^No footage, next \d{1,2}:\d{2} [AP]M$/),
  );
  // The marks' column is the scale's edge: the chip says so, and the stylesheet keeps it clear.
  expect(chip).toHaveAttribute('data-marks');
});

test('A_press_on_the_gap_chip_is_not_a_gesture_of_the_scale_that_holds_the_marks', async () => {
  const { props, onJump } = inGap();
  const { onPlayAt } = scroller({ props });
  await marks();
  rects();

  const chip = screen.getByTestId('gap-chip');
  // The host owns the pointer here: without the chip stopping it, a press and release would be
  // a tap on the scale, which picks a moment.
  fireEvent.pointerDown(chip, { pointerId: 1, pointerType: 'mouse', button: 0, clientY: y(15) });
  fireEvent.pointerUp(chip, { pointerId: 1, pointerType: 'mouse', button: 0, clientY: y(15) });
  expect(onPlayAt).not.toHaveBeenCalled();

  await userEvent.click(chip);
  expect(onJump).toHaveBeenCalledExactlyOnceWith(NOW - 10 * MINUTE);
});

test('A_mark_in_the_chips_band_still_opens_and_does_not_jump', async () => {
  const { props, onJump } = inGap();
  const { sockets } = scroller({ props });
  await marks();
  say(
    sockets,
    event('offline', { kind: 'tamper', start: new Date(NOW - 18 * MINUTE).toISOString() }),
  );

  const mark = screen
    .getAllByTestId('event-mark')
    .find((one) => one.getAttribute('data-kind') === 'tamper');
  await userEvent.click(mark as HTMLElement);
  expect(screen.getByRole('dialog')).toBeInTheDocument();
  expect(onJump).not.toHaveBeenCalled();
});

test('A_wheel_over_the_gap_chip_still_scrolls_the_scale', async () => {
  const { props } = inGap();
  scroller({ props });
  await marks();
  rects();
  const before = topOf();

  fireEvent.wheel(screen.getByTestId('gap-chip'), { deltaY: 200 });

  expect(topOf()).toBeLessThan(before);
});

test('A_press_on_Play_from_here_below_the_mark_plays_the_event_and_not_the_time_under_the_button', async () => {
  // The popover is a portal, but React hands its pointer events to the scale's host all the same:
  // the press was read as a tap on the scale at the button's height, earlier than the event.
  const { onPlayAt } = scroller();
  const mark = await motionMark();
  rects();
  await userEvent.click(mark);
  const dialog = screen.getByRole('dialog', { name: 'Camera event' });
  const startMs = Date.parse(dialog.querySelector('time')?.getAttribute('datetime') ?? '');
  const play = within(dialog).getByRole('button', { name: 'Play from here' });
  const mouse = { pointerId: 7, pointerType: 'mouse', button: 0, clientX: 90, clientY: y(25) };
  fireEvent.pointerDown(play, mouse);
  fireEvent.pointerUp(play, mouse);
  fireEvent.click(play, { detail: 1 });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(playFromMs(startMs));
});

test('The_popover_of_a_camera_whose_clock_is_far_off_says_so', async () => {
  // The mocked box: the yard camera is 12.4 s ahead, the gate camera 0.3 s.
  scroller({
    props: { deviceId: 'yard', cameraName: 'Yard' },
    answer: () => json({ items: [event('y1', { cameraId: 'yard', kind: 'motion' })] }),
  });
  await userEvent.click((await marks())[0] as HTMLElement);
  const dialog = screen.getByRole('dialog', { name: 'Camera event' });
  expect(
    await within(dialog).findByText("Camera clock is 12 s ahead: the times here are the server's."),
  ).toBeInTheDocument();
});

test('The_popover_of_a_camera_in_sync_says_nothing_of_its_clock', async () => {
  scroller();
  await userEvent.click(await motionMark());
  const dialog = screen.getByRole('dialog', { name: 'Camera event' });
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(within(dialog).queryByText(/Camera clock is/)).toBeNull();
});

test('The_built_in_lead_in_is_two_seconds_and_a_clip_keeps_its_own_pre_roll', () => {
  // Opening an event plays 2 s before it (playback.event_lead_in's default since 2026-11-18, was 3 s); a clip's range keeps the 5 s pre-roll.
  expect(EVENT_LEAD_IN_MS).toBe(2_000);
  expect(PREROLL_MS).toBe(5_000);
});

/** The strip of event pictures: always open beside the standing scale, with no toggle. */
async function openStrip() {
  expect(screen.queryByRole('button', { name: /event pictures/ })).toBeNull();
  return screen.findByTestId('event-strip');
}

test('The_wheel_over_the_picture_strip_pans_and_with_Ctrl_zooms_like_the_scale', async () => {
  scroller();
  await motionMark();
  const pictures = await openStrip();
  rects();
  const before = topOf();
  // The wheel over the pictures is the scale's, not the page's.
  expect(fireEvent.wheel(pictures, { deltaY: 100 })).toBe(false);
  expect(topOf()).toBeLessThan(before);
  const span = spanOf();
  fireEvent.wheel(pictures, { deltaY: -100, ctrlKey: true, clientY: y(30) });
  expect(spanOf()).toBeLessThan(span);
});

test('A_drag_over_the_picture_strip_pans_the_scale_and_plays_no_picture', async () => {
  const { onPlayAt } = scroller();
  await motionMark();
  await openStrip();
  const [thumb] = await screen.findAllByTestId('event-thumb');
  if (!thumb) throw new Error('no picture');
  rects();
  const before = topOf();
  const touch = { pointerId: 1, pointerType: 'touch', clientX: 140 };
  fireEvent.pointerDown(thumb, { ...touch, clientY: y(10) });
  fireEvent.pointerMove(thumb, { ...touch, clientY: y(0) });
  expect(topOf()).toBe(before - 10 * MINUTE);
  fireEvent.pointerUp(thumb, { ...touch, clientY: y(0) });
  fireEvent.click(thumb, { detail: 1 });
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('A_click_on_a_picture_of_the_strip_still_plays_its_event', async () => {
  const { onPlayAt } = scroller();
  await motionMark();
  await openStrip();
  const [thumb] = await screen.findAllByTestId('event-thumb');
  if (!thumb) throw new Error('no picture');
  rects();
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientX: 140, clientY: y(10) };
  fireEvent.pointerDown(thumb, mouse);
  fireEvent.pointerUp(thumb, mouse);
  fireEvent.click(thumb, { detail: 1 });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
});

test('While_the_events_of_the_view_are_on_their_way_the_marks_lane_is_a_skeleton_and_it_goes_when_they_come', async () => {
  let release: () => void = () => undefined;
  const hold = new Promise<void>((resolve) => {
    release = resolve;
  });
  scroller({ hold });
  const layer = await screen.findByTestId('event-marks');

  // The whole hour shown is waiting: one lane along the scale, from its room at the top.
  const lane = await within(layer).findByTestId('skeleton-bone');
  expect(lane).toHaveAttribute('aria-hidden', 'true');
  expect(lane).toHaveStyle({ top: '12px', height: '600px' });

  await act(async () => {
    release();
    await hold;
  });
  await marks();
  await waitFor(() => {
    expect(within(layer).queryByTestId('skeleton-bone')).toBeNull();
  });
});

// ---------- The events window stays open while the scale follows by itself ----------

/** Two events a minute apart, a few minutes ago: one fold of two at an hour's zoom. */
const pair = () =>
  json({
    items: [
      event('newer', { kind: 'vehicle', start: new Date(NOW - 4 * MINUTE).toISOString() }),
      event('older', { kind: 'motion', start: new Date(NOW - 5 * MINUTE).toISOString() }),
    ],
  });
const foldMark = () => screen.findByRole('button', { name: /^2 events: / });

test('The_events_window_stays_open_while_a_recording_near_now_plays_and_the_scale_follows_it', async () => {
  // The clock ticks: the scroller's now moves each second, as in the app.
  vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] });
  vi.setSystemTime(NOW);
  const time = new TimeCell();
  // A minute behind now: inside the margin at the top, so the scale keeps the playhead in view.
  time.set(NOW - MINUTE);
  scroller({ answer: pair, props: { playback: { time, at: NOW - MINUTE } } });
  fireEvent.click(await foldMark());
  expect(screen.getByRole('dialog', { name: '2 camera events' })).toBeInTheDocument();

  for (let second = 1; second <= 10; second += 1) {
    act(() => {
      vi.advanceTimersByTime(1000);
      time.set(NOW - MINUTE + second * 1000);
    });
  }
  expect(screen.getByRole('dialog', { name: '2 camera events' })).toBeInTheDocument();
});

test('The_events_window_grows_with_a_new_event_of_its_fold_and_its_mark_still_closes_it', async () => {
  const { sockets } = scroller({ answer: pair });
  fireEvent.click(await foldMark());
  // A newer event joins the fold: the mark is redrawn under a new key.
  say(sockets, event('newest', { kind: 'face', start: new Date(NOW - 3 * MINUTE).toISOString() }));
  const dialog = screen.getByRole('dialog', { name: '3 camera events' });
  expect(within(dialog).getAllByRole('button', { name: 'Play from here' })).toHaveLength(3);
  const mark = screen.getByRole('button', { name: /^3 events: / });
  expect(mark).toHaveAttribute('aria-expanded', 'true');
  // Pressed again, it closes the window.
  await userEvent.click(mark);
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('The_events_window_closes_each_time_the_scale_is_moved_by_hand', async () => {
  scroller({ answer: pair });
  rects();
  for (let time = 0; time < 2; time += 1) {
    fireEvent.click(await foldMark());
    expect(screen.getByRole('dialog', { name: '2 camera events' })).toBeInTheDocument();
    // The wheel, in the same second as the last one: still a move by hand.
    fireEvent.wheel(slider(), { deltaY: 10 });
    expect(screen.queryByRole('dialog')).toBeNull();
  }
});

/** A phone's head row: the event chips, the calendar, Live and the zoom, above the scale. */
const phoneHead = () => screen.getByRole('toolbar', { name: 'Timeline' });

/** Three persons, two vehicles and a tamper: the kinds by how often they come. */
function busyCamera() {
  const at = (minutes: number) => new Date(NOW - minutes * MINUTE).toISOString();
  return () =>
    json({
      items: [
        event('p1', { start: at(5) }),
        event('p2', { start: at(15) }),
        event('p3', { source: 'server_analytics', start: at(25) }),
        event('v1', { kind: 'vehicle', start: at(10) }),
        event('v2', { kind: 'vehicle', start: at(20) }),
        event('t1', { source: 'onvif_profile_t', kind: 'tamper', start: at(30) }),
      ],
    });
}

test('On_a_phone_the_head_row_has_All_then_a_chip_per_kind_with_events_most_frequent_first_and_the_filter_last', async () => {
  scroller({ answer: busyCamera(), props: { phone: true } });
  await waitFor(async () => {
    expect(await marks()).toHaveLength(6);
  });
  const row = phoneHead();
  const chips = within(row)
    .getAllByRole('button')
    .filter((one) => one.hasAttribute('aria-pressed'))
    .map((one) => one.getAttribute('aria-label') ?? one.textContent);
  expect(chips.slice(0, 4)).toEqual(['All', 'Person', 'Vehicle', 'Tamper']);
  expect(within(row).getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'true');
  // The whole filter is the chips' last: every kind, and the camera's and Bullseye's apart.
  expect(within(row).getByRole('button', { name: 'Event marks' })).toBeInTheDocument();
  // The filter is in one place only.
  expect(screen.getAllByRole('button', { name: /^Event marks/ })).toHaveLength(1);
});

test('On_a_phone_a_kind_chip_shows_that_kind_alone_and_All_shows_every_kind_again', async () => {
  scroller({ answer: busyCamera(), props: { phone: true } });
  await waitFor(async () => {
    expect(await marks()).toHaveLength(6);
  });
  const kinds = () =>
    [...new Set(screen.queryAllByTestId('event-mark').map((one) => one.dataset.kind))].sort();
  const row = phoneHead();
  fireEvent.click(within(row).getByRole('button', { name: 'Person' }));
  // Every person, from the camera and from Bullseye; nothing else.
  expect(kinds()).toEqual(['person']);
  expect(within(row).getByRole('button', { name: 'Person' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  expect(within(row).getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'false');
  expect(within(row).getByRole('button', { name: 'Vehicle' })).toHaveAttribute(
    'aria-pressed',
    'false',
  );
  // A second kind joins the first.
  fireEvent.click(within(row).getByRole('button', { name: 'Vehicle' }));
  expect(kinds()).toEqual(['person', 'vehicle']);
  // Both off again: nothing is left picked, so every kind shows.
  fireEvent.click(within(row).getByRole('button', { name: 'Person' }));
  fireEvent.click(within(row).getByRole('button', { name: 'Vehicle' }));
  expect(kinds()).toEqual(['person', 'tamper', 'vehicle']);
  expect(within(row).getByRole('button', { name: 'All' })).toHaveAttribute('aria-pressed', 'true');
  // All undoes the filter's own hiding too.
  fireEvent.click(within(row).getByRole('button', { name: 'Tamper' }));
  expect(kinds()).toEqual(['tamper']);
  fireEvent.click(within(row).getByRole('button', { name: 'All' }));
  expect(kinds()).toEqual(['person', 'tamper', 'vehicle']);
});

test('Off_a_phone_there_are_no_kind_chips', async () => {
  scroller({ answer: busyCamera() });
  await waitFor(async () => {
    expect(await marks()).toHaveLength(6);
  });
  expect(screen.queryByRole('toolbar', { name: 'Timeline' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'All' })).toBeNull();
});
