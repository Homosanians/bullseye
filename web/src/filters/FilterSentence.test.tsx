import { cleanup, render, screen } from '@testing-library/react';
import i18n from 'i18next';
import { afterEach, expect, test } from 'vitest';
import type { FilterCondition } from '../api/types';
import { FilterSentence, type FilterSentenceProps } from './FilterSentence';

/*
 * The one sentence under a filter's name in its editor: what is set, and whether it notifies me.
 */

afterEach(cleanup);

const NAMES = new Map([
  ['van', 'Grey van'],
  ['person-a', 'Person A'],
  ['family', 'Family'],
]);

function said(all: FilterCondition[] | null, props: Partial<FilterSentenceProps> = {}) {
  render(
    <FilterSentence
      all={all}
      ready
      notifies="on"
      cameraName={(id) => (id === 'gate' ? 'Gate' : id)}
      zoneName={(id) => (id === 'walkway' ? 'Walkway' : null)}
      thingName={(id) => NAMES.get(id) ?? null}
      moduleWords={{}}
      {...props}
    />,
  );
  const text = screen.getByTestId('filter-sentence').textContent;
  cleanup();
  return text;
}

const VAN: FilterCondition = { kind: 'identity_match', identities: ['van'] };

test('what is set comes first, then whether it notifies me', () => {
  expect(said([VAN])).toBe('Grey van, on any camera. Notifies me.');
  expect(said([VAN], { notifies: 'off' })).toBe('Grey van, on any camera. Does not notify me.');
  expect(said([], { notifies: 'off' })).toBe('Every event, on any camera. Does not notify me.');
});

test('people, vehicles and lists are said by name, the ones I am not shown by their number', () => {
  expect(said([{ kind: 'identity_match', identities: ['van', 'person-a'] }])).toBe(
    'Grey van or Person A, on any camera. Notifies me.',
  );
  expect(said([{ kind: 'identity_match', identities: ['van', 'gone', 'hidden'] }])).toBe(
    'Grey van or 2 you are not shown, on any camera. Notifies me.',
  );
  expect(said([{ kind: 'list_match', lists: ['family'] }])).toBe(
    'On Family, on any camera. Notifies me.',
  );
  expect(said([{ kind: 'list_match', lists: ['gone'] }])).toBe(
    'On a list you are not shown, on any camera.',
  );
  // Nothing ticked yet: it matches nothing, so no name is made up.
  expect(said([{ kind: 'identity_match', identities: [] }])).toBe(
    'No one by name yet, on any camera.',
  );
});

test('a camera or a zone chosen, or one I cannot see, is never said as any camera', () => {
  const camera = (extra: object): FilterCondition => ({
    kind: 'camera',
    include: ['gate'],
    leaveOut: [],
    ...extra,
  });
  expect(said([camera({}), VAN])).toBe('Camera Gate, Grey van. Notifies me.');
  expect(said([camera({ hidden: 2 }), VAN])).toBe(
    "Camera Gate or 2 cameras you can't see, Grey van. Notifies me.",
  );
  expect(said([camera({ include: [], hidden: 1 }), VAN])).toBe(
    "1 camera you can't see, Grey van. Notifies me.",
  );
  expect(said([{ kind: 'zone', include: [{ id: 'walkway' }], leaveOut: [] }])).toBe(
    'In the Walkway zone. Notifies me.',
  );
  expect(said([{ kind: 'zone', include: [{ id: 'gone' }], leaveOut: [] }])).toBe(
    'In a zone. Notifies me.',
  );
});

test("a camera I can't see is counted among cameras with zones of their own too", () => {
  const gate: FilterCondition[] = [
    { kind: 'camera', include: ['gate'], leaveOut: [] },
    { kind: 'zone', include: [{ id: 'walkway' }], leaveOut: [] },
  ];
  // As the server cuts it: the camera gone from its group, and counted there.
  const unseen: FilterCondition[] = [
    { kind: 'camera', include: [], leaveOut: [], hidden: 1 },
    { kind: 'zone', include: [], leaveOut: [], hidden: 1 },
  ];
  expect(said([{ kind: 'any_of', groups: [gate] }])).toBe(
    'Gate, in the Walkway zone. Notifies me.',
  );
  expect(said([{ kind: 'any_of', groups: [gate, unseen] }])).toBe(
    "Gate, in the Walkway zone or 1 camera you can't see. Notifies me.",
  );
  expect(said([{ kind: 'any_of', groups: [unseen] }])).toBe("1 camera you can't see. Notifies me.");
});

test('sources and event types are said in words, never by their codes', () => {
  const sentence = said([
    { kind: 'source', include: ['onvif_profile_m'], leaveOut: [] },
    { kind: 'kind', include: [], leaveOut: ['line_cross'] },
  ]);
  expect(sentence).not.toMatch(/_/);
  expect(sentence).toMatch(/, not .+, on any camera\. Notifies me\.$/i);
});

test('while the names are read its place is kept, and what is not known is not said', () => {
  expect(said([VAN], { ready: false })).toBe('');
  // The notifications could not be read: only what is set is said.
  expect(said([VAN], { notifies: null })).toBe('Grey van, on any camera.');
  // Conditions this screen cannot read.
  expect(said(null)).toBe('Notifies me.');
});

test('it never says that it notifies me when nothing would come', () => {
  expect(said([VAN], { notifies: 'noChannel' })).toBe(
    'Grey van, on any camera. Does not notify me: no channel is on.',
  );
  const until = new Date(2026, 10, 7, 18, 0).toISOString();
  expect(said([VAN], { notifies: { pausedUntil: until } })).toBe(
    'Grey van, on any camera. Paused until 7 Nov 2026, 18:00.',
  );

  // Every name gone or hidden from me: nothing new is found, so nothing tells me.
  const gone: FilterCondition = { kind: 'identity_match', identities: ['gone', 'hidden'] };
  expect(said([gone])).toBe('2 you are not shown, on any camera.');
  expect(said([VAN, { kind: 'list_match', lists: ['gone'] }])).toBe(
    'Grey van, on a list you are not shown, on any camera.',
  );
  expect(said([gone], { notifies: 'off' })).toBe(
    '2 you are not shown, on any camera. Does not notify me.',
  );
  // One of them is still known, or one of its groups needs none.
  expect(said([{ kind: 'identity_match', identities: ['van', 'gone'] }])).toMatch(/Notifies me\.$/);
  expect(said([{ kind: 'any_of', groups: [[gone], [VAN]] }])).toMatch(/Notifies me\.$/);
  expect(said([{ kind: 'any_of', groups: [[gone], [gone]] }])).not.toMatch(/Notifies me/);
  // Names that could not be read are not known to be gone.
  expect(said([gone], { unread: true })).toMatch(/Notifies me\.$/);
});

test('what is left out and what is one or the other are said in the words of the language', () => {
  const words = { not: 'filters.sentence.not', or: 'filters.sentence.or' } as const;
  const was = { not: i18n.t(words.not, { what: '{what}' }), or: '{first} or {last}' };
  i18n.addResource('en', 'core', words.not, 'nicht {what}');
  i18n.addResource('en', 'core', words.or, '{first} oder {last}');
  try {
    expect(
      said([
        { kind: 'camera', include: [], leaveOut: ['gate'] },
        { kind: 'identity_match', identities: ['van', 'person-a'] },
      ]),
    ).toBe('Nicht Gate, Grey van oder Person A. Notifies me.');
  } finally {
    i18n.addResource('en', 'core', words.not, was.not);
    i18n.addResource('en', 'core', words.or, was.or);
  }
});
