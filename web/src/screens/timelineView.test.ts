import { expect, test } from 'vitest';
import {
  EARLIEST_MS,
  MAX_SPAN_MS,
  MIN_SPAN_MS,
  clampView,
  panView,
  showing,
  zoomView,
} from './timelineView';

const HOUR = 3_600_000;
const NOW = Date.parse('2026-10-13T12:00:00Z');
const LATEST = NOW + 12 * HOUR;
const DAY_VIEW = { fromMs: NOW - 24 * HOUR, toMs: NOW };

test('zooming in keeps the moment under the pointer where it is', () => {
  const anchor = NOW - 6 * HOUR;
  const zoomed = zoomView(DAY_VIEW, 0.5, anchor, LATEST);

  expect(zoomed.toMs - zoomed.fromMs).toBe(12 * HOUR);
  // The anchor was three quarters along the bar, and still is.
  expect((anchor - zoomed.fromMs) / (zoomed.toMs - zoomed.fromMs)).toBeCloseTo(0.75);
});

test('zoom stops at five minutes and at a week', () => {
  const close = zoomView(DAY_VIEW, 0.0001, NOW - HOUR, LATEST);
  const far = zoomView(DAY_VIEW, 1000, NOW - HOUR, LATEST);

  expect(close.toMs - close.fromMs).toBe(MIN_SPAN_MS);
  expect(far.toMs - far.fromMs).toBe(MAX_SPAN_MS);
  expect(far.toMs).toBeLessThanOrEqual(LATEST);
});

test('panning moves the view, never past the latest moment or before the year 2000', () => {
  expect(panView(DAY_VIEW, -HOUR, LATEST)).toEqual({
    fromMs: NOW - 25 * HOUR,
    toMs: NOW - HOUR,
  });
  expect(panView(DAY_VIEW, 48 * HOUR, LATEST).toMs).toBe(LATEST);
  expect(panView(DAY_VIEW, -(NOW - EARLIEST_MS) * 2, LATEST).fromMs).toBe(EARLIEST_MS);
});

test('a day of 25 hours is shown whole', () => {
  const long = { fromMs: NOW - 30 * HOUR, toMs: NOW - 5 * HOUR };
  expect(clampView(long, LATEST)).toEqual(long);
});

test('a moment outside the view brings the view to it; one inside leaves it alone', () => {
  expect(showing(DAY_VIEW, NOW - HOUR, LATEST)).toBe(DAY_VIEW);
  const moved = showing(DAY_VIEW, NOW - 48 * HOUR, LATEST);
  expect(moved).toEqual({ fromMs: NOW - 60 * HOUR, toMs: NOW - 36 * HOUR });
});
