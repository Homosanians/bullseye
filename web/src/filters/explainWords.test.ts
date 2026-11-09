import { expect, test } from 'vitest';
import { isEventExplain } from '../api/shapes';
import type { EventExplain, SavedFilter } from '../api/types';
import {
  explainPanel,
  hoursRange,
  noticeReason,
  NOTICE_RESULT_WORDS,
  type ExplainedNotice,
} from './explainWords';

const NIGHT = '111111100000000000111111';

const filter: SavedFilter = {
  id: 'f-gate',
  name: 'Gate',
  visibility: 'public',
  builtIn: null,
  ownerUserId: null,
  createdBy: null,
  conditions: {
    version: 1,
    all: [
      { kind: 'camera', include: ['gate'], leaveOut: [] },
      { kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.6 },
      { kind: 'time', days: Array.from({ length: 7 }, () => NIGHT) },
      { kind: 'kind', include: ['car'], leaveOut: [] },
      { kind: 'dwell', zones: [{ name: 'Porch' }], seconds: 30 },
    ],
  },
  revision: 3,
  hiddenCameras: 0,
  created: '2026-11-01T08:00:00Z',
  updated: '2026-11-01T08:00:00Z',
};

const sent: EventExplain['notices'][number] = {
  at: '2026-11-06T19:00:00Z',
  mine: true,
  userName: 'admin',
  filterId: 'f-gate',
  filterName: 'Gate',
  filterRevision: 3,
  channel: 'push',
  level: 'important',
  result: 'sent',
  delivery: 'sent',
};

const explain: EventExplain = {
  eventId: 'e1',
  filter,
  revision: 3,
  asItIsNow: false,
  conditions: [
    { index: 0, kind: 'camera', state: 'matched' },
    { index: 1, kind: 'label', state: 'matched', score: 0.87 },
    { index: 2, kind: 'time', state: 'matched' },
    { index: 3, kind: 'kind', state: 'not_matched' },
    { index: 4, kind: 'dwell', state: 'counted_at_the_time' },
  ],
  notices: [
    {
      at: '2026-11-06T19:00:00Z',
      mine: true,
      userName: 'admin',
      filterId: 'f-gate',
      filterName: 'Gate',
      filterRevision: 3,
      channel: 'push',
      level: 'important',
      result: 'sent',
      delivery: 'sent',
    },
  ],
  urgency: 'critical',
  keepsFootage: false,
};

const names = {
  camera: (id: string) => (id === 'gate' ? 'Front gate' : id),
  zone: () => 'its zone',
};

test('each condition is a row: a tick, a cross or a clock, its name and what the event had', () => {
  const panel = explainPanel(explain, names);
  expect(panel.headline).toBe('Matches Gate');
  expect(panel.conditionsNote).toBeNull();
  expect(panel.conditions).toEqual([
    { mark: 'matched', label: 'Camera', value: 'Front gate' },
    { mark: 'matched', label: 'Person at 60% or more', value: '87%' },
    { mark: 'matched', label: 'Hours', value: '18:00–07:00' },
    { mark: 'not_matched', label: 'Car', value: '' },
    { mark: 'counted', label: 'Stays 30 s or more', value: 'Counted at the time' },
  ]);
  expect(panel.happened).toEqual([
    { mark: 'notified', label: 'Push to you', value: 'Sent' },
    { mark: 'critical', label: 'Urgency', value: 'Critical' },
  ]);
});

test('a zone row names the zones the object entered; footage kept is a row of its own', () => {
  const panel = explainPanel(
    {
      ...explain,
      filter: {
        ...filter,
        conditions: { version: 1, all: [{ kind: 'zone', include: [{ id: 'z1' }], leaveOut: [] }] },
      },
      conditions: [{ index: 0, kind: 'zone', state: 'matched', zonesEntered: ['Dune'] }],
      urgency: 'normal',
      keepsFootage: true,
    },
    names,
  );
  expect(panel.conditions).toEqual([{ mark: 'matched', label: 'In its zone', value: 'Dune' }]);
  expect(panel.happened.at(-1)).toEqual({
    mark: 'footage',
    label: 'Footage',
    value: 'Kept as event footage',
  });
});

test('a filter changed since says so under the link; a camera I may not see is counted, never named', () => {
  const panel = explainPanel(
    {
      ...explain,
      asItIsNow: true,
      revision: 4,
      filter: {
        ...filter,
        conditions: { version: 1, all: [{ kind: 'camera', include: [], leaveOut: [], hidden: 1 }] },
      },
      conditions: [{ index: 0, kind: 'camera', state: 'not_matched' }],
      notices: [],
      urgency: 'normal',
    },
    names,
  );
  expect(panel.headline).toBe('Matches Gate, checked against it as it is now');
  expect(panel.conditions).toEqual([
    { mark: 'not_matched', label: 'Camera', value: "1 camera you can't see" },
  ]);
  expect(panel.happened).toEqual([{ mark: 'not_notified', label: 'Notices', value: 'None sent' }]);
  const words = [
    panel.headline,
    ...[...panel.conditions, ...panel.happened].flatMap((row) => [row.label, row.value]),
  ];
  for (const word of words) expect(word).not.toMatch(/·|; |\(skipped\)|\(failed\)/);
});

test('every result the notice log keeps reads in plain words, never its code', () => {
  expect(Object.keys(NOTICE_RESULT_WORDS).sort()).toEqual(
    ['failed', 'pending', 'sending', 'sent', 'skipped'].sort(),
  );
  const reason = (result: string, delivery?: ExplainedNotice['delivery']) =>
    noticeReason({ ...sent, result, ...(delivery === undefined ? {} : { delivery }) });
  expect(reason('sent')).toBe('Sent');
  expect(reason('sending')).toBe('On its way');
  expect(reason('pending')).toBe('Not sent yet: it did not get through, it will be tried again');
  expect(reason('failed')).toBe('Not sent: it did not get through and will not be tried again');
  expect(reason('skipped')).toBe('Not sent: held back');
  expect(reason('something new')).toBe('Not sent');
  // What the delivery settings did comes first (the notice log's delivery, PR 158).
  expect(reason('skipped', 'paused')).toBe('Not sent: paused');
  expect(reason('skipped', 'held')).toBe('Not sent: quiet hours');
  expect(reason('sent', 'silent')).toBe('Sent silently: quiet hours');
  expect(reason('failed', 'silent')).toBe(
    'Not sent: it did not get through and will not be tried again',
  );
  expect(reason('sent', 'sent')).toBe('Sent');
});

test('a notice that went rings a bell, one that did not a bell off; another user is named, another filter too', () => {
  const panel = explainPanel(
    {
      ...explain,
      conditions: [],
      notices: [
        { ...sent, delivery: 'paused', result: 'skipped' },
        {
          ...sent,
          mine: false,
          userName: 'vic',
          filterId: 'f-old',
          filterName: null,
          result: 'failed',
          channel: 'email',
        },
        { ...sent, mine: false, userName: 'ann', result: 'sending' },
      ],
      urgency: 'normal',
    },
    names,
  );
  expect(panel.conditionsNote).toBe('The filter has no conditions: every event is in it.');
  expect(panel.happened).toEqual([
    { mark: 'not_notified', label: 'Push to you', value: 'Not sent: paused' },
    {
      mark: 'not_notified',
      label: 'E-mail to vic by a removed filter',
      value: 'Not sent: it did not get through and will not be tried again',
    },
    { mark: 'notified', label: 'Push to ann', value: 'On its way' },
  ]);
});

test('a held-back notice says what held it, with the numbers the box used then', () => {
  const held = (reason: ExplainedNotice['reason']) =>
    noticeReason({ ...sent, at: '2026-11-06T19:07:30Z', result: 'skipped', reason });
  const since = '2026-11-06T19:04:00Z';
  expect(held({ code: 'break', since, limit: 600 })).toBe(
    'Not sent: a push about this camera went 3 min ago (break between pushes)',
  );
  expect(held({ code: 'break', since: '2026-11-06T19:07:00Z', limit: 600 })).toBe(
    'Not sent: a push about this camera went under a minute ago (break between pushes)',
  );
  expect(held({ code: 'own_break', since, limit: 120 })).toBe(
    "Not sent: a push by this filter about this camera went 3 min ago (the filter's own break between pushes)",
  );
  expect(held({ code: 'window', since, limit: 300 })).toBe(
    'Not sent: the same kind of push about this camera went 3 min ago (at most one every 5 min)',
  );
  expect(held({ code: 'window', since, limit: 90 })).toBe(
    'Not sent: the same kind of push about this camera went 3 min ago (at most one every 90 s)',
  );
  expect(held({ code: 'hourly_cap', limit: 40 })).toBe(
    'Not sent: the hourly limit of 40 notices was reached',
  );
  expect(held({ code: 'retry_dropped' })).toBe(
    'Not sent: no longer wanted when it was tried again',
  );
  // An old row, or a reason a newer box added: held back, never its code.
  expect(held(undefined)).toBe('Not sent: held back');
  expect(held({ code: 'something_new' })).toBe('Not sent: held back');
  // A delivery a newer box added: not sent, never its code.
  expect(noticeReason({ ...sent, delivery: 'snoozed_by_module' })).toBe('Not sent');
  // Quiet hours and pause say themselves first.
  expect(noticeReason({ ...sent, result: 'skipped', delivery: 'held' })).toBe(
    'Not sent: quiet hours',
  );
});

test('a notice that reached no one names its person and why, never "No_channel"', () => {
  const unreached = {
    ...sent,
    channel: 'no_channel',
    result: 'no_channel',
    delivery: 'no_channel' as const,
  };
  const panel = explainPanel(
    {
      ...explain,
      conditions: [],
      notices: [
        { ...unreached, reason: { code: 'not_set_up' } },
        { ...unreached, mine: false, userName: 'inna', reason: { code: 'not_set_up' } },
        {
          ...unreached,
          mine: false,
          userName: 'polina',
          level: 'normal',
          reason: { code: 'channels_off' },
        },
        { ...unreached, mine: false, userName: 'old' },
      ],
      urgency: 'normal',
    },
    names,
  );
  expect(panel.happened).toEqual([
    {
      mark: 'not_notified',
      label: 'You',
      value: 'Not sent: no way to reach you (no phone or e-mail set up)',
    },
    {
      mark: 'not_notified',
      label: 'inna',
      value: 'Not sent: no way to reach them (no phone or e-mail set up)',
    },
    {
      mark: 'not_notified',
      label: 'polina',
      value: 'Not sent: no way to reach them (every channel is off for normal notices)',
    },
    { mark: 'not_notified', label: 'old', value: 'Not sent: no way to reach them' },
  ]);
  for (const row of panel.happened) expect(`${row.label} ${row.value}`).not.toMatch(/_/);
});

test('a channel this release does not know is a notice, and a missing condition is never its code', () => {
  const panel = explainPanel(
    {
      ...explain,
      conditions: [{ index: 9, kind: 'zone_enters', state: 'matched' }],
      notices: [{ ...sent, channel: 'some_module.sms' }],
      urgency: 'normal',
    },
    names,
  );
  expect(panel.happened[0]?.label).toBe('Notice to you');
  expect(panel.conditions[0]?.label).toBe('A condition');
});

test('an explain answer with a delivery or reason a newer box added is still read', () => {
  const newer = {
    ...explain,
    notices: [{ ...sent, delivery: 'snoozed_by_module', reason: { code: 'something_new' } }],
  };
  expect(isEventExplain(newer)).toBe(true);
  expect(explainPanel(newer, names).happened[0]?.value).toBe('Not sent');
});

test('a filter this release cannot read says it lets nothing through', () => {
  const panel = explainPanel(
    {
      ...explain,
      filter: { ...filter, conditions: null },
      conditions: [],
      notices: [],
      urgency: 'normal',
    },
    names,
  );
  expect(panel.conditionsNote).toBe(
    'This release cannot read the filter: it lets no event through.',
  );
  expect(panel.conditions).toEqual([]);
});

test('hours read as one range only when every day has the same single run', () => {
  expect(hoursRange(Array.from({ length: 7 }, () => NIGHT))).toBe('18:00–07:00');
  expect(hoursRange(Array.from({ length: 7 }, () => '000000001111111111000000'))).toBe(
    '08:00–18:00',
  );
  expect(hoursRange(Array.from({ length: 7 }, () => '1'.repeat(24)))).toBe('Any hour');
  expect(hoursRange([NIGHT, ...Array.from({ length: 6 }, () => '1'.repeat(24))])).toBeNull();
  expect(hoursRange(Array.from({ length: 7 }, () => '110000001111111111000000'))).toBeNull();
});

test("a filter in the cameras' own groups names its object once", () => {
  const person = { kind: 'label' as const, include: ['person'], leaveOut: [] };
  const grouped: EventExplain = {
    ...explain,
    filter: {
      ...filter,
      conditions: {
        version: 1,
        all: [
          {
            kind: 'any_of',
            groups: [
              [
                { kind: 'camera', include: ['gate'], leaveOut: [] },
                { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
                person,
              ],
            ],
          },
          person,
        ],
      },
    },
    conditions: [
      { index: 0, kind: 'any_of', state: 'matched' },
      { index: 1, kind: 'label', state: 'matched', score: 0.87 },
    ],
  };
  const panel = explainPanel(grouped, {
    camera: (id) => (id === 'gate' ? 'Gate' : id),
    zone: (id) => (id === 'z-drive' ? 'Dune' : id),
  });
  const said = panel.conditions.map((row) => row.label).join(' | ');
  expect(said.match(/person/gi)).toHaveLength(1);
  expect(panel.conditions[0]?.label).toBe('Gate, in the Dune zone');
});
