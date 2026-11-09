import { expect, test } from 'vitest';
import {
  detectOffByDefault,
  eventRecordDefault,
  eventRecordPath,
  isEventRecordPath,
  MODULE_EVENT_KINDS,
  moduleEventKinds,
  parseEventRecordPath,
} from './eventRecordPaths';
import { settingDefault } from './settingDefaults';

test("the modules' event kinds come from their manifests' tier2.event, not from a list here", () => {
  expect(MODULE_EVENT_KINDS).toContain('plate');
  expect(
    moduleEventKinds([
      { tier2: { event: 'server_analytics.b' } },
      {},
      { tier2: { event: 'onvif_profile_t.c' } },
      { tier2: { event: 'server_analytics.a' } },
      { tier2: { event: 'server_analytics.b' } },
    ]),
  ).toEqual(['a', 'b']);
});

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
  'events.record.server_motion.person',
  'events.record.server_analytics.motion',
  'events.record.server_analytics.vendor.RuleEngine/FieldDetector',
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

test("Bullseye's motion and each label of its detector are paths of their own, and only its motion starts off, where the detector is on", () => {
  expect(parseEventRecordPath('events.record.server_motion.motion')).toEqual({
    source: 'server_motion',
    kind: 'motion',
  });
  // The plate reads (1f D11) are a switch of their own, on until switched off.
  for (const label of ['person', 'vehicle', 'animal', 'plate']) {
    expect(isEventRecordPath(`events.record.server_analytics.${label}`)).toBe(true);
    expect(eventRecordDefault(`events.record.server_analytics.${label}`)).toBe(true);
  }
  // Bullseye's motion events start off everywhere.
  expect(eventRecordDefault('events.record.server_motion.motion')).toBe(false);
  expect(settingDefault('events.record.server_motion.motion')).toBe(false);
  // The camera's own sources are unchanged: Bullseye's sources never start off by kind.
  expect(detectOffByDefault('server_motion', 'motion')).toBe(false);
  expect(eventRecordDefault('events.record.onvif_profile_t.motion')).toBe(true);
});
