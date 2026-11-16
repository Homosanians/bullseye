import { expect, test } from 'vitest';
import { eventsHref } from '../events/eventsAddress';
import { parseSearch, rangeOf, withoutModules, type EventSearchState } from './searchAddress';

const DEFAULTS: EventSearchState = { range: '24h', cameras: [], sources: [], types: [] };

test('a sentence and the phrases kept in it live in the address, and go with the modules part', () => {
  const state: EventSearchState = {
    ...DEFAULTS,
    describe: 'red jacket yesterday',
    keep: ['yesterday'],
  };
  const href = eventsHref('all', state);
  const query = new URLSearchParams(href.split('?')[1]);
  expect(query.get('describe')).toBe('red jacket yesterday');
  expect(query.getAll('keep')).toEqual(['yesterday']);
  const back = parseSearch(href.split('?')[1] ?? '').events;
  expect(back).toMatchObject({ describe: 'red jacket yesterday', keep: ['yesterday'] });
  expect(withoutModules(back)).not.toHaveProperty('describe');
  expect(withoutModules(back)).not.toHaveProperty('keep');
  // A phrase kept means nothing without its sentence.
  expect(parseSearch('keep=yesterday').events).not.toHaveProperty('keep');
});
// Search's old addresses are read here; the Events page writes them now (`eventsHref`).
const queryOf = (href: string) => href.slice(href.indexOf('?') + 1);

test('a preset stays relative in the address and comes back the same', () => {
  const state: EventSearchState = {
    range: 'yesterday',
    cameras: ['front-gate', 'yard'],
    sources: [],
    types: ['onvif_profile_m.person'],
  };
  const href = eventsHref('all', state);
  expect(href).toBe(
    '#/events?show=all&range=yesterday&camera=front-gate&camera=yard&type=onvif_profile_m.person',
  );
  expect(parseSearch(queryOf(href)).events).toEqual(state);
});

test('yesterday is the box day before today in the given zone', () => {
  const now = Date.parse('2026-10-24T09:00:00Z');
  expect(rangeOf('yesterday', now, 'Europe/Berlin')).toEqual({
    from: Date.parse('2026-10-22T22:00:00Z'),
    to: Date.parse('2026-10-23T22:00:00Z'),
  });
});

test('today is the box day that holds now, and a day with a clock change is as long as it is', () => {
  const now = Date.parse('2026-10-25T09:00:00Z');
  expect(rangeOf('today', now, 'Europe/Berlin')).toEqual({
    from: Date.parse('2026-10-24T22:00:00Z'),
    to: Date.parse('2026-10-25T23:00:00Z'),
  });
  expect(rangeOf('yesterday', Date.parse('2026-10-26T09:00:00Z'), 'Europe/Berlin')).toEqual({
    from: Date.parse('2026-10-24T22:00:00Z'),
    to: Date.parse('2026-10-25T23:00:00Z'),
  });
});

test('the relative presets count back from now', () => {
  const now = Date.parse('2026-10-24T09:00:00Z');
  expect(rangeOf('1h', now, 'UTC')).toEqual({ from: now - 3_600_000, to: now });
  expect(rangeOf('7d', now, 'UTC').from).toBe(now - 7 * 86_400_000);
  expect(rangeOf({ from: 5, to: 9 }, now, 'UTC')).toEqual({ from: 5, to: 9 });
});

test('a custom range is two instants in the address and comes back the same', () => {
  const state: EventSearchState = {
    ...DEFAULTS,
    range: { from: 1_700_000_000_000, to: 1_700_003_600_000 },
  };
  const href = eventsHref('all', state);
  expect(href).toBe('#/events?show=all&range=custom&from=1700000000000&to=1700003600000');
  expect(parseSearch(queryOf(href)).events).toEqual(state);
});

test('an address with an unknown parameter or a bad range falls back to the defaults', () => {
  expect(parseSearch('').events).toEqual(DEFAULTS);
  expect(parseSearch('?colour=red&range=fortnight').events).toEqual(DEFAULTS);
  expect(parseSearch('range=custom&from=9&to=3').events).toEqual(DEFAULTS);
  expect(parseSearch('range=custom&from=abc&to=3').events).toEqual(DEFAULTS);
  expect(parseSearch('type=nodot&type=.kind&type=source.').events).toEqual(DEFAULTS);
  expect(parseSearch('tab=elsewhere').tab).toBe('events');
});

test('an empty camera is every camera cleared, and a named camera still filters as before', () => {
  const none = parseSearch('tab=events&range=24h&camera=').events;
  expect(none).toEqual({ ...DEFAULTS, noCameras: true });
  expect(eventsHref('all', none)).toBe('#/events?show=all&range=24h&camera=');
  const old = parseSearch('tab=events&range=24h&camera=gate').events;
  expect(old.cameras).toEqual(['gate']);
  expect(old.noCameras).toBeUndefined();
  expect(eventsHref('all', old)).toBe('#/events?show=all&range=24h&camera=gate');
});

test('a type with a vendor kind keeps its dots and slashes through the address', () => {
  const state: EventSearchState = {
    ...DEFAULTS,
    types: ['onvif_profile_t.vendor.RuleEngine/CellMotion'],
  };
  const href = eventsHref('all', state);
  expect(parseSearch(queryOf(href)).events.types).toEqual(state.types);
});

test('a whole source and the kinds of another source are kept apart', () => {
  const state: EventSearchState = {
    ...DEFAULTS,
    sources: ['onvif_profile_m'],
    types: ['onvif_profile_t.motion'],
  };
  const href = eventsHref('all', state);
  expect(href).toContain('source=onvif_profile_m');
  expect(href).toContain('type=onvif_profile_t.motion');
  expect(parseSearch(queryOf(href)).events).toEqual(state);
});

test('an old footage address is still read', () => {
  const parsed = parseSearch('tab=footage&mode=days&from=2026-10-01&to=2026-10-07&camera=gate');
  expect(parsed.tab).toBe('footage');
  expect(parsed.footage).toEqual({
    mode: 'days',
    from: '2026-10-01',
    to: '2026-10-07',
    cameras: ['gate'],
  });
});

test('a time of day is kept in the address as the API names it and comes back the same', () => {
  const state: EventSearchState = {
    range: { from: Date.parse('2026-11-04T23:00:00Z'), to: Date.parse('2026-11-10T23:00:00Z') },
    cameras: [],
    sources: [],
    types: [],
    timeOfDay: { from: '20:00', to: '02:30' },
  };
  const href = eventsHref('all', state);
  expect(href).toContain('timeOfDayFrom=20%3A00&timeOfDayTo=02%3A30');
  expect(parseSearch(queryOf(href)).events).toEqual(state);
  // Half of one, a time that is no time, or the same twice: no window.
  for (const query of [
    'timeOfDayFrom=20:00',
    'timeOfDayFrom=8pm&timeOfDayTo=02:30',
    'timeOfDayFrom=24:00&timeOfDayTo=02:30',
    'timeOfDayFrom=20:00&timeOfDayTo=20:00',
  ]) {
    expect(parseSearch(query).events.timeOfDay).toBeUndefined();
  }
});
