import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { TimeScroller, type TimeScrollerProps } from '../TimeScroller';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

/** The scale of an hour is 600 pixels: ten pixels a minute, from the top (now), 12 pixels of room. */
function scroller(props: Partial<TimeScrollerProps> = {}) {
  const onPlayAt = vi.fn();
  const sockets = fakeSockets();
  const view = render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <LiveSocketContext value={sockets.create}>
        <TimeScroller
          deviceId="front-gate"
          eventMarks
          cameraName="Front Gate"
          onPlayAt={onPlayAt}
          onLive={vi.fn()}
          {...props}
        />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { ...view, onPlayAt, sockets };
}

const marks = () => screen.findAllByTestId('event-mark');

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
    cameraId: 'front-gate',
    severity: 'info',
    start: new Date(NOW - 5 * MINUTE).toISOString(),
    end: null,
    message: 'Front Gate: person',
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

test('An_open_event_says_happening_now', async () => {
  scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  expect(tamper).toBeDefined();
  await userEvent.click(tamper as HTMLElement);
  const popover = screen.getByRole('dialog', { name: 'Camera event' });
  expect(within(popover).getByText('Happening now')).toBeInTheDocument();
  expect(within(popover).getByText('Camera alarms')).toBeInTheDocument();
  expect(within(popover).getByText('Tamper')).toBeInTheDocument();
  expect(within(popover).getByText('Front Gate')).toBeInTheDocument();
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
  // The source reads without colour: analytics are filled, the camera's basic alarms outlined.
  expect(person?.querySelector('svg')).toHaveAttribute('data-fill', 'filled');
  expect(motion?.querySelector('svg')).toHaveAttribute('data-fill', 'outlined');
  // Plain motion is small and muted.
  expect(motion).toHaveAttribute('data-quiet');
});

test('Marks_in_a_small_range_fold_into_one_with_a_count_and_the_popover_lists_each_source_and_kind', async () => {
  // A day on the scale: the events of the last two hours are within a few pixels of each other.
  scroller({ zoom: 7 });
  const fold = (await marks()).find((one) => one.hasAttribute('data-count'));
  expect(fold).toBeDefined();
  expect(fold).toHaveAttribute('data-count', '4');
  expect(fold?.getAttribute('aria-label')).toBe('4 events: 3 Camera alarms, 1 Camera analytics');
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
  const { sockets } = scroller();
  const before = (await marks()).length;
  say(sockets, event('live-1', { start: new Date(NOW - 30 * MINUTE).toISOString(), end: null }));
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before + 1);
  // Another camera's event is not drawn here.
  say(
    sockets,
    event('other', { cameraId: 'yard', start: new Date(NOW - 35 * MINUTE).toISOString() }),
  );
  expect(screen.getAllByTestId('event-mark')).toHaveLength(before + 1);
});

test('Play_from_here_moves_the_player_to_the_start', async () => {
  const { onPlayAt } = scroller();
  const tamper = (await marks()).find((one) => one.getAttribute('data-kind') === 'tamper');
  await userEvent.click(tamper as HTMLElement);
  await userEvent.click(screen.getByRole('button', { name: 'Play from here' }));
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 45 * MINUTE);
  expect(screen.queryByRole('dialog')).toBeNull();
});
