import { expect, test } from 'vitest';
import {
  counts,
  rowsOf,
  sameCounted,
  withAlert,
  withAlertAll,
  type CountedItem,
} from './eventTypes';

const DEFAULT: CountedItem[] = [
  { source: 'onvif_profile_m' },
  { source: 'server_analytics' },
  { source: 'onvif_profile_t', kind: 'tamper' },
];

test('unticking one kind of a source counted as every kind lists the others in its place', () => {
  const next = withAlert(DEFAULT, 'onvif_profile_m', 'person', false, [
    'person',
    'vehicle',
    'face',
  ]);

  expect(next).toEqual([
    { source: 'onvif_profile_m', kind: 'vehicle' },
    { source: 'onvif_profile_m', kind: 'face' },
    { source: 'server_analytics' },
    { source: 'onvif_profile_t', kind: 'tamper' },
  ]);
  expect(counts(next, 'onvif_profile_m', 'person')).toBe(false);
});

test('ticking the last kind of a source that is not ticked writes the source alone', () => {
  const some: CountedItem[] = [{ source: 'onvif_profile_m', kind: 'vehicle' }];
  expect(withAlert(some, 'onvif_profile_m', 'person', true, ['person', 'vehicle'])).toEqual([
    { source: 'onvif_profile_m' },
  ]);
});

test('ticking a kind adds it after its source, and All writes the source alone', () => {
  const next = withAlert(DEFAULT, 'onvif_profile_t', 'motion', true, [
    'motion',
    'tamper',
    'io_input',
  ]);
  expect(next.at(-1)).toEqual({ source: 'onvif_profile_t', kind: 'motion' });
  expect(next.at(-2)).toEqual({ source: 'onvif_profile_t', kind: 'tamper' });

  expect(withAlertAll(next, 'onvif_profile_t', true)).toEqual([
    { source: 'onvif_profile_m' },
    { source: 'server_analytics' },
    { source: 'onvif_profile_t' },
  ]);
  expect(withAlertAll(next, 'onvif_profile_t', false)).toEqual(DEFAULT.slice(0, 2));
});

test('a list is the same whatever the order of its entries', () => {
  expect(sameCounted(DEFAULT, [...DEFAULT].reverse())).toBe(true);
  expect(sameCounted(DEFAULT, DEFAULT.slice(1))).toBe(false);
});

test('a vendor kind the server lists with no class from the log is a row: seen with Detect off', () => {
  const rows = rowsOf(
    'onvif_profile_t',
    [{ source: 'onvif_profile_t', kind: 'vendor.VideoSource/ImageTooDark/ImagingService' }],
    [],
    new Map(),
  );

  expect(rows.map((row) => row.kind)).toContain('vendor.VideoSource/ImageTooDark/ImagingService');
});

test('the rows of a source are its listed, known and counted kinds, each once and never a status report', () => {
  const classes = new Map([
    ['onvif_profile_t.vendor.Monitoring/ProcessorUsage', 'status' as const],
    ['onvif_profile_t.vendor.VideoSource/SignalLoss', 'alarm' as const],
  ]);
  const rows = rowsOf(
    'onvif_profile_t',
    [
      { source: 'onvif_profile_t', kind: 'motion' },
      { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage' },
      { source: 'onvif_profile_m', kind: 'person' },
    ],
    [{ source: 'onvif_profile_t', kind: 'vendor.VideoSource/SignalLoss' }],
    classes,
  );

  expect(rows.map((row) => row.label)).toEqual([
    'Motion',
    'Tamper',
    'Audio alarm',
    'Input signal',
    'Video loss',
  ]);
});
