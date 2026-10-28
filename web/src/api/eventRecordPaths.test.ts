import { expect, test } from 'vitest';
import {
  detectOffByDefault,
  eventRecordDefault,
  eventRecordPath,
  isEventRecordPath,
  parseEventRecordPath,
} from './eventRecordPaths';
import { settingDefault } from './settingDefaults';

test('a path names a camera source and a kind, and a vendor kind keeps its dots and slashes', () => {
  expect(parseEventRecordPath('events.record.onvif_profile_t.motion')).toEqual({
    source: 'onvif_profile_t',
    kind: 'motion',
  });
  expect(
    parseEventRecordPath('events.record.onvif_profile_t.vendor.RuleEngine/FieldDetector'),
  ).toEqual({
    source: 'onvif_profile_t',
    kind: 'vendor.RuleEngine/FieldDetector',
  });
  expect(eventRecordPath('onvif_profile_m', 'person')).toBe('events.record.onvif_profile_m.person');
});

test.each([
  'events.record.system.camera_offline',
  'events.record.server_motion.motion',
  'events.record.onvif_profile_t',
  'events.record.onvif_profile_t.',
  'events.record.onvif_profile_t.mo tion',
  `events.record.onvif_profile_t.${'a'.repeat(101)}`,
  'retention.total_days',
])('%s is not a path the server takes, and has no default', (path) => {
  expect(isEventRecordPath(path)).toBe(false);
  if (path.startsWith('events.record.')) expect(settingDefault(path)).toBeUndefined();
});

test('every event type a path names is recorded by default, except the four that start off', () => {
  expect(settingDefault('events.record.onvif_profile_t.motion')).toBe(true);
  expect(settingDefault('events.record.onvif_profile_t.tamper')).toBe(true);
  expect(settingDefault('events.record.onvif_profile_m.person')).toBe(true);
  expect(settingDefault('events.record.onvif_profile_t.vendor.VideoSource/ImageTooBright')).toBe(
    true,
  );
  expect(settingDefault('events.record.onvif_profile_t.io_input')).toBe(false);
});

test.each([
  ['onvif_profile_t', 'io_input'],
  ['onvif_profile_t', 'vendor.VideoSource/ImageTooDark/ImagingService'],
  ['onvif_profile_t', 'vendor.videosource/imagetoodark/AnalyticsService'],
  ['onvif_profile_t', 'vendor.VideoSource/GlobalSceneChange/AnalyticsService'],
  ['onvif_profile_t', 'vendor.RuleEngine/CountAggregation/Counter'],
  ['onvif_profile_m', 'vendor.RULEENGINE/countaggregation'],
])('%s %s starts with Detect off', (source, kind) => {
  expect(detectOffByDefault(source, kind)).toBe(true);
  expect(eventRecordDefault(eventRecordPath(source, kind))).toBe(false);
});

test.each([
  ['onvif_profile_t', 'motion'],
  ['onvif_profile_t', 'tamper'],
  ['onvif_profile_t', 'vendor.VideoSource/ImageTooDarkish'],
  ['system', 'io_input'],
])('%s %s starts with Detect on', (source, kind) => {
  expect(detectOffByDefault(source, kind)).toBe(false);
});
