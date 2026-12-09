import { expect, test } from 'vitest';
import { hiddenAfter, hiddenKindCount, markChecked, markGroups } from './markFilter';

const groups = markGroups([{ source: 'onvif_profile_m', kind: 'vendor.boat' }]);
const analytics = groups.find((group) => group.source === 'onvif_profile_m');
const keysOf = (source: string) =>
  (groups.find((group) => group.source === source)?.kinds ?? []).map((kind) => kind.key);

/** One click of the tree: the boxes before it, the boxes after it, the filter after it. */
function click(hidden: ReadonlySet<string>, change: (boxes: Set<string>) => void): Set<string> {
  const before = markChecked(groups, hidden);
  const after = new Set(before);
  change(after);
  return hiddenAfter(groups, hidden, before, after);
}

test('The tree has a group per drawn source, in the Events page words', () => {
  expect(groups.map((group) => group.label)).toEqual([
    'Camera alarms',
    'Camera analytics',
    'Bullseye detections',
  ]);
  expect(groups.map((group) => group.source)).toEqual([
    'onvif_profile_t',
    'onvif_profile_m',
    'server_analytics',
  ]);
});

test('A group lists the kinds this app knows and the ones loaded, keyed as the filter keys them', () => {
  expect(analytics?.kinds.map((kind) => kind.key)).toContain('onvif_profile_m|person');
  expect(analytics?.kinds.map((kind) => kind.key)).toContain('onvif_profile_m|vendor.boat');
});

test('With nothing hidden every box is ticked and no kind counts as hidden', () => {
  const checked = markChecked(groups, new Set());
  for (const group of groups) {
    expect(checked.has(group.source)).toBe(true);
    for (const key of keysOf(group.source)) expect(checked.has(key)).toBe(true);
  }
  expect(hiddenKindCount(groups, new Set())).toBe(0);
});

test('Clearing a group hides its source alone', () => {
  const hidden = click(new Set(), (boxes) => {
    boxes.delete('onvif_profile_m');
    for (const key of keysOf('onvif_profile_m')) boxes.delete(key);
  });
  expect([...hidden]).toEqual(['onvif_profile_m']);
});

test('After a group is cleared one tick shows that kind alone', () => {
  const hidden = click(new Set(['onvif_profile_m']), (boxes) => {
    boxes.add('onvif_profile_m|person').add('onvif_profile_m');
  });
  const checked = markChecked(groups, hidden);
  expect(checked.has('onvif_profile_m|person')).toBe(true);
  expect(checked.has('onvif_profile_m|vehicle')).toBe(false);
  expect(checked.has('onvif_profile_m')).toBe(true);
  expect(hidden.has('onvif_profile_m')).toBe(false);
  // The other groups are untouched.
  expect(checked.has('server_analytics|person')).toBe(true);
});

test('Unticking the last kind shown leaves the group cleared, not all shown again', () => {
  const one = new Set(keysOf('onvif_profile_m').filter((key) => key !== 'onvif_profile_m|person'));
  // The tree takes the kind off and leaves its group's box as it was.
  const hidden = click(one, (boxes) => {
    boxes.delete('onvif_profile_m|person');
  });
  expect([...hidden]).toEqual(['onvif_profile_m']);
  expect(markChecked(groups, hidden).has('onvif_profile_m')).toBe(false);
});

test('Ticking a cleared group by its own box shows all of it', () => {
  const hidden = click(new Set(['onvif_profile_m']), (boxes) => {
    boxes.add('onvif_profile_m');
  });
  expect(hidden.size).toBe(0);
});

test('A mixed group ticked shows all of it', () => {
  const hidden = click(new Set(['onvif_profile_m|person']), (boxes) => {
    for (const key of keysOf('onvif_profile_m')) boxes.add(key);
  });
  expect(hidden.size).toBe(0);
});

test('A kind unticked hides that kind alone', () => {
  const hidden = click(new Set(), (boxes) => {
    boxes.delete('server_analytics|person');
  });
  expect([...hidden]).toEqual(['server_analytics|person']);
});

test('The hidden count is the kinds unticked, as the menu shows them', () => {
  const all = keysOf('onvif_profile_m').length;
  expect(hiddenKindCount(groups, new Set(['onvif_profile_m']))).toBe(all);
  const onePicked = click(new Set(['onvif_profile_m']), (boxes) => {
    boxes.add('onvif_profile_m|person').add('onvif_profile_m');
  });
  expect(hiddenKindCount(groups, onePicked)).toBe(all - 1);
});

test('A key of no group stays hidden through a change', () => {
  const hidden = click(new Set(['elsewhere|thing']), (boxes) => {
    boxes.delete('server_analytics|person');
  });
  expect(hidden.has('elsewhere|thing')).toBe(true);
});
