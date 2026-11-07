import { expect, test } from 'vitest';
import type { EventExplain, SavedFilter } from '../api/types';
import { explainLines, hoursRange } from './explainWords';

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
    },
  ],
  urgent: true,
  keepsFootage: false,
};

const names = {
  camera: (id: string) => (id === 'gate' ? 'Front gate' : id),
  zone: () => 'its zone',
};

test('each condition says yes or no, a stateful one counted at the time, then the notices and the verdict', () => {
  expect(explainLines(explain, names)).toEqual([
    'Camera Front gate: yes.',
    'Person at 60 % or more: yes (87%).',
    '18:00–07:00: yes.',
    'Car: no.',
    'Stays 30 s or more: counted at the time, not checked again.',
    'You were notified by Gate (revision 3), push.',
    'It was urgent in this filter.',
  ]);
});

test('a filter changed since says so first; a camera I may not see is counted, never named', () => {
  const lines = explainLines(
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
      urgent: false,
    },
    names,
  );
  expect(lines).toEqual([
    'Checked against the filter as it is now (revision 4).',
    "1 camera you can't see: no.",
    'No notice was sent for it.',
  ]);
  for (const line of lines) expect(line).not.toMatch(/·|; /);
});

test('someone else’s notice, and one that did not go, read as plain sentences', () => {
  const lines = explainLines(
    {
      ...explain,
      conditions: [],
      notices: [
        {
          ...sent,
          mine: false,
          userName: 'vic',
          filterName: null,
          result: 'failed',
          channel: 'email',
        },
      ],
      urgent: false,
      keepsFootage: true,
    },
    names,
  );
  expect(lines).toEqual([
    'The filter has no conditions: every event is in it.',
    'Email to vic by a removed filter (revision 3) was not sent (failed).',
    'Its footage is kept.',
  ]);
});

test('a filter this release cannot read says it lets nothing through', () => {
  const lines = explainLines(
    {
      ...explain,
      filter: { ...filter, conditions: null },
      conditions: [],
      notices: [],
      urgent: false,
    },
    names,
  );
  expect(lines).toEqual([
    'This release cannot read the filter: it lets no event through.',
    'No notice was sent for it.',
  ]);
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
