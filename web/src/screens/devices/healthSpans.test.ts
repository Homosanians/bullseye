import { expect, test } from 'vitest';
import type { HealthSpan } from '../../api/types';
import { foldSpans, HEALTH_STRIP_SLOTS } from './healthSpans';

const FROM = Date.parse('2026-11-22T00:00:00Z');
const DAY = 24 * 3_600_000;
const iso = (ms: number) => new Date(FROM + ms).toISOString();

test('wide and narrow spans in turn stay within the cap', () => {
  // Just wider than 1/120 of the day, then a second of something else, all day long.
  const spans: HealthSpan[] = [];
  const wide = DAY / HEALTH_STRIP_SLOTS + 60_000;
  for (let at = 0; at < DAY;) {
    const end = Math.min(DAY, at + wide);
    spans.push({ from: iso(at), to: iso(end), state: 'recording' });
    at = end;
    if (at >= DAY) break;
    spans.push({ from: iso(at), to: iso(at + 1000), state: 'down' });
    at += 1000;
  }

  const shown = foldSpans(spans, DAY);

  expect(shown.length).toBeLessThanOrEqual(HEALTH_STRIP_SLOTS);
  // Nothing is lost by folding: each state's time is kept exactly.
  const total = (state: string) =>
    shown
      .flatMap((span) => span.parts)
      .filter((part) => part.state === state)
      .reduce((sum, part) => sum + part.ms, 0);
  const given = (state: string) =>
    spans
      .filter((span) => span.state === state)
      .reduce((sum, span) => sum + Date.parse(span.to) - Date.parse(span.from), 0);
  expect(total('recording')).toBe(given('recording'));
  expect(total('down')).toBe(given('down'));
});
