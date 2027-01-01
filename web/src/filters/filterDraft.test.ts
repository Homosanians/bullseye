import { expect, test } from 'vitest';
import type { FilterCondition, FilterConditions } from '../api/types';
import { conditionWords } from './conditionWords';
import {
  COUNTED_FROM_CREATION,
  errorsByPlace,
  hiddenWords,
  isFact,
  keptAsIs,
  leastScoreOf,
  namedIn,
  newFact,
  picksOf,
  sameConditions,
  timeOf,
  withLeastScore,
  withPicks,
  withSearch,
  withTime,
  withoutNamed,
} from './filterDraft';

const DOOR: FilterCondition[] = [
  { kind: 'camera', include: ['door'], leaveOut: [], hidden: 2 },
  { kind: 'label', include: ['person'], leaveOut: [], minConfidence: 0.6 },
  { kind: 'zone', include: [{ id: 'z-porch' }], leaveOut: [], wholeFrameWhenPtzAway: true },
  { kind: 'dwell', zones: [{ name: 'Porch' }], seconds: 10 },
  { kind: 'any_of', groups: [[{ kind: 'source', include: ['onvif_profile_m'], leaveOut: [] }]] },
  { kind: 'counted' },
];

test('the lists of camera, object, zone, source and kind are what the filter fields edit', () => {
  expect(picksOf(DOOR)).toEqual({
    cameras: { include: ['door'], leaveOut: [] },
    labels: { include: ['person'], leaveOut: [] },
    zones: { include: [{ id: 'z-porch', name: null }], leaveOut: [] },
  });
});

test('a list put back keeps what the editor does not show, and an unchanged one is the same object', () => {
  const next = withPicks(
    DOOR,
    { ...picksOf(DOOR), cameras: { include: ['door', 'gate'], leaveOut: [] } },
    true,
  );
  // The hidden cameras' count, the zone's PTZ choice, the OR group and counted go back as read.
  expect(next[0]).toEqual({ kind: 'camera', include: ['door', 'gate'], leaveOut: [], hidden: 2 });
  expect(next[2]).toBe(DOOR[2]);
  expect(next.slice(3)).toEqual(DOOR.slice(3));
  // A new list is added at the end; a list emptied takes its condition away.
  const kinds = withPicks(
    DOOR,
    { ...picksOf(DOOR), kinds: { include: ['tamper'], leaveOut: [] } },
    true,
  );
  expect(kinds.at(-1)).toEqual({ kind: 'kind', include: ['tamper'], leaveOut: [] });
  const noZone = withPicks(DOOR, { ...picksOf(DOOR), zones: { include: [], leaveOut: [] } }, true);
  expect(noZone.some((condition) => condition.kind === 'zone')).toBe(false);
});

test('an object condition with no label is any detected object, and stays while asked', () => {
  const detections: FilterCondition[] = [{ kind: 'label', include: [], leaveOut: [] }];
  expect(withPicks(detections, {}, true)).toEqual(detections);
  expect(withPicks(detections, {}, false)).toEqual([]);
});

test('the least score is inherited or the filter own, in percent', () => {
  expect(leastScoreOf(DOOR)).toBe(60);
  const inherit = withLeastScore(DOOR, null);
  expect(leastScoreOf(inherit)).toBeNull();
  expect(inherit[1]).toEqual({ kind: 'label', include: ['person'], leaveOut: [] });
  expect(leastScoreOf(withLeastScore([], 75))).toBe(75);
});

test('time of day and week is one condition, every hour when there is none', () => {
  expect(timeOf(DOOR)).toBeNull();
  const nights = Array.from({ length: 7 }, () => `${'1'.repeat(6)}${'0'.repeat(16)}11`);
  const timed = withTime(DOOR, nights);
  expect(timeOf(timed)).toEqual(nights);
  expect(withTime(timed, null)).toEqual(DOOR);
});

test('each stateful kind starts with its own fields and says it counts from when it was made', () => {
  expect(newFact('dwell')).toEqual({ kind: 'dwell', zones: [], seconds: 30 });
  expect(newFact('moving')).toEqual({ kind: 'moving', zones: [] });
  expect(newFact('first_step')).toEqual({ kind: 'first_step' });
  expect(newFact('count')).toEqual({ kind: 'count', zones: [], atLeast: 2 });
  expect(newFact('line')).toEqual({ kind: 'line', include: [], leaveOut: [] });
  expect(DOOR.filter(isFact).map((one) => one.kind)).toEqual(['dwell']);
  expect(conditionWords(DOOR[3] as FilterCondition)).toContain(COUNTED_FROM_CREATION);
});

test('an OR group, counted and a second condition of a kind are kept as they are', () => {
  expect(keptAsIs(DOOR)).toEqual([2, 4, 5]);
  expect(keptAsIs([...DOOR, { kind: 'camera', include: ['yard'], leaveOut: [] }])).toEqual([
    2, 4, 5, 6,
  ]);
});

test('a condition with cameras I may not see says how many, and they are kept', () => {
  expect(hiddenWords(DOOR[0] as FilterCondition)).toBe("+ 2 cameras you can't see");
  expect(hiddenWords({ kind: 'zone', include: [], leaveOut: [], hidden: 1 })).toBe(
    "+ 1 zone you can't see",
  );
  expect(hiddenWords(DOOR[1] as FilterCondition)).toBeNull();
});

test('save as filter of a search adds its cameras, sources and kinds inside the filter', () => {
  const conditions: FilterConditions = {
    version: 1,
    all: [{ kind: 'camera', include: ['gate', 'door'], leaveOut: [] }],
  };
  expect(
    withSearch(conditions, {
      cameras: ['gate', 'yard'],
      sources: [],
      types: ['onvif_profile_m.person', 'server_analytics.person'],
    }).all,
  ).toEqual([
    { kind: 'camera', include: ['gate'], leaveOut: [] },
    { kind: 'source', include: ['onvif_profile_m', 'server_analytics'], leaveOut: [] },
    { kind: 'kind', include: ['person'], leaveOut: [] },
  ]);
  // No search: the filter as it is.
  expect(withSearch(conditions, { cameras: [], sources: [], types: [] })).toEqual(conditions);
});

test("Save as copy keeps a module's part of the search as the filter's own conditions", () => {
  const conditions = { version: 1, all: [] };
  expect(
    withSearch(conditions, {
      cameras: [],
      sources: [],
      types: [],
      text: 'A12?BC45',
      lists: ['list-staff'],
    }).all,
  ).toEqual([
    { kind: 'text_match', text: 'A12?BC45' },
    { kind: 'list_match', lists: ['list-staff'] },
  ]);
  // The editor has no card for them yet: kept as they are, saved unchanged.
  expect(
    keptAsIs([
      { kind: 'text_match', text: 'A12?BC45' },
      { kind: 'list_match', lists: ['list-staff'] },
    ]),
  ).toEqual([0, 1]);
});

test('a 422 is shown at its field: the name, the visibility, a condition or the conditions', () => {
  const placed = errorsByPlace([
    { path: 'name', message: 'Another filter has this name.' },
    { path: 'conditions.all[3].seconds', message: 'A 9th threshold on Porch.' },
    { path: 'conditions', message: 'At most 32 conditions.' },
    { path: 'visibility', message: 'A public filter stays public.' },
  ]);
  expect(placed.get('name')).toBe('Another filter has this name.');
  expect(placed.get(3)).toBe('A 9th threshold on Porch.');
  expect(placed.get('conditions')).toBe('At most 32 conditions.');
  expect(placed.get('visibility')).toBe('A public filter stays public.');
});

test('a copy goes without the lists left out, and is none at all where a condition would lose every list', () => {
  const of = (...all: FilterCondition[]) => ({ version: 1, all });
  const on = (...lists: string[]): FilterCondition => ({ kind: 'list_match', lists });
  const unknown: FilterCondition = { kind: 'unknown_face' };
  const hidden = new Set(['l-hidden']);
  expect(withoutNamed(of(on('l-a', 'l-hidden')), hidden)).toEqual(of(on('l-a')));
  // Without its lists, "the gate, on that list" would be everything at the gate.
  expect(
    withoutNamed(of({ kind: 'camera', include: ['gate'], leaveOut: [] }, on('l-hidden')), hidden),
  ).toBeNull();
  // In an OR group the branch that finds nothing goes, and the group with its last branch.
  expect(
    withoutNamed(of({ kind: 'any_of', groups: [[on('l-hidden')], [unknown]] }), hidden),
  ).toEqual(of({ kind: 'any_of', groups: [[unknown]] }));
  expect(withoutNamed(of({ kind: 'any_of', groups: [[on('l-hidden')]] }), hidden)).toBeNull();
  // Nothing hidden, nothing changed; a card with nothing ticked yet is left for the save to refuse.
  expect(withoutNamed(of(on('l-a'), on()), hidden)).toEqual(of(on('l-a'), on()));
  expect(
    namedIn('list_match', of(on('l-a'), { kind: 'any_of', groups: [[on('l-b', 'l-a')]] }).all),
  ).toEqual(['l-a', 'l-b']);
  // People and things go the same way, by their ids.
  const who = (...identities: string[]): FilterCondition => ({
    kind: 'identity_match',
    identities,
  });
  expect(withoutNamed(of(on('l-a'), who('p-a', 'l-hidden')), hidden)).toEqual(
    of(on('l-a'), who('p-a')),
  );
  expect(withoutNamed(of(on('l-a'), who('l-hidden')), hidden)).toBeNull();
  expect(namedIn('identity_match', of(on('l-a'), who('p-a')).all)).toEqual(['p-a']);
});

const filterOf = (...all: FilterCondition[]): FilterConditions => ({ version: 1, all });

test('the same conditions in another order, with the same picks in another order, are the same', () => {
  const person: FilterCondition = { kind: 'label', include: ['person', 'car'], leaveOut: [] };
  const doors: FilterCondition = { kind: 'camera', include: ['gate', 'yard'], leaveOut: [] };
  const places = (...cameras: string[]): FilterCondition => ({
    kind: 'any_of',
    groups: cameras.map((id) => [
      { kind: 'camera', include: [id], leaveOut: [] },
      { kind: 'zone', include: [{ id: `${id}-1` }, { id: `${id}-2` }], leaveOut: [] },
    ]),
  });

  expect(sameConditions(filterOf(doors, person), filterOf(person, doors))).toBe(true);
  expect(
    sameConditions(filterOf(person), filterOf({ ...person, include: ['car', 'person'] })),
  ).toBe(true);
  expect(sameConditions(filterOf(places('gate', 'yard')), filterOf(places('yard', 'gate')))).toBe(
    true,
  );
  expect(
    sameConditions(
      filterOf({ kind: 'dwell', zones: [{ name: 'Porch' }, { name: 'Lawn' }], seconds: 9 }),
      filterOf({ zones: [{ name: 'Lawn' }, { name: 'Porch' }], seconds: 9, kind: 'dwell' }),
    ),
  ).toBe(true);
  for (const one of [
    { kind: 'list_match', lists: ['a', 'b'] },
    { kind: 'identity_match', identities: ['a', 'b'] },
    { kind: 'attribute', attribute: 'top', values: ['a', 'b'] },
    { kind: 'mode', include: ['a', 'b'] },
  ] as FilterCondition[]) {
    const turned = Object.fromEntries(
      Object.entries(one).map(([key, value]) => [
        key,
        Array.isArray(value) ? [...(value as unknown[])].reverse() : (value as unknown),
      ]),
    ) as unknown as FilterCondition;
    expect(sameConditions(filterOf(one), filterOf(turned))).toBe(true);
  }
});

test('conditions that ask for something else are never the same', () => {
  const gate: FilterCondition = { kind: 'camera', include: ['gate'], leaveOut: [] };
  const days = ['1'.repeat(24), ...Array.from({ length: 6 }, () => '0'.repeat(24))];
  const pairs: [FilterCondition[], FilterCondition[]][] = [
    [[gate], [{ ...gate, include: ['yard'] }]],
    // Left out is not picked.
    [[gate], [{ ...gate, include: [], leaveOut: ['gate'] }]],
    [[gate], []],
    [[gate, gate], [gate]],
    // Monday is not Sunday: a week is no list of picks.
    [[{ kind: 'time', days }], [{ kind: 'time', days: [...days].reverse() }]],
    // Two cameras, each with its own zone, are not the same two with the zones changed over.
    [
      [
        {
          kind: 'any_of',
          groups: [
            [gate, { kind: 'zone', include: [{ id: 'a' }], leaveOut: [] }],
            [
              { ...gate, include: ['yard'] },
              { kind: 'zone', include: [{ id: 'b' }], leaveOut: [] },
            ],
          ],
        },
      ],
      [
        {
          kind: 'any_of',
          groups: [
            [gate, { kind: 'zone', include: [{ id: 'b' }], leaveOut: [] }],
            [
              { ...gate, include: ['yard'] },
              { kind: 'zone', include: [{ id: 'a' }], leaveOut: [] },
            ],
          ],
        },
      ],
    ],
    // A kind no one here knows is compared as it stands.
    [
      [{ kind: 'later', steps: ['a', 'b'] } as unknown as FilterCondition],
      [{ kind: 'later', steps: ['b', 'a'] } as unknown as FilterCondition],
    ],
  ];
  for (const [one, other] of pairs)
    expect(sameConditions(filterOf(...one), filterOf(...other))).toBe(false);
});
