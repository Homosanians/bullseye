import { expect, test } from 'vitest';
import { rowsOf } from './eventTypes';

test('a vendor kind the server lists with no class from the log is a row: seen with Detect off', () => {
  const rows = rowsOf(
    'onvif_profile_t',
    [{ source: 'onvif_profile_t', kind: 'vendor.VideoSource/ImageTooDark/ImagingService' }],
    new Map(),
  );

  expect(rows.map((row) => row.kind)).toContain('vendor.VideoSource/ImageTooDark/ImagingService');
});

test('the rows of a source are its listed and known kinds, each once and never a status report', () => {
  const classes = new Map([
    ['onvif_profile_t.vendor.Monitoring/ProcessorUsage', 'status' as const],
    ['onvif_profile_t.vendor.VideoSource/SignalLoss', 'alarm' as const],
  ]);
  const rows = rowsOf(
    'onvif_profile_t',
    [
      { source: 'onvif_profile_t', kind: 'motion' },
      { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage' },
      { source: 'onvif_profile_t', kind: 'vendor.VideoSource/SignalLoss' },
      { source: 'onvif_profile_m', kind: 'person' },
    ],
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
