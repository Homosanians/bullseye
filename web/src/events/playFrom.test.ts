import { expect, test } from 'vitest';
import { EVENT_LEAD_IN_MS, leadInOf, playFromMs, skewWords } from './playFrom';

test('An_event_plays_from_its_start_less_the_lead_in', () => {
  expect(EVENT_LEAD_IN_MS).toBe(3_000);
  expect(playFromMs(1_000_000)).toBe(997_000);
  expect(playFromMs(1_000_000, 7_000)).toBe(993_000);
});

test('The_lead_in_is_the_one_the_session_gives_and_the_built_in_one_when_it_gives_none', () => {
  expect(leadInOf({ playback: { eventLeadInSeconds: 7 } })).toBe(7_000);
  expect(leadInOf({ playback: { eventLeadInSeconds: 0 } })).toBe(0);
  expect(leadInOf({})).toBe(3_000);
  expect(leadInOf(null)).toBe(3_000);
  expect(leadInOf({ playback: { eventLeadInSeconds: -1 } })).toBe(3_000);
});

test('A_clock_within_the_drift_limit_or_not_measured_is_not_said', () => {
  expect(skewWords(null)).toBeNull();
  expect(skewWords(0)).toBeNull();
  expect(skewWords(5_000)).toBeNull();
  expect(skewWords(-5_000)).toBeNull();
});

test('A_clock_further_off_is_said_in_whole_seconds_ahead_or_behind', () => {
  expect(skewWords(12_400)).toBe("Camera clock is 12 s ahead: the times here are the server's.");
  expect(skewWords(-90_600)).toBe("Camera clock is 91 s behind: the times here are the server's.");
});
