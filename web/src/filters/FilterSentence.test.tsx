import { cleanup, render, screen } from '@testing-library/react';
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
      notifies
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
  expect(said([VAN], { notifies: false })).toBe('Grey van, on any camera. Does not notify me.');
  expect(said([], { notifies: false })).toBe('Every event, on any camera. Does not notify me.');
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
    'On a list you are not shown, on any camera. Notifies me.',
  );
  // Nothing ticked yet: it matches nothing, so no name is made up.
  expect(said([{ kind: 'identity_match', identities: [] }])).toBe(
    'No one by name yet, on any camera. Notifies me.',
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
