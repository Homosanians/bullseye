import { expect, test } from 'vitest';
import { redirectOf } from '../areas';
import {
  LIST_AS_IS,
  eventsHref,
  isListAsIs,
  legacyEventsHref,
  parseEvents,
  ruleHref,
} from './eventsAddress';

test('an old search address opens the same search on the events page, its query kept', () => {
  expect(legacyEventsHref('search', '?tab=events&range=yesterday&camera=gate')).toBe(
    '#/events?show=all&range=yesterday&camera=gate',
  );
  // Search's own defaults are written out: All events over the last 24 hours, not a list.
  expect(legacyEventsHref('search', '')).toBe('#/events?show=all&range=24h');
  expect(legacyEventsHref('search', '?tab=events')).toBe('#/events?show=all&range=24h');
  expect(
    legacyEventsHref(
      'search',
      '?tab=events&range=custom&from=1700000000000&to=1700003600000&show=alerts&type=onvif_profile_t.motion&camera=',
    ),
  ).toBe(
    '#/events?show=alerts&range=custom&from=1700000000000&to=1700003600000&camera=&type=onvif_profile_t.motion',
  );
  // The footage tab was never built: its parts go, the cameras stay.
  expect(legacyEventsHref('search', '?tab=footage&mode=days&camera=gate')).toBe(
    '#/events?show=all&range=24h&camera=gate',
  );
});

test('an old alerts address opens the list chosen last, and its rules their tab', () => {
  expect(legacyEventsHref('alerts', '')).toBe('#/events');
  expect(legacyEventsHref('alerts', 'rules')).toBe('#/events/rules');
  expect(legacyEventsHref('alerts', 'rules/rule-gate')).toBe('#/events/rules/rule-gate');
  expect(legacyEventsHref('alerts', '?show=detections')).toBe('#/events?show=detections');
  expect(legacyEventsHref('live', '')).toBeNull();
});

test('the shell redirects both old areas and the renamed rules, and leaves the rest', () => {
  expect(redirectOf('alerts', 'rules/new')).toBe('#/events/rules/new');
  expect(redirectOf('search', '?range=7d')).toBe('#/events?show=all&range=7d');
  expect(redirectOf('rules', 'rule-gate')).toBe('#/events/rules/rule-gate');
  expect(redirectOf('events', '?show=alerts')).toBeNull();
});

test('a list as it is has no conditions in its address, and a search keeps them', () => {
  expect(eventsHref('alerts')).toBe('#/events?show=alerts');
  expect(eventsHref('view:v1')).toBe('#/events?view=v1');
  const parsed = parseEvents('?show=detections');
  expect(parsed).toEqual({
    tab: 'events',
    editing: null,
    list: 'detections',
    conditions: LIST_AS_IS,
  });
  expect(isListAsIs(parsed.conditions)).toBe(true);
  const search = parseEvents('?view=v1&range=7d&camera=gate');
  expect(search.list).toBe('view:v1');
  expect(isListAsIs(search.conditions)).toBe(false);
  expect(eventsHref('view:v1', search.conditions)).toBe('#/events?view=v1&range=7d&camera=gate');
  // No list named: the one chosen last.
  expect(parseEvents('').list).toBeNull();
  // Every camera cleared is a condition too.
  expect(isListAsIs(parseEvents('?show=all&camera=').conditions)).toBe(false);
});

test('the rules tab and its editor have their own addresses', () => {
  expect(parseEvents('rules')).toMatchObject({ tab: 'rules', editing: null });
  expect(parseEvents('rules/rule%20gate')).toMatchObject({ tab: 'rules', editing: 'rule gate' });
  expect(ruleHref('rule gate')).toBe('#/events/rules/rule%20gate');
});
