import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import type { Health, StreamEstimate } from '../api/types';
import { applyThemeChoice } from '../theme';
import { openSpaceSplit } from '../test/spaceSplit';
import { Settings } from './Settings';
import { EVENT_TARGET_ALERT, eventShortfall } from './settings/RetentionEvents';
import {
  eventCost,
  eventCostText,
  shareCaps,
  type EventChoice,
  type RetentionContext,
} from './settings/eventCost';

/*
 * Event footage: its share by default (the Standard preset), off, fixed days per quality or a share of the space, with the
 * quality and its split, on the global page and in a camera's panel, under both strategies. The grid's
 * event cells write the mode, the days and the quality (retention grid plan, Task 6); the share's
 * percent and split are under Space split; what a choice costs is worked out below.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

afterEach(() => {
  applyThemeChoice('system');
});

function renderSettings(box: MockControlPlane = createMockControlPlane()) {
  const calls: string[] = [];
  const fetch: Fetch = (input, init) => {
    calls.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`.trim(),
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { calls };
}

const retention = async () =>
  openSpaceSplit(await screen.findByRole('form', { name: 'Retention' }));
/** The grid's event cells write the mode, the event days and the quality (retention grid plan, Task 6). */
const eventCell = (form: HTMLElement, quality: 'high' | 'low') =>
  within(form).getByRole('button', { name: new RegExp(`^Events, ${quality} quality`) });
/** The phone's sheet comes in with a transition that jsdom never ends. */
const sheetUser = () => userEvent.setup({ pointerEventsCheck: 0 });

/** Opens an event cell's editor and picks its rule. */
async function setEventRule(
  user: ReturnType<typeof userEvent.setup>,
  form: HTMLElement,
  quality: 'high' | 'low',
  rule: 'As space allows' | 'Up to' | 'Same as continuous',
) {
  await user.click(eventCell(form, quality));
  const dialog = screen.getByRole('dialog');
  await user.click(
    within(within(dialog).getByRole('radiogroup', { name: 'Rule' })).getByRole('radio', {
      name: rule,
    }),
  );
  await user.keyboard('{Escape}');
}

/** The values a PATCH of these settings carried, read from the calls. */
function patched(calls: string[], target: string): Record<string, unknown> | undefined {
  const call = calls.find((each) => each.startsWith(`PATCH ${target} `));
  if (!call) return undefined;
  return (JSON.parse(call.slice(`PATCH ${target} `.length)) as { values?: Record<string, unknown> })
    .values;
}

test('event footage is kept by its share by default: both event cells read As space allows', async () => {
  renderSettings();
  const form = await retention();

  expect(eventCell(form, 'high')).toHaveAccessibleName(/^Events, high quality: As space allows/);
  expect(eventCell(form, 'low')).toHaveAccessibleName(/^Events, low quality: As space allows/);
  // The mode, its days and its quality are the grid's now.
  expect(within(form).queryByRole('radiogroup', { name: 'Event footage mode' })).toBeNull();
  expect(within(form).queryByRole('radiogroup', { name: 'Event quality' })).toBeNull();
  expect(within(form).queryByRole('spinbutton', { name: 'High-quality event days' })).toBeNull();
});

test('under fixed days an event cell Up to writes the days mode, its quality and its days', async () => {
  const user = sheetUser();
  const { calls } = renderSettings(
    createMockControlPlane(Date.now(), { retentionStrategy: 'days', eventMode: 'off' }),
  );
  const form = await retention();

  // An event cell turns to Up to a week; the low quality stays Same as continuous.
  await setEventRule(user, form, 'high', 'Up to');
  expect(eventCell(form, 'high')).toHaveTextContent('Up to 7 days');

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await within(form).findByRole('group', { name: 'Kept footage' });
  expect(patched(calls, 'api/v1/settings')).toEqual({
    'retention.event_mode': 'days',
    'retention.event_quality': 'hq',
    'retention.event_hq_days': 7,
  });
});

test('As space allows on both event cells is the share: its percent and its split are under Space split', async () => {
  const user = sheetUser();
  const { calls } = renderSettings(createMockControlPlane(Date.now(), { eventMode: 'off' }));
  const form = await retention();

  await setEventRule(user, form, 'high', 'As space allows');
  await setEventRule(user, form, 'low', 'As space allows');
  openSpaceSplit(form);

  expect(within(form).getByRole('spinbutton', { name: 'Events share' })).toHaveValue(20);
  const same = within(form).getByRole('checkbox', { name: 'Same as the camera' });
  expect(same).toBeChecked();
  expect(
    within(form).getByText('As the camera: same days, by days, 30% high quality'),
  ).toBeVisible();

  await user.click(same);
  const part = within(form).getByRole('spinbutton', { name: 'High-quality part' });
  expect(part).toHaveValue(30);
  await user.clear(part);
  await user.type(part, '60');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await within(form).findByRole('group', { name: 'Kept footage' });

  expect(patched(calls, 'api/v1/settings')).toEqual({
    'retention.event_mode': 'share',
    'retention.event_quality_own': true,
    'retention.event_hq_share': 60,
  });
});

/** The tip an (i) button describes itself by. */
function tipOf(button: HTMLElement): HTMLElement {
  const tip = document.getElementById(button.getAttribute('aria-describedby') ?? '');
  if (!tip) throw new Error('no tip');
  return tip;
}

test('the Events share and the Events (i) say events stay at most as long as the event log, its live days linked to System', async () => {
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({ values: { 'logs.event_days': 45 } });
  renderSettings(box);
  const form = openSpaceSplit(await retention());
  const line = 'At most as long as Keep events for (45 days), under System.';

  for (const name of ['More about Events share', 'More about Events']) {
    const tip = tipOf(within(form).getByRole('button', { name }));
    const said = within(tip).getByText(
      (_, element) => element?.tagName === 'P' && element.textContent === line,
    );
    expect(
      within(said).getByRole('link', { name: 'Keep events for', hidden: true }),
    ).toHaveAttribute('href', expect.stringMatching(/settings\/system$/) as string);
  }
});

test('with an age limit the age limit bounds event footage, so there is no event log line', async () => {
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.max_days': 60 },
  });
  renderSettings(box);
  const form = openSpaceSplit(await retention());

  for (const name of ['More about Events share', 'More about Events']) {
    const tip = tipOf(within(form).getByRole('button', { name }));
    expect(tip).toHaveTextContent(/space/);
    expect(within(tip).queryByText(/^At most as long as/)).toBeNull();
  }
});

test('a share out of range is refused at the field', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.event_mode': 'share' },
  });
  renderSettings(box);
  const form = await retention();
  const share = within(form).getByRole('spinbutton', { name: 'Events share' });

  await user.clear(share);
  await user.type(share, '95');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText('Must be between 1 and 90 percent.')).toBeInTheDocument();
});

test('a camera keeps its own event footage from its panel', async () => {
  const user = sheetUser();
  const { calls } = renderSettings(createMockControlPlane(Date.now(), { eventMode: 'off' }));
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = openSpaceSplit(await within(panel).findByRole('form', { name: 'Gate settings' }));

  await setEventRule(user, form, 'high', 'As space allows');
  expect(eventCell(form, 'high')).toHaveTextContent('As space allows');
  await user.click(within(panel).getByRole('button', { name: 'Save' }));
  await within(form).findByRole('group', { name: 'Kept footage' });

  expect(patched(calls, 'api/v1/devices/gate/settings')).toEqual({
    'retention.event_mode': 'share',
    'retention.event_quality': 'hq',
  });
});

test('under fixed days the event cells are there too, Same as continuous while the mode is off', async () => {
  renderSettings(
    createMockControlPlane(Date.now(), { retentionStrategy: 'days', eventMode: 'off' }),
  );
  const form = await retention();

  expect(eventCell(form, 'high')).toHaveTextContent('Same as continuous');
  expect(eventCell(form, 'low')).toHaveTextContent('Same as continuous');
  expect(within(form).queryByRole('radiogroup', { name: 'Event footage mode' })).toBeNull();
});

// ---------- The cost, worked out ----------

function must<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) throw new Error('missing');
  return value;
}

const stream = (
  role: 'main' | 'sub',
  bytesPerDay: number,
  budgetBytes: number,
  eventBytesPerDay: number,
  usedBytes = budgetBytes,
): StreamEstimate => ({
  cameraId: 'gate',
  stream: role,
  budgetBytes,
  usedBytes,
  bytesPerDay,
  estimatedDays: budgetBytes / bytesPerDay,
  oldest: null,
  settled: false,
  eventBytesPerDay,
});

const choice = (overrides: Partial<EventChoice>): EventChoice => ({
  mode: 'off',
  hqDays: 30,
  lqDays: 30,
  percent: 20,
  quality: 'split',
  own: false,
  hqShare: 30,
  ...overrides,
});

const automatic: RetentionContext = {
  strategy: 'space',
  mainDays: 0,
  subDays: 0,
  limitBytes: 0,
  maxDays: null,
};

test('under automatic retention days cost the regular footage of their own stream only past its history', () => {
  // Nine days of high quality; a tenth of it is event footage. Low quality holds thirty days.
  const streams = [stream('main', 100, 900, 10), stream('sub', 10, 300, 1)];

  const off = eventCost(streams, choice({}), automatic);
  expect(off?.main).toEqual({ regular: 9, regularOff: 9, events: 9 });
  expect(eventCostText(must(off))).toBe(
    'Event footage ages with the rest: high quality 9.0 days, low quality 30.0 days',
  );

  // Thirty days of events: 300 bytes of them, so the rest keeps (900 − 300) / 90 days of regular footage.
  const days = eventCost(streams, choice({ mode: 'days' }), automatic);
  expect(days?.main?.events).toBe(30);
  expect(days?.main?.regular).toBeCloseTo(600 / 90, 6);
  // The low quality's thirty days of events are within its history: they cost nothing.
  expect(days?.sub).toEqual({ regular: 30, regularOff: 30, events: 30 });
  expect(eventCostText(must(days))).toBe(
    'Regular footage: high quality 6.7 days (9.0 with the mode off), low quality 30.0 days. Event footage: high quality 30.0 days, low quality 30.0 days',
  );

  // Days within the history cost nothing; only the high quality kept leaves the low quality as it was.
  expect(eventCost(streams, choice({ mode: 'days', hqDays: 5 }), automatic)?.main).toEqual({
    regular: 9,
    regularOff: 9,
    events: 9,
  });
  expect(
    eventCost(streams, choice({ mode: 'days', quality: 'hq', lqDays: 90 }), automatic)?.sub,
  ).toEqual({
    regular: 30,
    regularOff: 30,
    events: 30,
  });
  // The age limit bounds both.
  expect(
    eventCost(streams, choice({ mode: 'days' }), { ...automatic, maxDays: 7 })?.main?.events,
  ).toBe(7);
});

test('a share holds the newest event footage up to its part of the space', () => {
  const streams = [stream('main', 100, 900, 10), stream('sub', 10, 300, 1)];

  // 20 % of the high quality's 900 bytes is 180, eighteen days of events at 10 a day.
  const share = eventCost(streams, choice({ mode: 'share' }), automatic);
  expect(share?.main?.events).toBeCloseTo(18, 6);
  expect(share?.main?.regular).toBeCloseTo((900 - 180) / 90, 6);

  expect(shareCaps(choice({ mode: 'share' }), 900, 300)).toEqual({ main: 180, sub: 60 });
  const own = shareCaps(choice({ mode: 'share', own: true, hqShare: 70 }), 900, 300);
  expect(own.main).toBeCloseTo(168, 6);
  expect(own.sub).toBeCloseTo(72, 6);
  expect(shareCaps(choice({ mode: 'share', quality: 'lq' }), 900, 300)).toEqual({
    main: 0,
    sub: 240,
  });
  expect(shareCaps(choice({ mode: 'days' }), 900, 300)).toEqual({ main: 0, sub: 0 });
});

test('under fixed days event days cost regular footage only when the space runs out', () => {
  const fixed: RetentionContext = {
    strategy: 'days',
    mainDays: 10,
    subDays: 30,
    limitBytes: 1_000_000,
    maxDays: null,
  };
  // 100 a day of high quality for ten days and 10 of low for thirty: 1 300 bytes, far below the limit.
  const roomy = [stream('main', 100, 0, 10, 1000), stream('sub', 10, 0, 1, 300)];
  const kept = eventCost(roomy, choice({ mode: 'days', hqDays: 60 }), fixed);
  expect(kept?.main).toEqual({ regular: 10, regularOff: 10, events: 60 });

  // A limit of 1 300 bytes: the 500 bytes the extra fifty days of events take come off every class, by the same fraction.
  const tight = eventCost(roomy, choice({ mode: 'days', hqDays: 60 }), {
    ...fixed,
    limitBytes: 1300,
  });
  expect(tight?.main?.regularOff).toBe(10);
  expect(tight?.main?.events).toBe(60);
  expect(tight?.main?.regular).toBeLessThan(10);
  const bytes =
    90 * must(tight?.main).regular +
    10 * Math.max(must(tight?.main).regular, 60) +
    9 * must(tight?.sub).regular +
    must(tight?.sub).events;
  expect(bytes).toBeCloseTo(1300, 3);

  // A share keeps nothing past the days.
  expect(eventCost(roomy, choice({ mode: 'share', percent: 90 }), fixed)?.main?.events).toBe(10);
});

test('there is no cost without a measured rate', () => {
  expect(
    eventCost([{ ...stream('main', 100, 900, 10), bytesPerDay: null }], choice({}), automatic),
  ).toBeNull();
});

test('the shortfall is the media core own words, on the camera it is about', () => {
  const alert = {
    kind: EVENT_TARGET_ALERT,
    severity: 'warning' as const,
    message:
      'Event footage target not met: high quality about 4.5 days of the 7 asked, 2.5 days short.',
    cameraId: 'gate',
    since: '2026-11-02T12:00:00Z',
  };
  const health = (alerts: Health['alerts']) => ({ alerts }) as unknown as Health;

  expect(eventShortfall(health([alert]), 'gate')).toBe(alert.message);
  expect(eventShortfall(health([alert]), 'yard')).toBeNull();
  expect(eventShortfall(health([alert, { ...alert, cameraId: 'yard' }]))).toBe(
    'Event footage target not met on 2 cameras.',
  );
  expect(eventShortfall(null)).toBeNull();
});
