import { expect, test } from 'vitest';
import { redirectOf } from '../areas';
import {
  LIST_AS_IS,
  eventHref,
  eventsHref,
  editsFilter,
  filterEditHref,
  filterHref,
  isListAsIs,
  legacyEventsHref,
  linkedEventOf,
  notificationFilterOf,
  notificationHref,
  parseEvents,
  namedFilterHref,
  namedFilterOf,
  zoneFilterHref,
  zoneFilterOf,
} from './eventsAddress';

test('an old search address opens the same search on the events page, its query kept', () => {
  expect(legacyEventsHref('search', '?tab=events&range=yesterday&camera=gate')).toBe(
    '#/events?show=all&range=yesterday&camera=gate',
  );
  // Search's own defaults are written out: All events over the last 24 hours, not a list.
  expect(legacyEventsHref('search', '')).toBe('#/events?show=all&range=24h');
  expect(legacyEventsHref('search', '?tab=events')).toBe('#/events?show=all&range=24h');
  // Alerts is no fixed list any more: its search is Detections'.
  expect(
    legacyEventsHref(
      'search',
      '?tab=events&range=custom&from=1700000000000&to=1700003600000&show=alerts&type=onvif_profile_t.motion&camera=',
    ),
  ).toBe(
    '#/events?show=detections&range=custom&from=1700000000000&to=1700003600000&camera=&type=onvif_profile_t.motion',
  );
  // The footage tab was never built: its parts go, the cameras stay.
  expect(legacyEventsHref('search', '?tab=footage&mode=days&camera=gate')).toBe(
    '#/events?show=all&range=24h&camera=gate',
  );
});

test('an old alerts address opens the list chosen last, and a rule its filter', () => {
  expect(legacyEventsHref('alerts', '')).toBe('#/events');
  expect(legacyEventsHref('alerts', 'rules')).toBe('#/events/rules');
  expect(legacyEventsHref('alerts', '?show=detections')).toBe('#/events?show=detections');
  expect(legacyEventsHref('live', '')).toBeNull();
});

test('the shell redirects both old areas and the renamed rules, and leaves the rest', () => {
  expect(redirectOf('alerts', 'rules/new')).toBe('#/events/rules/new');
  expect(redirectOf('search', '?range=7d')).toBe('#/events?show=all&range=7d');
  expect(redirectOf('rules', 'rule-gate')).toBe('#/events/rules/rule-gate');
  expect(redirectOf('events', '?show=alerts')).toBeNull();
});

test('the old Rules tab goes: a rule opens its filter (same id), the tab the list chosen last', () => {
  // The server's sync makes each rule its public filter with the same id.
  expect(parseEvents('rules/rule%20gate').list).toBe('filter:rule gate');
  expect(parseEvents('rules').list).toBeNull();
  expect(parseEvents('rules/new').list).toBeNull();
  expect(filterHref('rule gate')).toBe('#/events?filter=rule+gate');
  expect(filterEditHref('rule gate')).toBe('#/events?filter=rule+gate&edit=1');
  expect(editsFilter('?filter=rule+gate&edit=1')).toBe(true);
  expect(editsFilter('?filter=rule+gate')).toBe(false);
  expect(editsFilter('?edit=1')).toBe(false);
});

test('a list as it is has no conditions in its address, and a search keeps them', () => {
  expect(eventsHref('detections')).toBe('#/events?show=detections');
  expect(eventsHref('filter:f1')).toBe('#/events?filter=f1');
  // An older view or Alerts in today's words.
  expect(eventsHref('view:v1')).toBe('#/events?filter=v1');
  expect(eventsHref('alerts')).toBe('#/events?show=detections');
  expect(parseEvents('?view=v1').list).toBe('filter:v1');
  expect(parseEvents('?show=alerts').list).toBe('detections');
  const parsed = parseEvents('?show=detections');
  expect(parsed).toEqual({ list: 'detections', conditions: LIST_AS_IS });
  expect(isListAsIs(parsed.conditions)).toBe(true);
  const search = parseEvents('?filter=f1&range=7d&camera=gate');
  expect(search.list).toBe('filter:f1');
  expect(isListAsIs(search.conditions)).toBe(false);
  expect(eventsHref('filter:f1', search.conditions)).toBe(
    '#/events?filter=f1&range=7d&camera=gate',
  );
  // No list named: the one chosen last.
  expect(parseEvents('').list).toBeNull();
  // Every camera cleared is a condition too.
  expect(isListAsIs(parseEvents('?show=all&camera=').conditions)).toBe(false);
});

test("a row's panel on the Notifications tab has an address, read back as its filter", () => {
  expect(notificationHref('f 1')).toBe('#/events/notifications?filter=f+1');
  expect(notificationFilterOf('notifications?filter=f+1')).toBe('f 1');
  expect(notificationFilterOf('notifications')).toBeNull();
  expect(notificationFilterOf('notifications?filter=')).toBeNull();
  // The Events tab's own `?filter=` is a list, never a panel.
  expect(notificationFilterOf('?filter=f1')).toBeNull();
});

test("a notice's event has an address, the box's own (NoticeTexts.EventPath), read back as its id", () => {
  expect(eventHref('0000000000000000000000000007')).toBe(
    '#/events?event=0000000000000000000000000007',
  );
  expect(eventHref('a/b')).toBe('#/events?event=a%2Fb');
  expect(linkedEventOf('?event=a%2Fb')).toBe('a/b');
  expect(linkedEventOf('?show=detections&event=e1')).toBe('e1');
  expect(linkedEventOf('?event=')).toBeNull();
  expect(linkedEventOf('?show=detections')).toBeNull();
  // The Notifications tab opens no event.
  expect(linkedEventOf('notifications?event=e1')).toBeNull();
  // The event is not a list nor a condition.
  expect(parseEvents('?event=e1')).toEqual({ list: null, conditions: LIST_AS_IS });
});

test('make a filter for this zone opens a new filter of the camera and its zone, not a search', () => {
  const href = zoneFilterHref({ cameraId: 'gate', zoneId: 'z-1', name: 'Front & back' });
  expect(href).toBe('#/events?newFilterCamera=gate&newFilterZone=z-1&newFilterName=Front+%26+back');
  const path = href.slice('#/events'.length);
  expect(zoneFilterOf(path)).toEqual({ cameraId: 'gate', zoneId: 'z-1', name: 'Front & back' });
  // Its camera is the new filter's, never the search's.
  expect(parseEvents(path).conditions.cameras).toEqual([]);
  expect(zoneFilterOf('?newFilterCamera=gate')).toBeNull();
  expect(zoneFilterOf('notifications?newFilterCamera=gate&newFilterZone=z-1')).toBeNull();
});

test('a new filter of a person or a vehicle by name is asked for by its id and its name', () => {
  const href = namedFilterHref({ id: 'vehicle-van', name: 'Grey van & trailer' });
  expect(href).toBe('#/events?newFilterFor=vehicle-van&newFilterName=Grey+van+%26+trailer');
  const path = href.slice('#/events'.length);
  expect(namedFilterOf(path)).toEqual({ id: 'vehicle-van', name: 'Grey van & trailer' });
  expect(namedFilterOf('?newFilterName=Grey+van')).toBeNull();
  expect(namedFilterOf('notifications?newFilterFor=vehicle-van')).toBeNull();
  // It is not a search, and not a zone's.
  expect(zoneFilterOf(path)).toBeNull();
});
