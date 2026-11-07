import { expect, test } from 'vitest';
import type { FilterPreviewRow } from '../api/types';
import { clipWindowOf } from '../screens/search/clipWindow';
import { hitOfPreviewRow } from './PreviewStrip';

const START = Date.parse('2026-11-05T11:00:00Z');
const END = START + 12_000;
const row = {
  eventId: 'e1',
  cameraId: 'gate',
  at: new Date(START).toISOString(),
  end: new Date(END).toISOString(),
  source: 'server_analytics',
  kind: 'person',
  objectId: 'o1',
  label: 'person',
  zones: [],
  preRollMs: 2000,
  postRollMs: 20_000,
};

test("a preview of an ended event plays a fixed window: start less the camera's pre-roll to end plus its post-roll", () => {
  const hit = hitOfPreviewRow(row);
  const at = (now: number) => clipWindowOf(hit, now);

  expect(at(END + 3_600_000)).toEqual({
    fromMs: START - 2000,
    toMs: END + 20_000,
    eventStartMs: START,
    eventEndMs: END,
  });
  // It does not grow with now: the event has ended.
  expect(at(END + 7_200_000).toMs).toBe(END + 20_000);
});

test('a preview row of an older box, with no end or rolls, stays as it was', () => {
  const old: FilterPreviewRow = {
    eventId: row.eventId,
    cameraId: row.cameraId,
    at: row.at,
    source: row.source,
    kind: row.kind,
    objectId: row.objectId,
    label: row.label,
    zones: [],
  };
  const hit = hitOfPreviewRow(old);

  expect(hit.event.end).toBeNull();
  expect('preRollMs' in hit || 'postRollMs' in hit).toBe(false);
});
